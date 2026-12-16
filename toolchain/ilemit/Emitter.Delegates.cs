// AUTO-SPLIT from Program.cs — part of the `Emitter` partial class (see Program.cs for the overview).
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Cir;

// Encoding of selected delegate members, including composite CLR TypeSpecs.
sealed partial class Emitter
{
    // The physical namespace of CIR-selected canonical delegate references.
    const string CompilerServicesNs = "DotKt.Runtime.CompilerServices.";

    TypeBuilder _delegateInvokeAdapterTB;

    readonly Dictionary<MethodInfo, MethodBuilder> _delegateInvokeAdapters = new();

    TypeBuilder DelegateInvokeAdapterHolder()
    {
        if (_delegateInvokeAdapterTB != null) return _delegateInvokeAdapterTB;
        _delegateInvokeAdapterTB = _mod.DefineType(CompilerServicesNs + "DelegateInvokeAdapters",
            TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.Abstract | TypeAttributes.Class,
            Bcl("System.Object"));
        SetAttribute(_delegateInvokeAdapterTB.SetCustomAttribute,
            // member-lookup-residual: metadata the output format obliges: an attribute the emitter stamps to DESCRIBE the assembly, not a call any program makes
            Bcl("System.Runtime.CompilerServices.CompilerGeneratedAttribute").GetConstructor(Type.EmptyTypes), Array.Empty<Type>());
        return _delegateInvokeAdapterTB;
    }

    // PersistedAssemblyBuilder cannot encode a MemberRef for a BCL delegate instantiated with a COMPOSITE open
    // type (`Func<E[]>`, `Func<List<E>,R>`): TypeBuilder.GetMethod fails to map Invoke onto that TypeSpec. Keep the
    // public ABI as System.Func/Action and move the composite type into a MethodSpec instead:
    //
    //   static TResult InvokeFunc<T1,...,TResult>(Func<T1,...,TResult> d, T1 p1, ...) => d(p1, ...);
    //
    // The helper body names only direct generic parameters, which Reflection.Emit encodes reliably; the call site
    // instantiates those parameters with E[]/List<E>/etc. This is an emit mechanism, never a delegate-family choice.
    bool NeedsDelegateInvokeAdapter(Type ft)
    {
        if (!IsGenericInst(ft) || ft.GetGenericTypeDefinition() is TypeBuilder) return false;
        var definition = ft.GetGenericTypeDefinition();
        var n = definition.FullName;
        if (n == null || !(n.StartsWith("System.Func`", StringComparison.Ordinal)
                           || n.StartsWith("System.Action`", StringComparison.Ordinal))
            || _target.CoreAssembly.GetType(n) != definition) return false;
        return ft.GetGenericArguments().Any(a => !a.IsGenericParameter && ContainsTypeBuilder(a));
    }

    MethodInfo DelegateInvokeAdapter(Type ft, MethodInfo invoke)
    {
        var declaration = MethodDeclaration((MethodInfo)UnwrapSignatureView(invoke));
        var actual = ft.GetGenericArguments();
        if (!_delegateInvokeAdapters.TryGetValue(declaration, out var mb))
        {
            mb = DelegateInvokeAdapterHolder().DefineMethod(
                "InvokeDelegate" + _delegateInvokeAdapters.Count,
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig);
            // delegate-frame-residual: the ENCODING workaround's own frame — a MethodSpec that moves the composite type off the
            // TypeSpec PersistedAssemblyBuilder cannot encode. It stands for no CIR declaration and decides nothing.
            var gps = mb.DefineGenericParameters(Enumerable.Range(1, actual.Length).Select(i => "T" + i).ToArray());
            var delegateType = ConstructedType(declaration.DeclaringType, gps);
            // The selected Invoke already entered through RequiredRef. Only
            // its declaring type arguments change on this encoding frame.
            var target = Sanction(AnchorMethod(delegateType, declaration));
            var invokeParams = ParametersOf(target).Select(parameter => parameter.ParameterType).ToArray();
            mb.SetReturnType(ReturnTypeOf(target));
            mb.SetParameters(new[] { delegateType }.Concat(invokeParams).ToArray());
            var il = mb.GetILGenerator();
            for (int i = 0; i <= invokeParams.Length; i++) il.Emit(OpCodes.Ldarg, i);
            EmitMethod(il, OpCodes.Callvirt, target);
            il.Emit(OpCodes.Ret);
            _delegateInvokeAdapters[declaration] = mb;
        }
        return mb.MakeGenericMethod(actual);
    }

    // RequiredRef already anchored the selected declaration to the stated use-site frame.
    void EmitDelegateInvoke(ILGenerator il, Type ft, MethodInfo invoke)
    {
        if (!SameEmittedType(ft, invoke.DeclaringType))
            throw new InvalidOperationException($"ilemit: delegate receiver '{ProvenanceTypeIdentity(ft)}' does not match "
                + $"the selected Invoke owner '{ProvenanceTypeIdentity(invoke.DeclaringType)}'");
        if (NeedsDelegateInvokeAdapter(ft)) EmitMethod(il, OpCodes.Call, DelegateInvokeAdapter(ft, invoke));
        else EmitMethod(il, OpCodes.Callvirt, invoke);
    }

