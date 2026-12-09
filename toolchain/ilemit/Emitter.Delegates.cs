// AUTO-SPLIT from Program.cs — part of the `Emitter` partial class (see Program.cs for the overview).
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;

// The canonical wide delegate family + Kotlin function-type (FunctionN/Action) resolution.
sealed partial class Emitter
{
    // The physical namespace of CIR-selected canonical delegate references.
    const string CompilerServicesNs = "DotKt.Runtime.CompilerServices.";

    TypeBuilder _delegateInvokeAdapterTB;

    readonly Dictionary<string, MethodBuilder> _delegateInvokeAdapters = new();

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
        var n = ft.GetGenericTypeDefinition().FullName;
        if (n == null || !(n.StartsWith("System.Func`", StringComparison.Ordinal)
                           || n.StartsWith("System.Action`", StringComparison.Ordinal))) return false;
        return ft.GetGenericArguments().Any(a => !a.IsGenericParameter && ContainsTypeBuilder(a));
    }

    MethodInfo DelegateInvokeAdapter(Type ft, MethodInfo openInvoke)
    {
        var def = ft.GetGenericTypeDefinition();
        var actual = ft.GetGenericArguments();
        bool returnsValue = def.FullName.StartsWith("System.Func`", StringComparison.Ordinal);
        string key = (returnsValue ? "F" : "A") + actual.Length;
        if (!_delegateInvokeAdapters.TryGetValue(key, out var mb))
        {
            mb = DelegateInvokeAdapterHolder().DefineMethod(
                (returnsValue ? "InvokeFunc" : "InvokeAction") + actual.Length,
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig);
            // delegate-frame-residual: the ENCODING workaround's own frame — a MethodSpec that moves the composite type off the
            // TypeSpec PersistedAssemblyBuilder cannot encode. It stands for no CIR declaration and decides nothing.
            var gps = mb.DefineGenericParameters(Enumerable.Range(1, actual.Length)
                .Select(i => returnsValue && i == actual.Length ? "TResult" : "T" + i).ToArray());
            var delegateType = ConstructedType(def, gps);
            var invokeParams = returnsValue ? gps.Take(gps.Length - 1).Cast<Type>().ToArray() : gps.Cast<Type>().ToArray();
            mb.SetReturnType(returnsValue ? gps[^1] : Bcl("System.Void"));
            mb.SetParameters(new[] { delegateType }.Concat(invokeParams).ToArray());
            var il = mb.GetILGenerator();
            for (int i = 0; i <= invokeParams.Length; i++) il.Emit(OpCodes.Ldarg, i);
            // member-lookup-residual: a delegate has exactly one Invoke (ECMA-335 II.14.6) — no candidate set to choose from
            EmitMethod(il, OpCodes.Callvirt, AnchorOn(delegateType, openInvoke));
            il.Emit(OpCodes.Ret);
            _delegateInvokeAdapters[key] = mb;
        }
        return mb.MakeGenericMethod(actual);
    }

    // `openInvoke` is the DECLARATION the node named; anchoring it onto the call site's constructed delegate is
    // mechanical, and the adapter arm needs the same declaration for the body it synthesizes.
    void EmitDelegateInvoke(ILGenerator il, Type ft, MethodInfo openInvoke)
    {
        if (NeedsDelegateInvokeAdapter(ft)) EmitMethod(il, OpCodes.Call, DelegateInvokeAdapter(ft, openInvoke));
        else EmitMethod(il, OpCodes.Callvirt, AnchorOn(ft, openInvoke));
    }

    // The delegate a construction builds is the one its node names: bir2cir decided which delegate the construction
    // physically is (its natural one, or the slot's — including authoring a void-to-value adapter when no method
    // pointer could be compatible at all), and stated it as `funcType` + `delegateCtorRef`. Nothing is chosen here.
    void EmitDelegateCtor(ILGenerator il, MemberRefNode reference)
    {
        var ctor = RequiredRef<ConstructorInfo>(reference, "a delegate construction");
        // PersistableConstructor already encodes composite open owners without changing their identity.
        // Keep ldftn/ldvirtftn and newobj in this body: passing the method pointer through an IntPtr
        // helper parameter loses the target-method information needed to verify delegate construction.
        EmitConstructor(il, OpCodes.Newobj, ctor);
    }

    // Runtime members of delegate TypeBuilders declared by CIR. Reflection.Emit cannot reflect members from an
    // unbaked generic TypeBuilder instantiation, so construction/invocation anchors through these declared handles.
    readonly Dictionary<TypeBuilder, ConstructorBuilder> _declaredDelegateCtors = new();

    ConstructorInfo LocalDelegateConstructor(Type type)
    {
        var open = IsGenericInst(type) ? type.GetGenericTypeDefinition() : type;
        if (open is not TypeBuilder builder || !_declaredDelegateCtors.TryGetValue(builder, out var constructor))
            throw new InvalidOperationException($"ilemit: '{type}' has no locally declared delegate constructor");
        return type == open ? constructor : AnchorConstructor(type, constructor);
    }

    // A generic INSTANTIATION test that does NOT depend on `IsGenericType`, whose value for a TypeBuilderInstantiation is
    // version-dependent and unreliable (SDK 10.0.101 empirically reports IsGenericType=TRUE for a TypeBuilder-defined
    // generic delegate instantiated over concrete args; older Reflection.Emit reported FALSE — the measurement was
    // taken on a wide `KFunc`) — the generic-arg list, by contrast, is ALWAYS populated. All
    // TypeBuilder-instantiation branching here keys on this, never on IsGenericType.
    static bool IsGenericInst(Type t) => !t.IsGenericParameter && t.GetGenericArguments().Length > 0;


    void DefineDelegateMembers(TypeInfo ti)
    {
        var constructor = ti.TypeDeclaration.Ctors.Value.Single();
        var method = ti.TypeDeclaration.Methods.Value.Single();
        var parameters = method.Params.Select(p => MapSignatureSlot(p.Type)).ToArray();
        var result = MapSignatureSlot(method.Ret);
        var constructorSlots = constructor.Params.Select(p => MapSignatureSlot(p.Type)).ToArray();
        var ctor = ti.TB.DefineConstructor(
            AccessOf(constructor.Vis) | MethodAttributes.HideBySig | MethodAttributes.RTSpecialName | MethodAttributes.SpecialName,
            CallingConventions.Standard, constructorSlots.Select(p => p.Type).ToArray(),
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
        _declaredDelegateCtors[ti.TB] = ctor;
        RecordMethodDefinition(ti, method, invoke);
    }

}
