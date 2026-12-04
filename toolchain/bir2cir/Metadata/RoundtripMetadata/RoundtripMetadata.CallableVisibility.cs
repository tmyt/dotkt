using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    // Compare after all physical moves and visibility widening. CLR family-or-
    // assembly members are projected as protected on the Kotlin surface.
    static string MemberVisibility(OptionalField<string> source, OptionalField<string> physical)
    {
        var projected = physical.OrDefault() switch {
            "private" => "private",
            "internal" => "internal",
            "protected" or "protectedInternal" => "protected",
            _ => "public",
        };
        return source.OrDefault() is { } visibility && visibility != projected ? visibility : null;
    }

    static BirAttribute MemberAttribute(MemberMetadataTarget target, MemberMetadata value, int sourceArity = 0,
        MemberPhysicalFrame? physicalFrame = null) => value.IsEmpty ? null :
        PlacementCarrier(MemberMetadataCodec.AttributeName, MemberMetadataCodec.Encode(value, target, sourceArity, physicalFrame));

    static void FinalizeMethodMetadata(BirFunctionDeclaration method, BirTypeParameter[] ownerFrame, int physicalOwnerArity,
        DeclarationIdentityMetadata identity, bool runtimeMode, MemberPropertyAccessor accessor)
    {
        if (!runtimeMode)
        {
            MemberOrigin origin = null;
            if (method.RoundtripMemberOrigin.OrDefault() is { } captured)
            {
                var name = captured.Name.OrDefault();
                var nativeName = name is null || name == method.Name.OrDefault();
                var useOwnName = !nativeName && name == identity?.DistinctName;
                origin = new MemberOrigin(captured.SourceDeclaration.OrDefault(), nativeName || useOwnName ? null : name, useOwnName);
            }

            MemberSuspendResult suspend = null;
            if (method.SuspendResult.HasValue)
            {
                var result = method.SuspendResult.Value;
                var proof = method.SlotSourceOrigin;
                suspend = !method.Generated.OrDefault() &&
                    proof is { Slot: { ParameterIndex: null }, Declaration: { } occurrence } &&
                    identity?.Signature is { } signature && occurrence.DeclarationId == identity.Id &&
                    occurrence.HasUnchangedSourceFrame(ownerFrame, method.TypeParams.OrEmpty()) &&
                    TypeNodeDataEquality.Equal(result, signature.ReturnType)
                    ? new MemberSuspendResult.SourceReturn()
                    : new MemberSuspendResult.Literal(result);
            }

            var bounds = method.RoundtripMethodBounds.OrDefault()?.Bounds;
            var arity = identity?.NullableFrame?.SourceArity ?? method.TypeParams.OrEmpty().Length;
            var placement = method.RoundtripPropertyPlacement.OrDefault();
            var facts = new MemberMetadata((MemberFlags)method.RoundtripMemberFlags.OrDefault(),
                MemberVisibility(method.RoundtripCallableVisibility, method.Vis), origin,
                bounds is { Count: > 0 } ? bounds : null, suspend, Accessor: accessor,
                Storage: placement?.StorageOwner.HasValue == true ? new(placement.StorageOwner.Value, placement.StorageField.Value) : null,
                LateinitState: placement?.StateOwner.HasValue == true
                    ? new(placement.StateOwner.Value, placement.StateMethod.Value, placement.StateStatic.Value) : null,
                CompanionExtension: MemberExtension(method.RoundtripCompanionExtension),
                ExtensionCore: placement?.ExtensionCore.OrDefault(),
                InnerFactory: method.ExistentialInnerConstructorFactory.OrDefault() is { } link
                    ? new(link.Inner.Value, link.Declaration.Value, link.TypeArgs.Value) : null,
                InvocationPlan: method.RoundtripInvocationPlan is { Publish: true } invocation ? invocation.Plan : null);
            if (facts.InvocationPlan is MemberInvocationPlan.Method { Addresses.Length: > 0 } plan)
                MemberInvocationCodec.ValidateAddressOperands(plan, method.Params.OrEmpty().Select(p => p.Type.Value).ToArray());
            method.Attrs = Add(method.Attrs, MemberAttribute(MemberMetadataTarget.Method, facts, arity,
                new(method.TypeParams.OrEmpty().Length, method.Params.OrEmpty().Length, physicalOwnerArity, method.Static.OrDefault())));
        }
        method.RoundtripCallableVisibility = default;
        method.RoundtripMemberFlags = default;
        method.RoundtripMemberOrigin = default;
        method.RoundtripMethodBounds = default;
        method.RoundtripPropertyPlacement = default;
        method.RoundtripCompanionExtension = default;
        method.KotlinPropertyAccessorCarrier = default;
        method.SuspendResult = default;
        method.ExistentialInnerConstructorFactory = default;
        method.RoundtripInvocationPlan = null;
    }
}
