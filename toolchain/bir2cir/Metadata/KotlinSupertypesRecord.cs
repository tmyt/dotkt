using System.Text.Json.Nodes;
using DotKt.Bir;

static class KotlinSupertypesRecord
{
    internal const string PreKey = "kotlinSupertypesPre";

    internal static NullableRepresentationFrame ReadNullableFrame(JsonObject declaration) =>
        declaration[PreKey] is JsonValue value && value.TryGetValue<string>(out var encoded)
            ? SourceTypeFacts.ReadFrozenText(encoded).NullableFrame : null;
}
