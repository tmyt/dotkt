using DotKt.Cir;

static class BirBufferTests
{
    internal static void Run(string directory, string references)
    {
        byte[] Read(string name) => File.ReadAllBytes(Path.Combine(directory, "mixed", name));
        BirBuffer[] inputs = [
            new("LocalFaces", Read("LocalFaces.bir.msgpack"), BirFormat.MessagePack),
            new("PrimitiveNames", Read("PrimitiveNames.bir.json.deflate"), BirFormat.JsonDeflate),
            new("TargetUniverseProbe", Read("TargetUniverseProbe.bir.msgpack"), BirFormat.MessagePackDeflate),
        ];
        var refs = references.Split(';');
        // Even a valid file frame cannot override the requested host format.
        try
        {
            Bir2Cir.Lower([inputs[2] with { Format = BirFormat.MessagePack }], refs);
            throw new Exception("The host ignored the requested MessagePack format");
        }
        catch (FormatException) { }

        var result = Bir2Cir.Lower(inputs, refs, release: true).ToDictionary(file => file.OutputName);
        var expected = Directory.GetFiles(Path.Combine(directory, "json-cir"), "*.cir.json");
        if (result.Count != expected.Length || !result.ContainsKey("000-dotkt-roundtrip-attrs.cir.json"))
            throw new Exception("Hosted BIR changed the output set");
        foreach (var path in expected)
            if (DeclarationJson.Write(result[Path.GetFileName(path)].Model) != File.ReadAllText(path))
                throw new Exception($"Hosted BIR changed {path}");
        Console.WriteLine($"Mixed BIR host and CLI: identical {result.Count} CIR files including synthetic outputs");
    }
}
