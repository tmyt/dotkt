static class MapLookupMetadata
{
    public static void Check()
    {
        // Lookup metadata is selected before enumeration. Empty independent maps
        // exercise that requirement without depending on entry-Current metadata.
        if (!EqualityKt.opaqueEquals(new Dictionary<int, int>(), new Dictionary<int, int>())
            || !EqualityKt.opaqueEquals(new Dictionary<string, string?>(), new Dictionary<string, string?>()))
            throw new Exception("Selected map lookup metadata");
        Console.WriteLine("Selected map lookup metadata passed");
    }
}
