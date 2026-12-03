using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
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
    internal static void FinalizeSlotMetadata(BirFileDeclaration file)
    {
        foreach (var method in file.Methods.OrEmpty()) FinalizeMethodSlotMetadata(method, [], null);
        foreach (var type in file.Types.OrEmpty())
            foreach (var method in type.Methods.OrEmpty()) FinalizeMethodSlotMetadata(method, type.TypeParams.OrEmpty(), null);
        FinalizeNonMethodSlotMetadata(file);
    }

    static void FinalizeMethodSlotMetadata(BirFunctionDeclaration method, BirTypeParameter[] ownerFrame,
        DeclarationIdentityMetadata identity)
    {
        var physical = method.Params.OrEmpty();
        var signature = identity?.Signature;
        var proof = method.SlotSourceOrigin?.Declaration;
        var canShare = proof is not null && signature is not null && proof.DeclarationId == identity.Id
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
        Storage(file.Fields.OrEmpty(), file.Properties.OrEmpty());
        foreach (var type in file.Types.OrEmpty())
        {
            Storage(type.Fields.OrEmpty(), type.Properties.OrEmpty());
            foreach (var constructor in type.Ctors.OrEmpty())
                foreach (var parameter in constructor.Params.OrEmpty()) FinalizeParameterSlot(parameter, null);
        }

        static void Storage(BirFieldDeclaration[] fields, BirPropertyDeclaration[] properties)
        {
            foreach (var field in fields)
            {
                field.Attrs = StampSlot(field.Attrs, field.RoundtripSlot, SlotMetadataTarget.Field);
                field.RoundtripSlot = default;
            }
            foreach (var property in properties)
            {
                property.Attrs = StampSlot(property.Attrs, property.RoundtripSlot, SlotMetadataTarget.Property);
                property.RoundtripSlot = default;
            }
        }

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
        if (!pending.HasValue) return attrs;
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
        return value.IsEmpty ? attrs : Add(attrs, PlacementCarrier(
            SlotMetadataCodec.AttributeName, SlotMetadataCodec.Encode(value, target, source)));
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
