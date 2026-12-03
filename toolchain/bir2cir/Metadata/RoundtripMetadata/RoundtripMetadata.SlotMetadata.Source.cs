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
        Members(file.Methods.OrEmpty(), file.Fields.OrEmpty(), file.Properties.OrEmpty());
        foreach (var type in file.Types.OrEmpty())
        {
            Members(type.Methods.OrEmpty(), type.Fields.OrEmpty(), type.Properties.OrEmpty());
            foreach (var constructor in type.Ctors.OrEmpty()) Parameters(constructor.Params.OrEmpty());
        }

        static void Members(BirFunctionDeclaration[] methods, BirFieldDeclaration[] fields, BirPropertyDeclaration[] properties)
        {
            foreach (var method in methods)
            {
                method.RetAttrs = Stamp(method.RetAttrs, method.RoundtripReturnSlot, SlotMetadataTarget.Return);
                method.RoundtripReturnSlot = default;
                Parameters(method.Params.OrEmpty());
            }
            foreach (var field in fields)
            {
                field.Attrs = Stamp(field.Attrs, field.RoundtripSlot, SlotMetadataTarget.Field);
                field.RoundtripSlot = default;
            }
            foreach (var property in properties)
            {
                property.Attrs = Stamp(property.Attrs, property.RoundtripSlot, SlotMetadataTarget.Property);
                property.RoundtripSlot = default;
            }
        }

        static void Parameters(BirParameter[] parameters)
        {
            foreach (var parameter in parameters)
            {
                parameter.Attrs = Stamp(parameter.Attrs, parameter.RoundtripSlot, SlotMetadataTarget.Parameter);
                parameter.RoundtripSlot = default;
            }
        }

        static OptionalField<BirAttribute[]> Stamp(OptionalField<BirAttribute[]> attrs,
            OptionalField<BirPendingSlotMetadata> pending, SlotMetadataTarget target)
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
                SlotMetadataCodec.AttributeName, SlotMetadataCodec.Encode(value, target)));
        }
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
