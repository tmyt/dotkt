using DotKt.Cir;

namespace DotKt.Bir.Lowering;

internal sealed partial record BirStaticTarget
{
    // Source files select declarations. An embedded body may instead publish
    // the exact external reference of an operation created during lowering.
    internal static BirStaticTarget Lowered(OptionalField<TypeNode> owner = default,
        OptionalField<TypeNode> ownerType = default, OptionalField<TypeNode> calleeOwner = default) =>
        new() { Owner = owner, OwnerType = ownerType, CalleeOwner = calleeOwner };

    internal static BirStaticTarget Kotlin(OptionalField<string> id, OptionalField<TypeNode> owner = default,
        OptionalField<TypeNode> ownerType = default, OptionalField<TypeNode> calleeOwner = default,
        OptionalField<string> nativeMethodKey = default, OptionalField<BirExternalMemberBinding> externalMember = default,
        OptionalField<bool> anySlot = default) =>
        new() { Kind = "kotlin", DeclarationId = id, Owner = owner, OwnerType = ownerType, CalleeOwner = calleeOwner,
            NativeMethodKey = nativeMethodKey, ExternalMember = externalMember, AnySlot = anySlot };

    internal static BirStaticTarget Native(OptionalField<string> key, OptionalField<TypeNode> owner = default,
        OptionalField<TypeNode> ownerType = default, OptionalField<TypeNode> calleeOwner = default,
        OptionalField<BirExternalMemberBinding> externalMember = default, OptionalField<bool> anySlot = default) =>
        new() { Kind = "native", NativeMethodKey = key, Owner = owner, OwnerType = ownerType, CalleeOwner = calleeOwner,
            ExternalMember = externalMember, AnySlot = anySlot };

    internal BirStaticTarget WithDeclarationId(OptionalField<string> id) =>
        this with { Kind = "kotlin", DeclarationId = id };

    internal BirStaticTarget WithNativeKey(string key) =>
        this with { Kind = DeclarationId.HasValue ? Kind : "native", NativeMethodKey = key };

    internal BirStaticTarget ConsumeDeclaration() =>
        this with { Kind = NativeMethodKey.HasValue ? "native" : default(OptionalField<string>), DeclarationId = default };

    internal BirStaticTarget ConsumeNativeKey() =>
        this with { Kind = DeclarationId.HasValue ? Kind : default, NativeMethodKey = default };

    internal BirStaticTarget ConsumeObjectSlot() => this with { AnySlot = default };

    internal BirStaticTarget Placed(TypeNode owner) =>
        this with { Owner = owner, OwnerType = default };

    internal BirStaticTarget Relocated(TypeNode destination) =>
        Owner.HasValue ? WithOwner(destination) : OwnerType.HasValue ? WithOwnerType(destination) : WithCalleeOwner(destination);

    internal BirStaticTarget Bound(BirMemberReference reference) =>
        new() { Kind = "bound", Owner = Owner, OwnerType = OwnerType, CalleeOwner = CalleeOwner, MemberRef = reference };

    internal BirStaticTarget Checked()
    {
        bool valid = Kind.OrDefault() == "bound"
            ? MemberRef.HasValue && !DeclarationId.IsPresent && !NativeMethodKey.IsPresent && !ExternalMember.IsPresent
                && !AwaitResult.IsPresent && !AwaitProtocol.IsPresent && !AnySlot.IsPresent
            : ValidShape && !MemberRef.IsPresent;
        if (!valid || Owner.IsPresent == OwnerType.HasValue || CalleeOwner.HasValue && !Owner.IsNull
            || ExternalMember.OrDefault() is { } binding && (!binding.Owner.HasValue || !binding.Member.HasValue
                || binding.IteratorProtocol.IsPresent)
            || DeclarationId.OrDefault() == "" || NativeMethodKey.OrDefault() == ""
            || AwaitProtocol.OrDefault() == "" || AnySlot.HasValue && !AnySlot.Value)
            throw new FormatException("Invalid static selection");
        if (MemberRef.HasValue && TypedCirProjection.ProjectMemberReference(MemberRef.Value).CallingConvention
                is not (MemberRefNode.Static or MemberRefNode.VarargStatic))
            throw new FormatException("A bound static target requires a static method reference");
        return this;
    }
}
