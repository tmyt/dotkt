using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinOverrideSlotBridge
{
    internal static BirFunctionDeclaration BuildSignatureBridgeSource(IBirTypeDeclaration owner,
        BirFunctionDeclaration implementation, TypeNode[] signature, TypeNode result, string name,
        ValueTypeOracle isValue, ReferenceMetadataIndex refs)
    {
        // Only the value view of the header changes. The source body and every
        // registered descendant stay owned by the original declaration.
        var header = SelectedMethodHeader.FromSource(implementation);
        // Signature allocation runs after suspend lowering. This forwards
        // directly to the selected Task or continuation entry; it is not a
        // new Kotlin suspension point. Keep the source declaration intact.
        header.Mods = default;
        var declarationSignature = implementation.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray();
        header.Params = header.Params.Value.Select(parameter => {
            var value = parameter.Copy();
            value.Type = SignatureValueTypes.Of(parameter.Type.OrDefault());
            return value;
        }).ToArray();
        // This is an already lowered result: ordinary Kotlin Unit is void,
        // whereas a surviving Unit token is a value to return.
        var valueResult = SignatureValueTypes.Of(result);
        var bridge = BuildBridgeSource(owner, header, OwnTarget(owner, implementation), signature.Select(SignatureValueTypes.Of).ToArray(),
            valueResult, name, isValue, refs, unitValueReturn: IsUnitValueSlot(valueResult), declarationSignature: declarationSignature);
        bridge.Ret = BirGraphValue.CopyType(result);
        bridge.DotktValueReturn = default;
        for (var index = 0; index < signature.Length; index++) bridge.Params.Value[index].Type = BirGraphValue.CopyType(signature[index]);
        return bridge;
    }
}
