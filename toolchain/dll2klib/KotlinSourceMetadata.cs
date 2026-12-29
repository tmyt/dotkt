// Source declaration facts, not CLR signature decoding or executable generic frames.
internal static class KotlinSourceMetadata
{
    internal static int Visibility(string visibility) => visibility switch {
        "internal" => 0, "private" => 2, "protected" => 4, "public" => 6, "private_to_this" => 8, "local" => 10,
        _ => throw new InvalidDataException($"invalid Kotlin source visibility '{visibility}'"),
    };
}
