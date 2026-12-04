#nullable enable
using System.Reflection.Metadata;
using DotKt.Bir;

internal static class NullableFrameMetadata
{
    public static NullableRepresentationFrame? TypeFrame(MetadataAttributes attributes, TypeDefinitionHandle handle) =>
        attributes.TypeFacts(handle)?.Hierarchy?.NullableFrame;

    public static NullableRepresentationFrame? MethodFrame(MetadataAttributes attributes,
        MethodDefinitionHandle handle)
    {
        return attributes.DeclarationIdentity(handle)?.NullableFrame;
    }

}
