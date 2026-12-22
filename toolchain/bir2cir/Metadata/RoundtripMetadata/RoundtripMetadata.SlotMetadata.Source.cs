using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    internal static void BindPublishedClassifiers(BirFileDeclaration file, IReadOnlySet<string> sourceClassifiers,
        IReadOnlySet<string> emittedTypes, IReadOnlySet<string> externalCanonicalTypes,
        IReadOnlyDictionary<string, CompanionTypeMetadata> localCompanions, bool ownsBuiltinVocabulary)
    {
        TypeNode.Fqn Bind(TypeNode.Fqn type)
        {
            if (type.DeclarationAssembly != null) return type;
            // A physical companion in a semantic slot still names the very
            // declaration that allocated this carrier in the current module.
            if (localCompanions.TryGetValue(type.Name, out var companion))
                return type with { Name = companion.Owner + ".<companion:" + companion.Name + ">", ProducerRelative = true };
            if (type.ProducerRelative != null) return type;
            var sourceName = type.Classifier is { } path
                ? string.Join(".", path.OwnerPath.Prepend(path.PackageName).Append(path.Name).Where(segment => segment.Length != 0))
                : type.Name;
            // The canonical stdlib and Kotlin IR already agree on these unscoped
            // vocabulary tokens. They are not module-relative authored names.
            if (ownsBuiltinVocabulary && BirTypeLowering.IsKotlinBuiltinValueVocabulary(sourceName)) return type;
            // BIR's unscoped authored classifier names are local to the producer.
            // A consumer's same-named source type must not claim that occurrence.
            return sourceClassifiers.Contains(sourceName) && !externalCanonicalTypes.Contains(sourceName)
                ? type with { ProducerRelative = true }
                : type;
        }
        TypeNode BindType(TypeNode type) => SourceDeclarationSignature.RewriteType(type, Bind);
        // Projected bounds and synthesized suspend results can name physical types. Every TypeDef an application module emits, a
        // synthesized star-projection carrier as much as a source class, is named relative to the producer there.
        // The stdlib's own TypeDefs are the compiler vocabulary and stay unscoped.
        TypeNode.Fqn BindPhysical(TypeNode.Fqn type)
        {
            var bound = Bind(type);
            return !ownsBuiltinVocabulary && bound is { DeclarationAssembly: null, ProducerRelative: null }
                && emittedTypes.Contains(bound.Name) && !externalCanonicalTypes.Contains(bound.Name)
                    ? bound with { ProducerRelative = true } : bound;
        }
        TypeNode BindPhysicalType(TypeNode type) => SourceDeclarationSignature.RewriteType(type, BindPhysical);
        void Visit(BirGraphValue node)
        {
            if (node is IBirExecutablePayload or IBirExpression or IBirStatement) return;
            if (node is BirPendingSlotMetadata slot)
                slot.RewriteTypeFieldsInPlace(BindType);
            // A companion extension's associated classifier is a published declaration like any slot type.
            if (node is BirPendingCompanionExtension { Receiver.HasValue: true } extension)
                extension.Receiver = BindType(extension.Receiver.Value);
            if (node is BirRoundtripDeclarationIdentity { DeclarationSemanticSignature.HasValue: true } identity)
                identity.DeclarationSemanticSignature = identity.DeclarationSemanticSignature.Value.Rewrite(Bind);
            if (node is IBirTypeDeclaration declaration && declaration.RoundtripTypeFacts is { } facts)
                declaration.RoundtripTypeFacts = facts with {
                    Hierarchy = facts.Hierarchy?.RewriteTypes(BindType),
                    Representation = facts.Representation is { } representation ? BindType(representation) : null,
                };
            if (node is BirFunctionDeclaration method)
            {
                if (method.RoundtripMethodBounds.HasValue)
                    method.RoundtripMethodBounds = method.RoundtripMethodBounds.Value.RewriteTypes(BindType);
                if (method.SuspendResult.HasValue) method.SuspendResult = BindPhysicalType(method.SuspendResult.Value);
                if (method.RoundtripInvocationPlan is { Publish: true, Plan: MemberInvocationPlan.Method plan } placement)
                    method.RoundtripInvocationPlan = placement with { Plan = plan.RewriteBoundTypes(BindPhysicalType) };
            }
            node.VisitChildren(Visit);
        }
        Visit(file);
    }

    static OptionalField<BirPendingSlotMetadata> PrepareSlot(TypeNode physical, OptionalField<TypeNode> exact,
        OptionalField<TypeNode> suspend, OptionalField<TypeNode> erased, OptionalField<int> contextCount = default,
        DeclarationSlotRole role = DeclarationSlotRole.Ordinary, bool bottom = false)
    {
        var receiverFunction = HasReceiverFunction(physical);
        if (!exact.HasValue && !suspend.HasValue && !erased.HasValue && !contextCount.HasValue
            && role == DeclarationSlotRole.Ordinary && !bottom && !receiverFunction) return default;
        return new BirPendingSlotMetadata {
            Exact = exact, SuspendFunction = suspend, Erased = erased, ContextCount = contextCount,
            Role = role == DeclarationSlotRole.Ordinary ? default : OptionalField<int>.Of((int)role),
            Bottom = bottom ? OptionalField<bool>.Of(true) : default,
            ReceiverFunction = receiverFunction ? OptionalField<bool>.Of(true) : default,
        };
    }

    internal static DeclarationSlotRole PendingParameterRole(BirParameter parameter) =>
        (DeclarationSlotRole)(parameter.RoundtripSlot.OrDefault()?.Role.OrDefault() ?? 0);

    // A direct declaration signature also defines the source types of the
    // physical slots. Prove this for the whole declaration before stamping
    // anything; equal arities alone do not establish an occurrence mapping.
    static DeclarationIdentityMetadata UseDirectSignature(BirFunctionDeclaration method, BirTypeParameter[] ownerFrame,
        DeclarationIdentityMetadata identity, bool hasSlotTypes, FirMethodTypes fir = null)
    {
        if (identity?.Signature is not { } signature || method.SuspendResult.HasValue ||
            !CanShareSignature(method, ownerFrame, identity) || method.SlotSourceOrigin.LogicalResultOnly ||
            method.SlotSourceOrigin.Slot != SlotSourceOccurrence.Return ||
            !hasSlotTypes && method.RoundtripReturnSlot.OrDefault()?.Exact.HasValue != true) return identity;
        var parameters = method.Params.OrEmpty();
        for (int i = 0; i < signature.Parameters.Length; i++)
            if (!hasSlotTypes && parameters[i].RoundtripSlot.OrDefault()?.Exact.HasValue != true ||
                parameters[i].SlotSourceOrigin is not { } origin || origin.Slot.ParameterIndex != i ||
                !ReferenceEquals(origin.Declaration, method.SlotSourceOrigin.Declaration)) return identity;
        if (parameters.Skip(signature.Parameters.Length).Any(p => p.SlotSourceOrigin != null)) return identity;
        // A direct slot already contains its original type, even when the
        // physical signature names a moved TypeDef. Compare those facts as-is.
        if (fir?.Signature is { } source && source.Parameters.Length == signature.Parameters.Length &&
            TypeNodeDataEquality.Equal(method.RoundtripReturnSlot.OrDefault()?.Exact.OrDefault() ?? signature.ReturnType, source.ReturnType) &&
            source.Parameters.Select((type, i) => TypeNodeDataEquality.Equal(
                parameters[i].RoundtripSlot.OrDefault()?.Exact.OrDefault() ?? signature.Parameters[i], type)).All(same => same) &&
            method.SlotSourceOrigin.Declaration.Preserves(source, ownerFrame, method.TypeParams.OrEmpty()))
            signature = source;
        return identity with { Signature = signature with { DirectSlots = true } };
    }

    // A linked function supplies the logical types at the same positions
    // unless lowering changed the frame. This does not opt the declaration
    // into overload allocation. A different exact type remains a slot delta.
    static DeclarationIdentityMetadata SlotIdentity(BirFunctionDeclaration method, BirTypeParameter[] ownerFrame,
        DeclarationIdentityMetadata identity, FirLinks links)
    {
        if (identity is not { Signature: null, PhysicalOnly: false } ||
            links?.Types.GetValueOrDefault(identity.Id)?.Signature is not { } source) return identity;
        var candidate = identity with { Signature = source };
        if (((MemberFlags)method.RoundtripMemberFlags.OrDefault() & MemberFlags.Suspend) != 0) return candidate;
        var direct = UseDirectSignature(method, ownerFrame, candidate, true);
        if (!direct.Signature.DirectSlots)
            method.RoundtripMemberFlags = method.RoundtripMemberFlags.OrDefault() | (int)MemberFlags.NonPositionalSlots;
        return direct;
    }

    static bool CanShareSignature(BirFunctionDeclaration method, BirTypeParameter[] ownerFrame, DeclarationIdentityMetadata identity) =>
        method.SlotSourceOrigin is { Declaration: { } proof } &&
        identity?.Signature is { } signature && proof.DeclarationId == identity.Id &&
        proof.Preserves(signature, ownerFrame, method.TypeParams.OrEmpty()) &&
        method.Params.OrEmpty().Length == signature.Parameters.Length + (identity.NullableWitness?.Length ?? 0);
    // The only serialization boundary for a declaration slot. Other
    // producers and local queries operate on the typed pending record.
    static void FinalizeMethodSlotMetadata(BirFunctionDeclaration method, BirTypeParameter[] ownerFrame,
        DeclarationIdentityMetadata identity, FirMethodTypes declaration, bool positional)
    {
        var fir = declaration?.Signature;
        var physical = method.Params.OrEmpty();
        // A private MethodImpl body without a declaration of its own is
        // reached through its slot. Its CLI signature and MethodImpl are the
        // whole contract; Kotlin slots belong to the selected declaration.
        if (identity == null && method.Generated.OrDefault() && method.Vis.OrDefault() == "private" &&
            method.ClrInterfaceImpls.OrEmpty().Length != 0)
        {
            method.RoundtripReturnSlot = default;
            method.SlotSourceOrigin = null;
            foreach (var p in physical)
            {
                p.RoundtripSlot = default;
                p.SlotSourceOrigin = null;
            }
            return;
        }
        var signature = identity?.Signature;
        var proof = method.SlotSourceOrigin?.Declaration;
        // Explicit occurrences survive moves and copies. Only the implicit
        // positional view requires a one-to-one layout.
        var direct = signature?.DirectSlots == true;
        var canShare = proof != null && proof.DeclarationId == identity?.Id && signature != null;
        var methodFrame = method.TypeParams.OrEmpty();
        // The lowered type may be closed while the FIR occurrence still
        // mentions a replaced binder. Prove each reference independently.
        SlotSignatureNode Source(SlotSourceOccurrence slot, TypeNode lowered, TypeNode original)
        {
            if (!proof.Preserves(lowered, ownerFrame, methodFrame)) return null;
            if (original != null && !ReferenceEquals(original, lowered) && !proof.Preserves(original, ownerFrame, methodFrame))
                original = null;
            return new(slot, lowered, original);
        }
        var result = canShare && method.SlotSourceOrigin.Slot == SlotSourceOccurrence.Return
            ? Source(SlotSourceOccurrence.Return, signature.ReturnType, fir?.ReturnType) : null;
        method.RetAttrs = StampSlot(method.RetAttrs, method.RoundtripReturnSlot, method.Ret.OrDefault(), SlotMetadataTarget.Return, result, direct,
            positional ? declaration?.ContextCount(0) ?? 0 : 0);
        method.RoundtripReturnSlot = default;
        method.SlotSourceOrigin = null;
        foreach (var parameter in physical)
        {
            var source = canShare && parameter.SlotSourceOrigin is { Slot.ParameterIndex: int index } origin &&
                ReferenceEquals(origin.Declaration, proof) && (uint)index < (uint)signature.Parameters.Length
                ? Source(origin.Slot, signature.Parameters[index], fir?.Parameters.ElementAtOrDefault(index)) : null;
            var contexts = direct && positional && source?.Occurrence.ParameterIndex is int position
                ? declaration?.ContextCount(position + 1) ?? 0 : 0;
            // Only the explicitly selected add/remove pair has a handler
            // occurrence. It shares the property's owner and has no result.
            if (declaration?.ParameterSlots is [var handler])
                FinalizeParameterSlot(parameter, new(new(0, InFir: true), handler), true, 0);
            else
                FinalizeParameterSlot(parameter, source, direct, contexts);
        }
    }

    static void FinalizeParameterSlot(BirParameter parameter, SlotSignatureNode source, bool direct, int contexts)
    {
        parameter.Attrs = StampSlot(parameter.Attrs, parameter.RoundtripSlot, parameter.Type.OrDefault(), SlotMetadataTarget.Parameter, source, direct, contexts);
        parameter.RoundtripSlot = default;
        parameter.SlotSourceOrigin = null;
    }

    static OptionalField<BirAttribute[]> StampSlot(OptionalField<BirAttribute[]> attrs,
        OptionalField<BirPendingSlotMetadata> pending, TypeNode physical, SlotMetadataTarget target,
        SlotSignatureNode source, bool direct, int contexts)
    {
        var value = SlotFacts(pending, contexts, direct ? source?.Type : null);
        return value == null ? attrs : Add(attrs, PlacementCarrier(
            SlotMetadataCodec.AttributeName, SlotMetadataCodec.Encode(value, target, source, SlotMetadata.CliType(physical))));
    }

    static SlotMetadata SlotFacts(OptionalField<BirPendingSlotMetadata> pending, int firContexts = 0, TypeNode direct = null)
    {
        if (!pending.HasValue) return null;
        var facts = pending.Value;
        var exact = facts.Exact.OrDefault();
        var suspend = facts.SuspendFunction.OrDefault();
        var erased = facts.Erased.OrDefault();
        var selected = exact ?? suspend ?? erased;
        var contextCount = facts.ContextCount.OrDefault();
        var receiver = facts.ReceiverFunction.OrDefault();
        if (UnwrapSlotType(selected) is TypeNode.Fn func)
        {
            if (func.Recv is not null) receiver = false;
            if (func.Ctx is { Length: > 0 } contexts && contextCount != 0)
            {
                if (contexts.Length != contextCount) throw new InvalidOperationException("Conflicting context function counts on a Kotlin slot");
                contextCount = 0;
            }
        }
        if (direct != null && TypeNodeDataEquality.Equal(exact, direct) && erased == null &&
            (suspend == null || TypeNodeDataEquality.Equal(suspend, SlotMetadata.SuspendShape(direct))))
            exact = suspend = null;
        var value = new SlotMetadata(exact, suspend, erased, (DeclarationSlotRole)facts.Role.OrDefault(),
            contextCount == firContexts ? 0 : contextCount, selected is null && facts.Bottom.OrDefault(), receiver);
        return value.IsEmpty ? null : value;
    }

    static TypeNode UnwrapSlotType(TypeNode type)
    {
        while (true)
        {
            switch (type)
            {
                case TypeNode.Nullable nullable: type = nullable.Of; continue;
                case TypeNode.Oblivious oblivious: type = oblivious.Of; continue;
                default: return type;
            }
        }
    }
}
