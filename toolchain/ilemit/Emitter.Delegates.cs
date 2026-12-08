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
    readonly Dictionary<TypeBuilder, MethodBuilder> _declaredDelegateInvokes = new();

    ConstructorInfo LocalDelegateConstructor(Type type)
    {
        var open = IsGenericInst(type) ? type.GetGenericTypeDefinition() : type;
        if (open is not TypeBuilder builder || !_declaredDelegateCtors.TryGetValue(builder, out var constructor))
            throw new InvalidOperationException($"ilemit: '{type}' has no locally declared delegate constructor");
        return type == open ? constructor : AnchorConstructor(type, constructor);
    }

    ConstructorInfo DelegateCtor(Type ft)
    {
        var sig = new[] { Bcl("System.Object"), Bcl("System.IntPtr") };
        // #150: key the self-defined-delegate ctor fast-path on IsGenericInst (GetGenericArguments-based), SYMMETRIC with
        // InvokeOf/ContainsTypeBuilder. `IsGenericType` is UNRELIABLE for a TypeBuilderInstantiation across Reflection.Emit
        // versions (see IsGenericInst) — was `ft.IsGenericType`, which only fires because this SDK happens to report True;
        // a version reporting False would skip this branch and hit `ft.GetConstructor(sig)` on the un-baked builder
        // instantiation -> NotSupportedException. GetGenericArguments().Length is always populated, so this is robust.
        if (IsGenericInst(ft) && ft.GetGenericTypeDefinition() is TypeBuilder dtb && _declaredDelegateCtors.TryGetValue(dtb, out var dctor))
            return AnchorConstructor(ft, dctor);
        return (IsGenericInst(ft) && ContainsTypeBuilder(ft))
            // member-lookup-residual: a delegate has exactly one .ctor(object, native int) (ECMA-335 II.14.6) — no candidate set to choose from
            ? AnchorConstructor(ft, ft.GetGenericTypeDefinition().GetConstructor(sig))
            // member-lookup-residual: a delegate has exactly one .ctor(object, native int) (ECMA-335 II.14.6) — no candidate set to choose from
            : ft.GetConstructor(sig);
    }

    // A generic INSTANTIATION test that does NOT depend on `IsGenericType`, whose value for a TypeBuilderInstantiation is
    // version-dependent and unreliable (SDK 10.0.101 empirically reports IsGenericType=TRUE for a TypeBuilder-defined
    // generic delegate instantiated over concrete args; older Reflection.Emit reported FALSE — the measurement was
    // taken on a wide `KFunc`) — the generic-arg list, by contrast, is ALWAYS populated. All
    // TypeBuilder-instantiation branching here keys on this, never on IsGenericType.
    static bool IsGenericInst(Type t) => !t.IsGenericParameter && t.GetGenericArguments().Length > 0;

    // The delegate's `Invoke` method, bridged via TypeBuilder.GetMethod for a TypeBuilder-involving instantiation.
    MethodInfo InvokeOf(Type ft)
    {
        if (IsGenericInst(ft) && ft.GetGenericTypeDefinition() is TypeBuilder dtb && _declaredDelegateInvokes.TryGetValue(dtb, out var invoke))
            return AnchorMethod(ft, invoke);
        if (IsGenericInst(ft) && ContainsTypeBuilder(ft))
            // member-lookup-residual: a delegate has exactly one Invoke (ECMA-335 II.14.6) — no candidate set to choose from
            return AnchorMethod(ft, ft.GetGenericTypeDefinition().GetMethod("Invoke"));
        // member-lookup-residual: a delegate has exactly one Invoke (ECMA-335 II.14.6) — no candidate set to choose from
        return ft.GetMethod("Invoke");
    }

    // The delegate's RETURN / PARAMETER .NET types from a structured `funcType` (a Fn node) — carried by the BIR, so we
    // never reflect the Invoke of a TypeBuilder-baked delegate (unreliable on an un-baked generic instantiation). The
    // funcType is always a structured Fn node (#37/#49).
    Type FuncRetType(TypeNode type) =>
        type is TypeNode.Fn fn
            ? MapType(fn.Ret) : throw new NotSupportedException("funcType is not a structured fn node");

    List<Type> FuncArgTypes(TypeNode type) =>
        type is TypeNode.Fn fn
            ? fn.DelegateParams.Select(MapType).ToList()
            : throw new NotSupportedException("funcType is not a structured fn node");

    // Resolve the exact physical family selected in CIR. In a stdlib self-build the matching kind:"delegate"
    // declaration is in `_types`; every app resolves the same metadata identity from its stdlib reference.
    Type CanonicalDelegateDef(string baseName, int genericArity)
    {
        var name = CompilerServicesNs + baseName + "`" + genericArity;
        return _types.TryGetValue(name, out var own) ? own.AsType : ResolveType(name);
    }

    Type CanonicalFuncType(Type[] args, Type ret)
    {
        var all = args.Append(ret).ToArray();
        return ConstructedType(CanonicalDelegateDef("KFunc", all.Length), all);
    }

    Type CanonicalActionType(Type[] args) =>
        ConstructedType(CanonicalDelegateDef("KAction", args.Length), args);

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
        var invoke = ti.TB.DefineMethod(
            method.Name,
            AccessOf(method.Vis) | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Virtual);
        invoke.SetSignature(result.Type, result.Required, result.Optional, parameters.Select(p => p.Type).ToArray(),
            parameters.Select(p => p.Required).ToArray(), parameters.Select(p => p.Optional).ToArray());
        if (result.HasModifiers || parameters.Any(p => p.HasModifiers))
            _declaredMethodSignatures[invoke] = new(result, parameters);
        invoke.SetImplementationFlags(MethodImplAttributes.Runtime | MethodImplAttributes.Managed);
        _declaredDelegateCtors[ti.TB] = ctor;
        _declaredDelegateInvokes[ti.TB] = invoke;
        RecordMethodDefinition(ti, method, invoke);
        ti.MethodsBySig.Add(DefinitionSigKey(method.Name, method), invoke);
    }

}
