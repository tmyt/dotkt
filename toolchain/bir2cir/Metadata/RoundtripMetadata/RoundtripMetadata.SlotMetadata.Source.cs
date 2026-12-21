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

    // The only serialization boundary for a declaration slot. Other
    // producers and local queries operate on the typed pending record.
    static void FinalizeMethodSlotMetadata(BirFunctionDeclaration method, BirTypeParameter[] ownerFrame,
        DeclarationIdentityMetadata identity)
    {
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
        var proof = method.SlotSourceOrigin is { LogicalResultOnly: false } occurrence ? occurrence.Declaration : null;
        var canShare = proof is not null && signature is not null && proof.DeclarationId == identity.Id
            && !method.Generated.OrDefault()
            && !method.Attrs.OrEmpty().Any(attribute => attribute.Attr.OrDefault() is
                TypeNode.Fqn { Name: "System.Runtime.CompilerServices.CompilerGeneratedAttribute" })
            && proof.HasUnchangedSourceFrame(ownerFrame, method.TypeParams.OrEmpty())
            && physical.Length == signature.Parameters.Length + (identity.NullableWitness?.Length ?? 0);
        var semanticCount = canShare ? signature.Parameters.Length : 0;
        HashSet<int> seen = null, duplicates = null;
        for (var i = 0; canShare && i < physical.Length; i++)
        {
            if (ParameterSourceIndex(physical[i]) is not int index) continue;
            if (i >= semanticCount || !(seen ??= new()).Add(index)) (duplicates ??= new()).Add(index);
        }
        var result = canShare && method.SlotSourceOrigin.Slot == SlotSourceOccurrence.Return
            ? new SlotSignatureNode(SlotSourceOccurrence.Return, signature.ReturnType) : null;
        method.RetAttrs = StampSlot(method.RetAttrs, method.RoundtripReturnSlot, SlotMetadataTarget.Return, result);
        method.RoundtripReturnSlot = default;
        method.SlotSourceOrigin = null;
        for (var i = 0; i < physical.Length; i++)
        {
            var parameter = physical[i];
            var source = i < semanticCount && ParameterSourceIndex(parameter) is int index && duplicates?.Contains(index) != true
                ? new SlotSignatureNode(new(index), signature.Parameters[index]) : null;
            FinalizeParameterSlot(parameter, source);
        }

        int? ParameterSourceIndex(BirParameter parameter) =>
            parameter.SlotSourceOrigin is { Slot.ParameterIndex: int index } origin
            && ReferenceEquals(origin.Declaration, proof) && (uint)index < (uint)semanticCount ? index : null;
    }

    static void FinalizeNonMethodSlotMetadata(BirFileDeclaration file)
    {
        foreach (var type in file.Types.OrEmpty())
            foreach (var constructor in type.Ctors.OrEmpty())
                foreach (var parameter in constructor.Params.OrEmpty()) FinalizeParameterSlot(parameter, null);
    }

    static void FinalizeParameterSlot(BirParameter parameter, SlotSignatureNode source)
    {
        parameter.Attrs = StampSlot(parameter.Attrs, parameter.RoundtripSlot, SlotMetadataTarget.Parameter, source);
        parameter.RoundtripSlot = default;
        parameter.SlotSourceOrigin = null;
    }

    static OptionalField<BirAttribute[]> StampSlot(OptionalField<BirAttribute[]> attrs,
        OptionalField<BirPendingSlotMetadata> pending, SlotMetadataTarget target, SlotSignatureNode source = null)
    {
        var value = SlotFacts(pending);
        return value == null ? attrs : Add(attrs, PlacementCarrier(
            SlotMetadataCodec.AttributeName, SlotMetadataCodec.Encode(value, target, source)));
    }

    static SlotMetadata SlotFacts(OptionalField<BirPendingSlotMetadata> pending)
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
        var value = new SlotMetadata(exact, suspend, erased, (DeclarationSlotRole)facts.Role.OrDefault(),
            contextCount, selected is null && facts.Bottom.OrDefault(), receiver);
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
