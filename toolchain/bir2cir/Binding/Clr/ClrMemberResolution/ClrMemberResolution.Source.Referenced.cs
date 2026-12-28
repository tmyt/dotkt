using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    internal static void ResolveReferencedStaticCalls(BirGraphValue root, ReferenceMetadataIndex refs,
        IReadOnlySet<string> localTypes,
        IReadOnlySet<string> localDeclarationIds, string file = null)
    {
        localTypes = localTypes ?? new HashSet<string>();
        localDeclarationIds ??= new HashSet<string>();
        void Walk(BirGraphValue node, string context)
        {
            if (node is IBirExecutablePayload) return;
            var childContext = ReferencedSourceDeclarationContext(node, context);
            node.VisitOwnChildSlots((_, _, slot) => Walk(slot.Value, childContext));
            if (node.LocalMethodDefinition != null) return;
            if (node is BirCallStatic { RuntimeStaticSlot: not null } runtime)
            {
                LocalRuntimeStaticCalls.BindReferenceIfExternal(runtime, refs);
                return;
            }
            var input = ReadSourceReferencedCall(node, refs, localDeclarationIds);
            if (input != null && PlanReferencedCall(input, context, refs, localTypes) is { } plan)
                WriteSourceReferencedCall(localTypes, refs, node, plan);
        }
        Walk(root, file ?? "<unknown>");
    }

    static string ReferencedSourceDeclarationContext(BirGraphValue node, string fallback)
    {
        var (name, body, position) = node switch {
            BirFunctionDeclaration method => (method.Name.OrDefault(), method.Body.HasValue, method.Pos.OrDefault()),
            BirClosureDefinition closure => (closure.Name.OrDefault(), closure.Body.HasValue, (BirDeclarationPosition)null),
            _ => (null, false, null),
        };
        if (!body || name == null) return fallback;
        if (position?.F.OrDefault() is { } file && position.L.HasValue)
            return $"{file}:{position.L.Value}" + (position.C.HasValue ? $":{position.C.Value}" : "") + $": {name}";
        return $"{fallback}: {name}";
    }

    static ReferencedTarget SelectedMethod(TypeNode applied, string identity, string key)
    {
        if (applied is not TypeNode.Fqn owner) return null;
        if (identity != null) return new KotlinTarget(owner, identity, key);
        return key != null ? new NativeTarget(owner, key) : null;
    }

    // A published implementation of the selected override set is an applied
    // dispatch view, not a second choice for a keyed operand.
    internal static string PublishedInheritedCallIdentity(BirCallInstance call, ReferenceMetadataIndex refs)
        => call is { MemberRef.IsPresent: false, Overrides.HasValue: true }
            && call.DeclarationId.OrDefault() == null && call.NativeMethodKey.OrDefault() == null
            && call.OwnerType.OrDefault() is TypeNode.Fqn { KotlinAssembly: not null } owner
            ? refs.PublishedInheritedProjection(owner, RoundtripMetadata.SelectedOverrideIds(call.Overrides.Value)) : null;

    static ReferencedCallInput ReadSourceReferencedCall(BirGraphValue node, ReferenceMetadataIndex refs,
        IReadOnlySet<string> localIds)
    {
        // Purely native constrained operations are owned by ResolveConstrainedNativeCallSource.
        if (node is not (BirCallStatic or BirCallInstance or BirConstrainedCall { Target.SelectsKotlin: true }
            or BirNewDelegate or BirNewBoundDelegate))
            return null;
        var (linked, witness) = node switch {
            BirCallStatic c => (c.MemberRef.OrDefault(), c.NativeMethodKey.OrDefault()),
            BirCallInstance c => (c.MemberRef.OrDefault(), c.NativeMethodKey.OrDefault()),
            BirConstrainedCall c => (c.MemberRef.OrDefault(), c.NativeMethodKey.OrDefault()),
            BirNewDelegate c => (c.MemberRef.OrDefault(), null),
            BirNewBoundDelegate c => (c.MemberRef.OrDefault(), null),
            _ => throw new InvalidOperationException(),
        };
        var identity = node.DeclarationIdentityFact.OrDefault();
        if (identity != null && localIds.Contains(identity)) return null;
        if (linked != null)
        {
            if (identity == null && witness == null) return null;
            var method = refs.CheckLinkedMethod(linked, identity, witness)
                ?? throw new InvalidOperationException("bir2cir: existing member reference disagrees with the selected method");
            CheckNativeWitness(refs, method, witness);
            BindExternalMethod(node, linked, method);
            return null;
        }
        var applied = node switch {
            BirCallStatic c => c.Owner.OrDefault() ?? c.CalleeOwner.OrDefault() ?? c.OwnerType.OrDefault(),
            BirCallInstance c => c.OwnerType.OrDefault(),
            BirConstrainedCall c => c.Iface.OrDefault(),
            BirNewDelegate c => c.CalleeOwner.OrDefault(),
            BirNewBoundDelegate c => c.CalleeOwner.OrDefault() ?? c.OwnerType.OrDefault(),
            _ => throw new InvalidOperationException(),
        };
        if (identity == null && witness == null && node is BirCallInstance inherited)
        {
            identity = PublishedInheritedCallIdentity(inherited, refs);
            if (identity != null && localIds.Contains(identity)) return null;
        }
        var target = SelectedMethod(applied, identity, witness);
        if (target == null) return null;
        var arity = node.ApplicationTypeArguments.OrEmpty().Length;
        return node switch {
            BirCallStatic c => new(c.Tag, c.Method.OrDefault(), CompleteParameterCount(c.Sig), arity, target,
                c.PropertyName.OrDefault(), c.PropertyAccessor.OrDefault(), c.Prop.OrDefault(), false),
            BirCallInstance c => new(c.Tag, c.Method.OrDefault(), CompleteParameterCount(c.Sig),
                arity, target, c.PropertyName.OrDefault(), c.PropertyAccessor.OrDefault(), c.Prop.OrDefault(), c.Super.OrDefault()),
            BirConstrainedCall c => new(c.Tag, c.Method.OrDefault(), CompleteParameterCount(c.Sig),
                arity, target, c.PropertyName.OrDefault(), c.PropertyAccessor.OrDefault(), c.Prop.OrDefault(), c.Super.OrDefault()),
            BirNewDelegate c => new(c.Tag, c.Method.OrDefault(), CompleteParameterCount(c.Sig),
                arity, target, null, null, null, false),
            BirNewBoundDelegate c => new(c.Tag, c.Method.OrDefault(),
                CompleteParameterCount(c.Sig), arity, target, null, null, null, false),
            _ => throw new InvalidOperationException(),
        };
    }

    // The operand binder validates the current descriptor's slot count, not
    // the types that occupied those slots before representation lowering.
    static int? CompleteParameterCount(OptionalField<TypeNode[]> signature) =>
        signature.HasValue && Array.IndexOf(signature.Value, null) < 0 ? signature.Value.Length : null;

    // Consume the source selection at the same transition that installs
    // the exact external operand. Generic lowering can retain its origin.
    static void BindExternalMethod(BirGraphValue node, BirMemberReference reference, System.Reflection.MethodInfo selected)
    {
        if (node.ApplicationTypeArguments.OrEmpty().Length != 0 && node.DeclarationIdentityFact.OrDefault() is string id)
            node.SelectedGenericCallable = id;
        switch (node)
        {
            case BirCallStatic c: c.Target = c.Target.Bound(reference); break;
            case BirCallInstance c:
                c.MemberRef = reference;
                c.Target = BirInstanceTarget.Lowered(c.OwnerType) with {
                    SelectedBaseMethod = c.Recv.OrDefault() is BirThis ? selected : null };
                break;
            case BirConstrainedCall c: c.Target = c.Target.BindExternal(reference); break;
            case BirNewDelegate c: c.MemberRef = reference; c.DeclarationId = default; break;
            case BirNewBoundDelegate c: c.MemberRef = reference; c.DeclarationId = default; break;
            default: throw new InvalidOperationException("Expected a referenced method operand");
        }
    }

    static void WriteSourceReferencedCall(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, BirGraphValue node, ReferencedCallPlan plan)
    {
        if (plan.PropertySelected)
            switch (node)
            {
                case BirCallStatic call:
                    call.PropertyName = plan.PropertyName; call.PropertyAccessor = plan.PropertyKind;
                    call.Prop = default; call.Method = plan.PhysicalName;
                    if (plan.SetVirtual) call.Virtual = true;
                    break;
                case BirCallInstance call:
                    call.PropertyName = plan.PropertyName; call.PropertyAccessor = plan.PropertyKind;
                    call.Prop = default; call.Method = plan.PhysicalName;
                    if (plan.SetVirtual) call.Virtual = true;
                    break;
                case BirConstrainedCall call:
                    call.PropertyName = plan.PropertyName; call.PropertyAccessor = plan.PropertyKind;
                    call.Prop = default; call.Method = plan.PhysicalName;
                    if (plan.SetVirtual) call.Virtual = true;
                    break;
            }
        var signature = plan.Reference.ParameterTypes.Select(BirGraphValue.CopyType).ToArray();
        BindExternalMethod(node, BirMemberReference.FromPhysical(plan.Reference), plan.Declaration);
        OptionalField<TypeNode> RetainCarrierResultScope(OptionalField<TypeNode> current)
        {
            // The call can still request a different logical result. Only an
            // existing stamp for this same physical carrier inherits its scope.
            if (current.OrDefault() is TypeNode.Fqn { Args: null, DeclarationAssembly: null } stamp
                && plan.Reference.ReturnType is TypeNode.Fqn { Args: null, Assembly: not null } result
                && stamp.Name == result.Name && !bindingLocalTypes.Contains(stamp.Name)
                && bindingReferences.IsExistentialPhysicalOwner(result))
                return BirGraphValue.CopyType(result);
            return current;
        }
        var declared = ResolvedMethodTypeParameters(plan.Declaration, node.ApplicationTypeArguments.OrEmpty().Length);
        var parameters = declared == null ? default(OptionalField<BirTypeParameter[]>)
            : OptionalField<BirTypeParameter[]>.Of(declared.Select(parameter => ReferenceMetadataReader.GenericParamSourceDeclaration(parameter, bindingReferences)).ToArray());
        switch (node)
        {
            case BirCallStatic call:
                // Linkage takes the MethodDef's physical signature; value
                // conversion still owns the selected Kotlin callable shape.
                MarkFunctionParameters(call, call.Sig.OrDefault());
                call.Sig = signature; call._resolvedMethodTypeParams = parameters;
                call.ArgTypes = default;
                call.Ret = RetainCarrierResultScope(call.Ret);
                StampSourceReferencedDelegateTargets(bindingLocalTypes, bindingReferences, call.Args.OrDefault(), call.TypeArgs.OrEmpty(), plan);
                break;
            case BirCallInstance call:
                MarkFunctionParameters(call, call.Sig.OrDefault());
                call.Sig = signature; call._resolvedMethodTypeParams = parameters;
                call.ArgTypes = default;
                call.Ret = RetainCarrierResultScope(call.Ret);
                StampSourceReferencedDelegateTargets(bindingLocalTypes, bindingReferences, call.Args.OrDefault(), call.TypeArgs.OrEmpty(), plan);
                break;
            case BirConstrainedCall call:
                MarkFunctionParameters(call, call.Sig.OrDefault());
                call.Sig = signature; call._resolvedMethodTypeParams = parameters;
                call.ArgTypes = default;
                if (plan.StampReturn) call.ResolvedMemberReturn = SignatureValueTypes.Of(plan.Reference.ReturnType);
                StampSourceReferencedDelegateTargets(bindingLocalTypes, bindingReferences, call.Args.OrDefault(), call.TypeArgs.OrEmpty(), plan);
                break;
            case BirNewDelegate call:
                call.Sig = signature; call._resolvedMethodTypeParams = parameters;
                break;
            case BirNewBoundDelegate call:
                call.Sig = signature; call._resolvedMethodTypeParams = parameters;
                call.ArgTypes = default;
                break;
        }
    }

    static void StampSourceReferencedDelegateTargets(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, IBirExpression[] arguments, TypeNode[] methodArguments,
        ReferencedCallPlan plan)
        => StampNativeDelegateArgumentTargets(bindingLocalTypes, bindingReferences, arguments, methodArguments,
            plan.Declaration, plan.SourceOwnerArguments ?? (plan.Reference.DeclaringType as TypeNode.Fqn)?.Args ?? Array.Empty<TypeNode>());

}
