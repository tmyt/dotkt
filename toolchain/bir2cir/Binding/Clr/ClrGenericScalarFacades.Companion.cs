using DotKt.Bir.Lowering;

sealed partial class ClrGenericScalarFacades
{
    static IReadOnlyDictionary<string, SelectedMethod> CompanionSignatures(IReadOnlyList<SelectedMethod> methods,
        IReadOnlyList<CompanionExtensionBinding.StaticMethodPair> staticExtensions)
    {
        var definitions = staticExtensions.Select(pair => pair.Signature).ToHashSet();
        var signatures = methods.Where(row => row.Method.LocalMethodDefinition is { } identity && definitions.Contains(identity))
            .ToDictionary(row => row.Method.LocalMethodDefinition);
        return staticExtensions.ToDictionary(pair => pair.ImplementationId, pair => signatures[pair.Signature], StringComparer.Ordinal);
    }

    static void ApplyCompanionSignature(BirFunctionDeclaration signature, BirFunctionDeclaration implementation)
    {
        // Keep the actual marker declaration and its group, marker attribute,
        // signature-only body, allocation identity, and selected MethodDef.
        var fresh = ExecutableLocalBindings.Instantiate(new BirFunctionDeclaration {
            Params = implementation.Params, Ret = implementation.Ret,
            RetNullableFlags = implementation.RetNullableFlags, TypeParams = implementation.TypeParams,
        });
        signature.Params = fresh.Params;
        signature.Ret = fresh.Ret;
        signature.RetNullableFlags = fresh.RetNullableFlags;
        signature.TypeParams = fresh.TypeParams;
    }
}
