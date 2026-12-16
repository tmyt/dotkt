using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    internal static void ResolveReferencedStaticCalls(BirGraphValue root, ReferenceMetadataIndex refs,
        IReadOnlySet<string> localTypes,
        IReadOnlySet<string> localDeclarationIds, Func<BirCallStatic, TypeNode[]> readSourceSignature,
        Action<BirGraphValue> releaseSourceSignatures, string file = null)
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
            var input = ReadSourceReferencedCall(node, refs, readSourceSignature);
            if (input != null)
                WriteSourceReferencedCall(localTypes, refs, node, PlanReferencedCall(input, context, refs,
                    localTypes, localDeclarationIds));
        }
        Walk(root, file ?? "<unknown>");
        releaseSourceSignatures(root);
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

    internal static string ReferencedInstanceIdentity(BirCallInstance call, ReferenceMetadataIndex refs)
    {
        if (call.DeclarationId.HasValue) return call.DeclarationId.Value;
        if (call.MemberRef.IsPresent || call.NativeMethodKey.HasValue || !call.Overrides.HasValue
            || call.OwnerType.OrDefault() is not TypeNode.Fqn { KotlinAssembly: not null } owner) return null;
        // The current dispatch view can publish a physical implementation of
        // the already selected override set. Resolve this only after receiver
        // representation is known: it is not a reusable Kotlin declaration ID.
        return refs.PublishedInheritedProjection(owner, RoundtripMetadata.SelectedOverrideIds(call.Overrides.Value));
    }

    static ReferencedCallInput ReadSourceReferencedCall(BirGraphValue node, ReferenceMetadataIndex refs,
        Func<BirCallStatic, TypeNode[]> readSourceSignature) => node switch {
        BirCallStatic call => new(call.Tag, call.Owner.OrDefault() ?? call.CalleeOwner.OrDefault() ?? call.OwnerType.OrDefault(),
            call.Method.OrDefault(), call.Sig.OrDefault(), call.TypeArgs.OrEmpty().Length, call.DeclarationId.OrDefault(),
            call.MemberRef.HasValue && (call.DotktDeclarationIdentityBound.OrDefault()
                || !call.DeclarationId.HasValue && !call.NativeMethodKey.HasValue), readSourceSignature(call),
            call.PropertyName.OrDefault(), call.PropertyAccessor.OrDefault(), call.Prop.OrDefault(), false, call.NativeMethodKey.OrDefault()),
        BirCallInstance call => new(call.Tag, call.OwnerType.OrDefault(), call.Method.OrDefault(), call.Sig.OrDefault(),
            call.TypeArgs.OrEmpty().Length, ReferencedInstanceIdentity(call, refs), call.MemberRef.HasValue && (call.DotktDeclarationIdentityBound.OrDefault()
                || !call.DeclarationId.HasValue && !call.NativeMethodKey.HasValue),
            null, call.PropertyName.OrDefault(), call.PropertyAccessor.OrDefault(), call.Prop.OrDefault(), call.Super.OrDefault(), call.NativeMethodKey.OrDefault()),
        BirConstrainedCall call when call.DeclarationId.HasValue => new(call.Tag, call.Iface.OrDefault(), call.Method.OrDefault(), call.Sig.OrDefault(),
            call.TypeArgs.OrEmpty().Length, call.DeclarationId.Value, call.MemberRef.HasValue && call.DotktDeclarationIdentityBound.OrDefault(),
            null, call.PropertyName.OrDefault(), call.PropertyAccessor.OrDefault(), call.Prop.OrDefault(), call.Super.OrDefault()),
        BirNewDelegate call => new(call.Tag, call.CalleeOwner.OrDefault(), call.Method.OrDefault(), call.Sig.OrDefault(),
            call.TypeArgs.OrEmpty().Length, call.DeclarationId.OrDefault(),
            call.MemberRef.HasValue && (call.DotktDeclarationIdentityBound.OrDefault() || !call.DeclarationId.HasValue),
            null, null, null, null, false),
        BirNewBoundDelegate call => new(call.Tag, call.CalleeOwner.OrDefault() ?? call.OwnerType.OrDefault(), call.Method.OrDefault(), call.Sig.OrDefault(),
            call.TypeArgs.OrEmpty().Length, call.DeclarationId.OrDefault(),
            call.MemberRef.HasValue && (call.DotktDeclarationIdentityBound.OrDefault() || !call.DeclarationId.HasValue),
            null, null, null, null, false),
        _ => null,
    };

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
        if (plan.IdentityBound && node is (BirCallStatic or BirCallInstance or BirConstrainedCall or BirNewDelegate or BirNewBoundDelegate) &&
            node.ApplicationTypeArguments.OrEmpty().Length != 0 && node.DeclarationIdentityFact.OrDefault() is string id)
            node.SelectedGenericCallable = id;
        if (plan.IdentityBound)
            switch (node)
            {
                case BirCallStatic call: call.DeclarationId = default; break;
                case BirCallInstance call: call.DeclarationId = default; break;
                case BirConstrainedCall call: call.DeclarationId = default; break;
                case BirNewDelegate call: call.DeclarationId = default; break;
                case BirNewBoundDelegate call: call.DeclarationId = default; break;
            }
        if (plan.Signature == null) return;
        var signature = plan.Signature.Select(BirGraphValue.CopyType).ToArray();
        var reference = BirMemberReference.FromPhysical(plan.Reference);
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
                call.NativeMethodKey = default;
                call.Sig = signature; call.MemberRef = reference; call._resolvedMethodTypeParams = parameters;
                call.ArgTypes = default;
                call.Ret = RetainCarrierResultScope(call.Ret);
                if (plan.IdentityBound) call.DotktDeclarationIdentityBound = true;
                StampSourceReferencedDelegateTargets(bindingLocalTypes, bindingReferences, call.Args.OrDefault(), call.TypeArgs.OrEmpty(), plan);
                break;
            case BirCallInstance call:
                MarkFunctionParameters(call, call.Sig.OrDefault());
                call.NativeMethodKey = default;
                call.Sig = signature; call.MemberRef = reference; call._resolvedMethodTypeParams = parameters;
                call.ArgTypes = default;
                call.Ret = RetainCarrierResultScope(call.Ret);
                if (plan.IdentityBound) call.DotktDeclarationIdentityBound = true;
                StampSourceReferencedDelegateTargets(bindingLocalTypes, bindingReferences, call.Args.OrDefault(), call.TypeArgs.OrEmpty(), plan);
                break;
            case BirConstrainedCall call:
                MarkFunctionParameters(call, call.Sig.OrDefault());
                call.Sig = signature; call.MemberRef = reference; call._resolvedMethodTypeParams = parameters;
                call.ArgTypes = default;
                if (plan.IdentityBound) call.DotktDeclarationIdentityBound = true;
                if (plan.StampReturn) call.ResolvedMemberReturn = SignatureValueTypes.Of(plan.Reference.ReturnType);
                StampSourceReferencedDelegateTargets(bindingLocalTypes, bindingReferences, call.Args.OrDefault(), call.TypeArgs.OrEmpty(), plan);
                break;
            case BirNewDelegate call:
                call.Sig = signature; call.MemberRef = reference; call._resolvedMethodTypeParams = parameters;
                if (plan.IdentityBound) call.DotktDeclarationIdentityBound = true;
                break;
            case BirNewBoundDelegate call:
                call.Sig = signature; call.MemberRef = reference; call._resolvedMethodTypeParams = parameters;
                call.ArgTypes = default;
                if (plan.IdentityBound) call.DotktDeclarationIdentityBound = true;
                break;
        }
    }

    static void StampSourceReferencedDelegateTargets(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, IBirExpression[] arguments, TypeNode[] methodArguments,
        ReferencedCallPlan plan)
        => StampNativeDelegateArgumentTargets(bindingLocalTypes, bindingReferences, arguments, methodArguments,
            plan.Declaration, plan.DelegateOwnerArguments);

}
