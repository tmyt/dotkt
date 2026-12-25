using DotKt.Cir;

namespace DotKt.Bir.Lowering;

// Source selections have a discriminator and are validated at the transport
// boundary. A lowered call instead carries the selected CLR link on the
// operand. Its owner may still need substitution; it is not a wire target.
internal sealed partial record BirInstanceTarget
{
    // Compiler-only operation selected before the source key is consumed.
    internal string TextSlot { get; init; }
    internal System.Reflection.MethodInfo SelectedBaseMethod { get; init; }

    internal static BirInstanceTarget Lowered(OptionalField<TypeNode> owner = default) => new() { OwnerType = owner };

    internal static BirInstanceTarget Kotlin(OptionalField<TypeNode> owner, OptionalField<string> id,
        OptionalField<string> nativeMethodKey = default, OptionalField<BirOverride[]> overrides = default,
        OptionalField<bool> anySlot = default) => new() {
            Kind = "kotlin", OwnerType = owner, DeclarationId = id, NativeMethodKey = nativeMethodKey,
            Overrides = overrides, AnySlot = anySlot,
        };

    internal static BirInstanceTarget Native(OptionalField<TypeNode> owner, OptionalField<string> key,
        OptionalField<BirExternalMemberBinding> binding = default, OptionalField<BirOverride[]> overrides = default) => new() {
            Kind = "native", OwnerType = owner, NativeMethodKey = key, ExternalMember = binding, Overrides = overrides,
        };

    internal static BirInstanceTarget Inherited(OptionalField<TypeNode> owner, OptionalField<BirOverride[]> edges) =>
        new() { Kind = "inherited", OwnerType = owner, Overrides = edges };

    internal static BirInstanceTarget ObjectSlot(OptionalField<TypeNode> owner) =>
        new() { Kind = "objectSlot", OwnerType = owner, AnySlot = true };

    internal static BirInstanceTarget Await(OptionalField<TypeNode> owner, OptionalField<string> protocol,
        OptionalField<TypeNode> result) => new() {
            Kind = "await", OwnerType = owner, AwaitProtocol = protocol, AwaitResult = result,
        };

    internal static BirInstanceTarget FromConstrained(TypeNode owner, BirConstrainedCall call) =>
        call.Target.Kind.OrDefault() switch {
            "kotlin" => Kotlin(owner, call.DeclarationId, call.NativeMethodKey),
            "native" => Native(owner, call.NativeMethodKey),
            _ => Lowered(owner),
        };

    internal BirInstanceTarget WithDeclarationId(OptionalField<string> id) =>
        this with { Kind = "kotlin", DeclarationId = id };

    internal BirInstanceTarget WithNativeMethodKey(OptionalField<string> key) =>
        this with { Kind = DeclarationId.HasValue ? "kotlin" : "native", NativeMethodKey = key };

    internal BirInstanceTarget ConsumeObjectSlot() =>
        this with { Kind = Kind.OrDefault() == "objectSlot" ? default(OptionalField<string>) : Kind, AnySlot = default };

    internal BirInstanceTarget ConsumeDeclaration() =>
        this with { Kind = default, DeclarationId = default };

    internal BirInstanceTarget ConsumeNativeKey() =>
        this with { Kind = DeclarationId.HasValue ? Kind : default, NativeMethodKey = default };

    internal BirInstanceTarget Checked()
    {
        var iterator = ExternalMember.OrDefault()?.IteratorProtocol.OrDefault();
        if (!ValidShape || ExternalMember.OrDefault() is { } binding && (!binding.Owner.HasValue || !binding.Member.HasValue)
            || DeclarationId.OrDefault() == "" || NativeMethodKey.OrDefault() == ""
            || AwaitProtocol.OrDefault() == "" || AnySlot.HasValue && !AnySlot.Value
            || (Kind.Value == "iterator" ? string.IsNullOrEmpty(iterator) : iterator != null)
            || Kind.Value == "inherited" && !Overrides.OrEmpty().Any(edge =>
                edge.DeclarationId.HasValue || edge.NativeMethodKey.HasValue ||
                edge.InheritedTargets.OrEmpty().Any(t => t.DeclarationId.HasValue || t.NativeMethodKey.HasValue)))
            throw new FormatException("Invalid instance selection");
        return this;
    }
}
