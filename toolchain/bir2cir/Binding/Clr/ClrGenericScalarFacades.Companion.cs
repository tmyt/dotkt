using DotKt.Bir.Lowering;

sealed partial class ClrGenericScalarFacades
{
    IReadOnlyDictionary<string, SelectedMethod> CompanionSignatures(IReadOnlyList<SelectedMethod> methods,
        IReadOnlyList<CompanionExtensionBinding.StaticMethodPair> staticExtensions)
    {
        var pairs = staticExtensions.Where(pair => sources.ContainsKey(pair.ImplementationId)).ToArray();
        var definitions = pairs.Select(pair => pair.Signature).ToHashSet();
        var signatures = methods.Where(row => row.Method.LocalMethodDefinition is { } identity && definitions.Contains(identity))
            .ToDictionary(row => row.Method.LocalMethodDefinition);
        return pairs.ToDictionary(pair => pair.ImplementationId, pair => signatures[pair.Signature], StringComparer.Ordinal);
    }

    static void ApplyCompanionSignature(BirFunctionDeclaration signature, BirFunctionDeclaration facade)
    {
        // Keep the actual marker declaration and its group, marker attribute,
        // signature-only body, allocation identity, and selected MethodDef.
        // Roslyn pairs it with the planned executable CLR entry, not the Kotlin entry.
        var fresh = ExecutableLocalBindings.Instantiate(facade);
        signature.Params = fresh.Params;
        signature.Ret = fresh.Ret;
        signature.RetNullableFlags = fresh.RetNullableFlags;
        signature.TypeParams = fresh.TypeParams;
    }
}
