
// Shared heap cells and the CharSequence representation interface are authored
// below Kotlin source projection, from explicit registry/use facts. The owning
// typed entry runs after closure synthesis and appends only new declarations.
static partial class SharedSyntheticSynthesis
{
    public const string CharSeq = "dotkt$CharSequence";

    // Scalar handoff to later physical storage/erasure owners.
    internal readonly record struct CellStorage(string Owner, string Field, int ConstructorParameter);
}
