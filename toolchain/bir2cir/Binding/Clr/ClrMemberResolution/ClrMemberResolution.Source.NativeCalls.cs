using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    // This record carries a selected reflection declaration, not a second
    // lookup catalog. The shared scalar selectors remain the only matchers.
    sealed record NativeCallSelection(MethodInfo Declaration, BirMemberReference Reference,
        string Dispatch, TypeNode Return);

    // A fixed compiler protocol states its owner and the member it needs. Bind that declaration where the
    // operand is made; no extension discovery or later signature selection is involved.
    internal static BirNativeInstance BindDeclaredParameterlessInstance(ReferenceMetadataIndex refs,
        TypeNode.Fqn type, string name, IBirExpression receiver)
    {
        var owner = refs.ResolveSelectedType(type);
        var method = owner.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SingleOrDefault(candidate => candidate.Name == name && !candidate.IsGenericMethod
                && candidate.GetParameters().Length == 0)
            ?? throw new NotSupportedException($"The selected CLR declaration '{owner}' has no parameterless '{name}'");
        var plan = NativeMethodSelection(null, refs, method, owner, type.Args, Dispatch(method, owner, false));
        var declaring = (TypeNode.Fqn)plan.Reference.DeclaringType.Value;
        var call = new BirNativeInstance {
            Type = type, Method = name, Recv = OptionalField<IBirExpression>.Of(receiver), Args = Array.Empty<IBirExpression>(),
            Ret = SupertypeGraph.SubstOwnerTvs(plan.Return, declaring.Args ?? []), Dispatch = plan.Dispatch,
        };
        WriteNativeMethodSelection(call, plan, refs);
        return call;
    }

    static void ResolveNativeCallsSource(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, BirGraphValue node,
        bool metadataBuild = false)
    {
        switch (node)
        {
            case BirNew construction when !construction.MemberRef.HasValue || construction.ConstructorNativeKey.HasValue
                || construction.ConstructorDeclarationId.HasValue:
                if (construction.Type.OrDefault() is TypeNode.Fqn referenced
                    && (referenced.DeclarationAssembly != null || !bindingLocalTypes.Contains(referenced.Name)))
                    ResolveNativeConstructorSource(bindingLocalTypes, bindingReferences, construction, referenced, construction.ArgTypes.OrDefault(),
                        construction.Args.OrDefault(), construction.MemberSignature.OrDefault(),
                        construction.ConstructorDeclarationId.OrDefault(), construction.ConstructorNativeKey.OrDefault(), metadataBuild);
                break;
            case BirNewClr construction when !construction.MemberRef.HasValue || construction.ConstructorNativeKey.HasValue:
                if (construction.Type.OrDefault() is TypeNode.Fqn owner)
                    ResolveNativeConstructorSource(bindingLocalTypes, bindingReferences, construction, owner, construction.ArgTypes.OrDefault(),
                        construction.Args.OrDefault(), construction.MemberSignature.OrDefault(), null, construction.ConstructorNativeKey.OrDefault(), metadataBuild);
                break;
            case BirNativeStatic call when call.MemberRef.HasValue && !call.NativeMethodKey.HasValue:
                // An earlier owning binder has already linked this exact
                // declaration, not an overload-search descriptor.
                call.ResolvedMemberReturn = call.ResolvedMemberReturn.HasValue ? call.ResolvedMemberReturn
                    : BirGraphValue.CopyType(call.MemberRef.Value.ReturnType.Value);
                call.ArgTypes = default; call.ResolvedMemberParams = default;
                break;
            case BirNativeStatic call:
                ResolvePlainNativeCallSource(bindingLocalTypes, bindingReferences, call, call.Type.OrDefault(), call.Method.OrDefault(),
                    call.ArgTypes.OrDefault(), call.ResolvedMemberParams.OrDefault(), false, false, call.Args.OrDefault());
                break;
            case BirNativeInstance call when call.MemberRef.HasValue && call.Dispatch.HasValue && !call.NativeMethodKey.HasValue:
                // An earlier owning binder has already linked this exact
                // declaration and dispatch, not an overload-search descriptor.
                call.ResolvedMemberReturn = call.ResolvedMemberReturn.HasValue ? call.ResolvedMemberReturn
                    : BirGraphValue.CopyType(call.MemberRef.Value.ReturnType.Value);
                call.ArgTypes = default; call.ResolvedMemberParams = default;
                break;
            case BirNativeInstance call:
                ResolvePlainNativeCallSource(bindingLocalTypes, bindingReferences, call, call.Type.OrDefault(), call.Method.OrDefault(),
                    call.ArgTypes.OrDefault(), call.ResolvedMemberParams.OrDefault(), true, call.Super.OrDefault(), call.Args.OrDefault());
                break;
            case BirGenericStatic call:
                ResolveGenericNativeCallSource(bindingLocalTypes, bindingReferences, call, call.Type.OrDefault(), call.Method.OrDefault(),
                    call.ResolvedMemberParams.OrDefault(), call.Args.OrDefault(), false, false,
                    call.MemberRef.HasValue, call.ResolvedMemberReturn.IsPresent);
                break;
            case BirGenericInstance call:
                ResolveGenericNativeCallSource(bindingLocalTypes, bindingReferences, call, call.Type.OrDefault(), call.Method.OrDefault(),
                    call.ResolvedMemberParams.OrDefault(), call.Args.OrDefault(), true, call.Super.OrDefault(),
                    call.MemberRef.HasValue, call.ResolvedMemberReturn.IsPresent);
                break;
            case BirBoundClrDelegate construction:
                ResolveNativeDelegateSource(bindingLocalTypes, bindingReferences, construction, construction.ClrType.OrDefault(),
                    construction.Method.OrDefault(), construction.NativeMethodKey.OrDefault(), true);
                break;
            case BirClrStaticDelegate construction:
                ResolveNativeDelegateSource(bindingLocalTypes, bindingReferences, construction, construction.ClrType.OrDefault(),
                    construction.Method.OrDefault(), construction.NativeMethodKey.OrDefault(), false);
                break;
            case BirConstrainedCall call:
                ResolveConstrainedNativeCallSource(bindingLocalTypes, bindingReferences, call);
                break;
        }
    }

    static List<TypeNode> NativeArgumentTypes(TypeNode[] arguments)
        => arguments?.Where(type => type != null).ToList() ?? new List<TypeNode>();

    static void ResolveNativeConstructorSource(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, BirGraphValue node, TypeNode.Fqn owner,
        TypeNode[] argumentTypes, IBirExpression[] arguments, TypeNode[] selectedSignature, string identity, string nativeKey, bool metadataBuild)
    {
        var open = ResolveOwnerType(owner, refs: bindingReferences)
            ?? throw new InvalidOperationException($"bir2cir: newClr owner '{owner.Name}' does not resolve to a .NET type");
        TypeNode Slot(TypeNode type) => metadataBuild ? type : BirTypeLowering.CanonicalPhysicalSlotType(type);
        var signature = NativeArgumentTypes(argumentTypes).Select(Slot).ToList();
        var ownerArguments = owner.Args?.Select(Slot).ToArray();
        List<ConstructorInfo> Candidates() => open.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Where(constructor => constructor.GetParameters().Length == signature.Count).ToList();
        // Only the real BirNew producer carries the selected constructor ID; every
        // other construction carries the native key its producer selected.
        var selected = identity != null ? bindingReferences.SelectConstructorDeclaration(Candidates(), identity)
            : nativeKey != null ? bindingReferences.SelectedNativeConstructor(open, nativeKey)
            : throw new InvalidOperationException($"bir2cir: construction of '{owner.Name}' ({DescArgs(signature)}) "
                + "carries no selected constructor; its producer must record the declaration it selected");

        // Metadata emits the selected source TypeDef and its raw declaration
        // slots, not its runtime alias (which may have a different generic arity).
        var physicalReference = metadataBuild
            ? ClrMemberReferences.MetadataDeclaration(bindingReferences, selected,
                new TypeNode.Fqn(selected.DeclaringType.FullName, ownerArguments))
            : ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes, selected, MemberRefNode.Kinds.Ctor, open, ownerArguments);
        CoerceNativeConstructorViews(bindingReferences, arguments, selected.GetParameters(), signature, ownerArguments,
            metadataBuild ? physicalReference.ParameterTypes.ToArray() : null);
        var reference = BirMemberReference.FromPhysical(physicalReference);
        if (metadataBuild)
        {
            if (arguments?.Length == physicalReference.ParameterTypes.Length)
                for (var index = 0; index < arguments.Length; index++)
                    MarkDelegateSlot((BirGraphValue)arguments[index], SupertypeGraph.SubstOwnerTvs(
                        physicalReference.ParameterTypes[index], ownerArguments ?? []), bindingReferences, bindingLocalTypes, metadataBuild: true);
        }
        else StampNativeDelegateArgumentTargets(bindingLocalTypes, bindingReferences, arguments, Array.Empty<TypeNode>(), selected,
            ownerArguments ?? Array.Empty<TypeNode>());
        MarkFunctionParameters(node, selectedSignature);
        switch (node)
        {
            case BirNew construction:
                construction.MemberRef = reference;
                construction.ResolvedMemberReturn = new TypeNode.Fqn("void");
                construction.ArgTypes = default; construction.MemberSignature = default;
                construction.ConstructorDeclarationId = default; construction.ConstructorNativeKey = default;
                break;
            case BirNewClr construction:
                construction.MemberRef = reference;
                construction.ResolvedMemberReturn = new TypeNode.Fqn("void");
                construction.ConstructorNativeKey = default;
                construction.ArgTypes = default; construction.MemberSignature = default;
                break;
        }
    }

    // A constructor head slot may require the already-sanctioned readonly→
    // mutable view. The cast owns the SAME operand, including nested anchors.
    static void CoerceNativeConstructorViews(ReferenceMetadataIndex bindingReferences, IBirExpression[] arguments, ParameterInfo[] parameters,
        IReadOnlyList<TypeNode> signature, TypeNode[] ownerArguments, TypeNode[] metadataParameters = null)
    {
        if (arguments == null || arguments.Length != parameters.Length) return;
        for (var index = 0; index < parameters.Length; index++)
        {
            var declared = metadataParameters == null ? ClrDeclarationMatching.MemberSigOf(bindingReferences, parameters[index].ParameterType)
                : metadataParameters[index];
            var closed = ownerArguments is { Length: > 0 } ? SupertypeGraph.SubstOwnerTvs(declared, ownerArguments) : declared;
            if (CollectionViewFaces.IsViewSeam(signature[index], closed) && arguments[index] is { } actual)
                arguments[index] = new BirCast { Type = closed, E = OptionalField<IBirExpression>.Of(actual) };
        }
    }

    static NativeCallSelection NativeMethodSelection(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, MethodInfo declaration, Type open,
        TypeNode[] ownerArguments, string dispatch)
    {
        // The selected override owns crossing/generic facts. A constrained
        // instruction instead names its virtual root slot, never the body.
        var target = dispatch == "constrained" ? ConstrainedSlot(declaration, open) : declaration;
        var reference = ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes, target,
            MemberRefNode.Kinds.Method, open, ownerArguments);
        var declaredReturn = target == declaration
            ? reference.ReturnType
            : ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes, declaration,
                MemberRefNode.Kinds.Method, open, ownerArguments).ReturnType;
        return new(declaration, BirMemberReference.FromPhysical(reference), dispatch, SignatureValueTypes.Of(declaredReturn));
    }

    internal static void LinkReferencedColdCall(IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs,
        BirGraphValue call, TypeNode receiverType, string hotKey, BirMemberReference linkedHot, TypeNode[] signature,
        IBirExpression[] arguments, bool instance, bool superCall, string linkedDispatch = null, string linkedReceiverMode = null)
    {
        var receiver = receiverType as TypeNode.Fqn;
        var open = linkedHot == null && receiver != null ? ResolveOwnerType(receiver, refs) : null;
        var hot = linkedHot != null ? refs.ResolveSelectedMethod(linkedHot) : hotKey != null && open != null
            ? ClrDeclarationMatching.MethodForNativeKey(refs, open, call.ApplicationTypeArguments.OrEmpty().Length, instance, hotKey)
            : null;
        if (hot == null || hot.IsStatic == instance)
            throw new InvalidOperationException($"bir2cir: referenced suspend call on '{receiver?.Name}' has no selected hot MethodDef");
        var cold = ReferenceMetadataIndex.PublishedColdEntry(hot);
        var dispatch = !instance ? null : linkedHot == null ? Dispatch(cold, open, superCall) : linkedDispatch
            ?? throw new InvalidOperationException("bir2cir: linked suspend call has no selected dispatch");
        var plan = linkedHot == null ? NativeMethodSelection(localTypes, refs, cold, open, receiver.Args, dispatch)
            : LinkedColdSelection();
        WriteNativeMethodSelection(call, plan, refs);
        var name = plan.Reference.Name.Value;
        switch (call)
        {
            case BirNativeStatic stat: stat.Method = name; break;
            case BirNativeInstance member: member.Method = name; member.Dispatch = dispatch; break;
            case BirGenericStatic stat: stat.Method = name; break;
            case BirGenericInstance member:
                member.Method = name; member.Dispatch = dispatch;
                member.ReceiverMode = linkedReceiverMode ?? ((open ?? hot.DeclaringType).IsValueType || dispatch == "constrained" ? "address" : "value");
                break;
        }
        var declaringArguments = ((TypeNode.Fqn)plan.Reference.DeclaringType.Value).Args ?? [];
        StampNativeDelegateArgumentTargets(localTypes, refs, arguments, call.ApplicationTypeArguments.OrEmpty(), cold, declaringArguments);
        MarkFunctionParameters(call, signature);

        NativeCallSelection LinkedColdSelection()
        {
            // A linked hot target already supplies the declaring application
            // in the caller's physical frame. Do not project those arguments again.
            var application = (TypeNode.Fqn)linkedHot.DeclaringType.Value;
            var reference = ClrMemberReferences.MethodOnPhysicalOwner(refs, localTypes,
                cold, hot.DeclaringType, application.Args ?? []);
            return new(cold, BirMemberReference.FromPhysical(reference), dispatch, SignatureValueTypes.Of(reference.ReturnType));
        }
    }

    static void ResolvePlainNativeCallSource(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, BirGraphValue node, TypeNode ownerType, string name,
        TypeNode[] argumentTypes, TypeNode[] selectedSignature, bool instance, bool superCall, IBirExpression[] arguments)
    {
        TypeNode.Fqn owner; Type open;
        if (instance && ownerType is TypeNode.Array)
        {
            open = ClrDeclarationMatching.SystemArrayMlc(bindingReferences) ?? throw new InvalidOperationException(
                "bir2cir: clrInstance array-owner method could not resolve System.Array");
            owner = bindingReferences.ScopedTypeNode(open);
            ((BirNativeInstance)node).Type = owner;
        }
        else if (ownerType is TypeNode.Fqn named)
        {
            owner = named;
            open = ResolveOwnerType(owner, refs: bindingReferences) ?? throw new InvalidOperationException(
                $"bir2cir: {(instance ? "clrInstance" : "clrStatic")} owner '{owner.Name}' does not resolve to a .NET type");
        }
        else return;
        var key = node is BirNativeStatic stat ? stat.NativeMethodKey.OrDefault() : ((BirNativeInstance)node).NativeMethodKey.OrDefault();
        var selected = key != null
            ? ClrDeclarationMatching.MethodForNativeKey(bindingReferences, open, node.ApplicationTypeArguments.OrEmpty().Length, instance, key)
            : throw new InvalidOperationException($"bir2cir: {(instance ? "clrInstance" : "clrStatic")} '{owner.Name}.{name}' "
                + $"({DescArgs(NativeArgumentTypes(argumentTypes))}) carries no selected native method; its producer must record the declaration it selected");
        var plan = NativeMethodSelection(bindingLocalTypes, bindingReferences, selected, open, owner.Args, instance ? Dispatch(selected, open, superCall) : null);
        WriteNativeMethodSelection(node, plan, bindingReferences);
        StampNativeDelegateArgumentTargets(bindingLocalTypes, bindingReferences, arguments, node.ApplicationTypeArguments.OrEmpty(), selected, owner.Args ?? Array.Empty<TypeNode>());
        MarkFunctionParameters(node, selectedSignature);
        switch (node)
        {
            case BirNativeStatic call:
                call.ArgTypes = default; call.ResolvedMemberParams = default; call.NativeMethodKey = default; break;
            case BirNativeInstance call:
                call.ArgTypes = default; call.ResolvedMemberParams = default; call.NativeMethodKey = default; call.Dispatch = plan.Dispatch; break;
        }
    }

    static void ResolveGenericNativeCallSource(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, BirGraphValue node, TypeNode ownerType, string name,
        TypeNode[] signature, IBirExpression[] arguments, bool instance, bool superCall,
        bool hasReference, bool returnPresent)
    {
        if (hasReference && returnPresent)
        {
            ClearNativeGenericDescriptor(node);
            return;
        }
        if (returnPresent) throw new InvalidOperationException(
            "bir2cir: generic external call carries a declared-return stamp without its resolved memberRef");
        var owner = ownerType as TypeNode.Fqn;
        var open = owner != null ? ResolveOwnerType(owner, refs: bindingReferences) : null;
        if (open == null || name == null) throw new InvalidOperationException(
            $"bir2cir: generic external call '{owner?.Name ?? "<unknown>"}.{name ?? "<unknown>"}' does not resolve to a declaration in the reference set");
        var arity = node.ApplicationTypeArguments.OrEmpty().Length;
        if (signature == null || signature.Length != (arguments?.Length ?? 0) || signature.Any(type => type == null))
            throw new InvalidOperationException($"bir2cir: generic external call '{owner.Name}.{name}<{arity}>' carries no usable frontend-resolved parameter vector");
        // Match the selected OPEN declaration, never close its type TVs before
        // choosing between overloads. A unique name/arity alone is not evidence.
        var key = node is BirGenericStatic stat ? stat.NativeMethodKey.OrDefault() : ((BirGenericInstance)node).NativeMethodKey.OrDefault();
        var selected = key != null ? ClrDeclarationMatching.MethodForNativeKey(bindingReferences, open, arity, instance, key)
            : throw new InvalidOperationException($"bir2cir: generic external call '{owner.Name}.{name}<{arity}>' carries no "
                + "selected native method; its producer must record the declaration it selected");
        var plan = NativeMethodSelection(bindingLocalTypes, bindingReferences, selected, open, owner.Args, instance ? Dispatch(selected, open, superCall) : null);
        WriteNativeMethodSelection(node, plan, bindingReferences);
        if (node is BirGenericInstance call)
        {
            call.Dispatch = plan.Dispatch; call.ReceiverMode = open.IsValueType ? "address" : "value";
        }
        StampNativeDelegateArgumentTargets(bindingLocalTypes, bindingReferences, arguments, node.ApplicationTypeArguments.OrEmpty(), selected, owner.Args ?? Array.Empty<TypeNode>());
        MarkFunctionParameters(node, signature);
        ClearNativeGenericDescriptor(node);
    }

    internal static void MarkFunctionParameters(BirGraphValue node, TypeNode[] signature)
    {
        if (signature?.Any(type => DelegateSlotCore(type) is TypeNode.Fn) == true)
            node.SelectedFunctionParameters = signature.Select(type => DelegateSlotCore(type) as TypeNode.Fn).ToArray();
    }

    static void ClearNativeGenericDescriptor(BirGraphValue node)
    {
        if (node is BirGenericStatic stat) { stat.ResolvedMemberParams = default; stat.NativeMethodKey = default; }
        else if (node is BirGenericInstance instance) { instance.ResolvedMemberParams = default; instance.NativeMethodKey = default; }
    }

    static void ResolveNativeDelegateSource(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, BirGraphValue node, TypeNode ownerType, string name,
        string key, bool instance)
    {
        if (ownerType is not TypeNode.Fqn owner) return;
        var kind = instance ? "newBoundClrDelegate" : "newClrStaticDelegate";
        var open = ResolveOwnerType(owner, refs: bindingReferences)
            ?? throw new InvalidOperationException($"bir2cir: {kind} owner '{owner.Name}' does not resolve to a .NET type");
        var selected = key != null
            ? ClrDeclarationMatching.MethodForNativeKey(bindingReferences, open, node.ApplicationTypeArguments.OrEmpty().Length, instance, key)
            : throw new InvalidOperationException($"bir2cir: {kind} '{owner.Name}.{name}' carries no selected native method; "
                + "its producer must record the declaration it selected");
        // ldftn names the selected declaration, not a constrained call target.
        WriteNativeMethodSelection(node, NativeMethodSelection(bindingLocalTypes, bindingReferences, selected, open, owner.Args, null), bindingReferences);
        switch (node)
        {
            case BirClrStaticDelegate stat: stat.ArgTypes = default; stat.NativeMethodKey = default; break;
            case BirBoundClrDelegate bound: bound.NativeMethodKey = default; break;
        }
    }

    static void ResolveConstrainedNativeCallSource(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, BirConstrainedCall call)
    {
        call.Super = default;
        // ContainsKey in the original input includes explicit null.
        if (call.MemberRef.IsPresent) { call.NativeMethodKey = default; return; }
        if (call.Iface.OrDefault() is not TypeNode.Fqn owner || !call.Method.HasValue) return;
        var name = call.Method.Value;
        if (!call.Args.HasValue) throw new InvalidOperationException(
            $"bir2cir: constrained call '{owner.Name}.{name}' requires an 'args' array");
        // A module-local owner is bound by its local declaration, not by the imported holder of the same name.
        if (owner.DeclarationAssembly == null && bindingLocalTypes.Contains(owner.Name)) return;
        var open = ResolveOwnerType(owner, refs: bindingReferences) ?? throw new InvalidOperationException(
            $"bir2cir: constrained call '{owner.Name}.{name}' names no local or referenced interface");
        var arity = call.TypeArgs.OrEmpty().Length;
        var selected = call.NativeMethodKey.HasValue
            ? ClrDeclarationMatching.MethodForNativeKey(bindingReferences, open, arity, true, call.NativeMethodKey.Value)
            : throw new InvalidOperationException($"bir2cir: constrained call '{owner.Name}.{name}' carries no selected "
                + "native method; its producer must record the declaration it selected");
        WriteNativeMethodSelection(call, NativeMethodSelection(bindingLocalTypes, bindingReferences, selected, open, owner.Args ?? Array.Empty<TypeNode>(), null), bindingReferences);
        StampNativeDelegateArgumentTargets(bindingLocalTypes, bindingReferences, call.Args.Value, call.TypeArgs.OrEmpty(), selected, owner.Args ?? Array.Empty<TypeNode>());
        MarkFunctionParameters(call, call.ResolvedMemberParams.OrDefault() ?? call.Sig.OrDefault());
        call.NativeMethodKey = default;
        call.ResolvedMemberParams = default;
    }

    static void WriteNativeMethodSelection(BirGraphValue node, NativeCallSelection selected, ReferenceMetadataIndex refs)
    {
        // The operand's method type arguments are the selected CLR definition's: ilemit requires the two counts to
        // agree. A Kotlin generic declaration bound to a non-generic CLR method keeps its Kotlin type arguments only
        // on the Kotlin side, so they leave this node; any other disagreement is a binding defect.
        var arity = selected.Declaration.IsGenericMethod ? selected.Declaration.GetGenericArguments().Length : 0;
        var supplied = node.ApplicationTypeArguments.OrEmpty().Length;
        if (supplied != arity)
        {
            if (arity != 0)
                throw new InvalidOperationException(
                    $"bir2cir: {selected.Declaration.DeclaringType}.{selected.Declaration.Name} declares {arity} method type "
                    + $"parameter(s), but its call supplies {supplied}");
            node.ApplicationTypeArguments = default;
        }
        var parameters = NativeResolvedMethodTypeParameters(selected.Declaration, node.ApplicationTypeArguments.OrEmpty().Length, refs);
        switch (node)
        {
            case BirNativeStatic call:
                call.MemberRef = selected.Reference; call._resolvedMethodTypeParams = parameters; call.ResolvedMemberReturn = selected.Return; break;
            case BirNativeInstance call:
                call.MemberRef = selected.Reference; call._resolvedMethodTypeParams = parameters; call.ResolvedMemberReturn = selected.Return; break;
            case BirGenericStatic call:
                call.MemberRef = selected.Reference; call._resolvedMethodTypeParams = parameters; call.ResolvedMemberReturn = selected.Return; break;
            case BirGenericInstance call:
                call.MemberRef = selected.Reference; call._resolvedMethodTypeParams = parameters; call.ResolvedMemberReturn = selected.Return; break;
            case BirBoundClrDelegate call:
                call.MemberRef = selected.Reference; call._resolvedMethodTypeParams = parameters; call.ResolvedMemberReturn = selected.Return; break;
            case BirClrStaticDelegate call:
                call.MemberRef = selected.Reference; call._resolvedMethodTypeParams = parameters; call.ResolvedMemberReturn = selected.Return; break;
            case BirConstrainedCall call:
                call.MemberRef = selected.Reference; call._resolvedMethodTypeParams = parameters; call.ResolvedMemberReturn = selected.Return; break;
        }
    }
}
