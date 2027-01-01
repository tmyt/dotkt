using System.Reflection.Metadata;

internal static class SignatureAssertions
{
    // Inspect the transported value, not the declaration discriminator.
    // Do not ignore required modifiers, foreign types or unresolved handles.
    internal static SignatureTypeCode ReadValueCode(this ref BlobReader signature, MetadataReader metadata)
    {
        var code = signature.ReadSignatureTypeCode();
        while (code == SignatureTypeCode.OptionalModifier)
        {
            var type = metadata.GetTypeDefinition((TypeDefinitionHandle)signature.ReadTypeHandle());
            if (!metadata.StringComparer.Equals(type.Namespace, "DotKt.Runtime.CompilerServices")
                || !metadata.GetString(type.Name).StartsWith("$Signature$", StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected signature modifier");
            code = signature.ReadSignatureTypeCode();
        }
        return code;
    }
}