    // The delegate a construction builds is the one its node names: bir2cir decided which delegate the construction
    // physically is (its natural one, or the slot's — including authoring a void-to-value adapter when no method
    // pointer could be compatible at all), and stated it as `funcType` + `delegateCtorRef`. Nothing is chosen here.
    void EmitDelegateCtor(ILGenerator il, TypeNode application, Type delegateType,
        OptionalField<MemberRefNode> reference, OptionalField<int> localIndex)
    {
        ConstructorInfo ctor;
        if (localIndex.IsPresent)
        {
            if (reference.IsPresent || application is not TypeNode.Fqn owner ||
                EmittedMemberOwner(owner) is not { TypeDeclaration.Kind: CirTypeKind.Delegate } definition)
                throw new InvalidOperationException("ilemit: invalid selected local delegate constructor");
            RequireLocalTypeArity(owner, definition, $"local delegate '{owner.Name}'");
            var declared = LinkLocalCtor(definition, localIndex);
            ctor = delegateType == definition.AsType ? declared : AnchorConstructor(delegateType, declared);
        }
        else
        {
            ctor = RequiredRef<ConstructorInfo>(reference.OrDefault(), "a delegate construction");
            var declaration = (ConstructorInfo)UnwrapSignatureView(ctor);
            if (!SameEmittedType(declaration.DeclaringType.BaseType, Bcl("System.MulticastDelegate")) || declaration.IsStatic)
                throw new InvalidOperationException($"ilemit: '{declaration}' is not a delegate constructor");
            CheckDelegateConstructorParameters(declaration.GetParameters().Select(p => p.ParameterType).ToArray());
        }
        if (!SameEmittedType(delegateType, ctor.DeclaringType))
            throw new InvalidOperationException($"ilemit: delegate type '{ProvenanceTypeIdentity(delegateType)}' "
                + $"does not match the selected delegate constructor on '{ProvenanceTypeIdentity(ctor.DeclaringType)}'");
        // PersistableConstructor already encodes composite open owners without changing their identity.
        // Keep ldftn/ldvirtftn and newobj in this body: passing the method pointer through an IntPtr
        // helper parameter loses the target-method information needed to verify delegate construction.
        EmitConstructor(il, OpCodes.Newobj, ctor);
    }

    MethodInfo LinkDelegateInvoke(TypeNode application, OptionalField<MemberRefNode> reference,
        OptionalField<int> localSlot, string operation) =>
        localSlot.IsPresent ? LinkSelectedLocalMethod(localSlot, reference, application, 0, isStatic: false, operation)
            : RequiredRef<MethodInfo>(reference.OrDefault(), operation);

    // A generic INSTANTIATION test that does NOT depend on `IsGenericType`, whose value for a TypeBuilderInstantiation is
    // version-dependent and unreliable (SDK 10.0.101 empirically reports IsGenericType=TRUE for a TypeBuilder-defined
    // generic delegate instantiated over concrete args; older Reflection.Emit reported FALSE — the measurement was
    // taken on a wide `KFunc`) — the generic-arg list, by contrast, is ALWAYS populated. All
    // TypeBuilder-instantiation branching here keys on this, never on IsGenericType.
    static bool IsGenericInst(Type t) => !t.IsGenericParameter && t.GetGenericArguments().Length > 0;

    void CheckDelegateConstructorParameters(Type[] parameters)
    {
        if (parameters.Length != 2 || !SameEmittedType(parameters[0], Bcl("System.Object"))
            || !(SameEmittedType(parameters[1], Bcl("System.IntPtr")) || SameEmittedType(parameters[1], Bcl("System.UIntPtr"))))
            throw new InvalidOperationException("ilemit: a delegate constructor must take (object, native int)");
    }

    void DefineDelegateMembers(TypeInfo ti)
    {
        var constructor = ti.TypeDeclaration.Ctors.Value.Single();
        var method = ti.TypeDeclaration.Methods.Value.Single();
        var parameters = method.Params.Select(p => MapSignatureSlot(p.Type)).ToArray();
        var result = MapSignatureSlot(method.Ret);
        var constructorSlots = constructor.Params.Select(p => MapSignatureSlot(p.Type)).ToArray();
        var constructorParameters = constructorSlots.Select(p => p.Type).ToArray();
        CheckDelegateConstructorParameters(constructorParameters);
        var ctor = ti.TB.DefineConstructor(
            AccessOf(constructor.Vis) | MethodAttributes.HideBySig | MethodAttributes.RTSpecialName | MethodAttributes.SpecialName,
            CallingConventions.Standard, constructorParameters,
            constructorSlots.Select(p => p.Required).ToArray(), constructorSlots.Select(p => p.Optional).ToArray());
        ctor.SetImplementationFlags(MethodImplAttributes.Runtime | MethodImplAttributes.Managed);
        RecordConstructorSignature(ctor, constructor, constructorSlots);
        var invoke = ti.TB.DefineMethod(
            method.Name,
            AccessOf(method.Vis) | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Virtual);
        invoke.SetSignature(result.Type, result.Required, result.Optional, parameters.Select(p => p.Type).ToArray(),
            parameters.Select(p => p.Required).ToArray(), parameters.Select(p => p.Optional).ToArray());
        RecordMethodSignature(invoke, method, result, parameters);
        invoke.SetImplementationFlags(MethodImplAttributes.Runtime | MethodImplAttributes.Managed);
        ti.Ctors.Add(ctor);
        RecordMethodDefinition(ti, method, invoke);
    }

}
