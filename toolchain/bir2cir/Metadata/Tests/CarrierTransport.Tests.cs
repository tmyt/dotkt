using System.Buffers;
using System.IO.Compression;
using DotKt.Bir;
using DotKt.Cir;
using MessagePack;
using A = DotKt.Cir.AttributeArgument;

static class CarrierTransportTests
{
    internal static void Run()
    {
        byte[] Encode(byte[] value) => BirCarrier.EncodeBody(value,
            (ref MessagePackWriter writer, byte[] bytes) => writer.Write(bytes));
        byte[] Decode(byte flag, byte[] bytes) => BirCarrier.DecodeBody(BirCarrier.Unframe(flag, bytes),
            (ref MessagePackReader reader) => reader.ReadBytes()!.Value.ToArray());
        var opaque = new byte[4096];
        for (var i = 0; i < opaque.Length; i++) opaque[i] = (byte)(i % 32);
        var raw = Encode(opaque);
        var debug = IrMessagePack.Frame(raw, false);
        Need(debug.Flag == 0 && ReferenceEquals(debug.Content, raw), "Debug changed its transport");
        var release = IrMessagePack.Frame(raw, true);
        Need(release.Flag == 1 && release.Content.Length < raw.Length / 2,
            "Release did not select beneficial compression");
        Need(Decode(release.Flag, release.Content).SequenceEqual(opaque), "Opaque nested bytes changed");
        var noise = new byte[1024]; new Random(1729).NextBytes(noise);
        foreach (var bytes in new[] { Encode(new byte[20]), Encode(noise) })
            Need(IrMessagePack.Frame(bytes, true).Flag == 0, "Compressed small or incompressible bytes");

        // A raw RFC 1951 stored block, independent of the writer's compression policy.
        var text = BirCarrier.DecodeBody(BirCarrier.Unframe(1, [1, 4, 0, 251, 255, 0xa3, 0x61, 0x62, 0x63]),
            (ref MessagePackReader reader) => reader.ReadString());
        Need(text == "abc", "Raw DEFLATE interoperability failed");
        for (var length = 0; length < release.Content.Length; length++)
            Refuse(() => Decode(release.Flag, release.Content[..length]));
        Refuse(() => Decode(release.Flag, [..release.Content, 0]));
        Refuse(() => Decode(release.Flag, [..release.Content, ..release.Content]));
        Refuse(() => Decode(release.Flag, [7])); // reserved RFC 1951 block type
        // Length 3/distance 3 after only two literal bytes of history. A
        // permissive inflater would manufacture a valid MessagePack bin value.
        Refuse(() => Decode(release.Flag, [0x3b, 0xc2, 0x0c, 0x44, 0]));
        byte[] Wrap(Func<Stream, Stream> wrap, byte[] content)
        {
            using var output = new MemoryStream();
            using (var stream = wrap(output)) stream.Write(content);
            return output.ToArray();
        }
        Refuse(() => Decode(release.Flag, Wrap(stream => new ZLibStream(stream, CompressionLevel.Optimal, true), raw)));
        Refuse(() => Decode(release.Flag, Wrap(stream => new GZipStream(stream, CompressionLevel.Optimal, true), raw)));
        Refuse(() => Decode(release.Flag, Wrap(stream => new DeflateStream(stream, CompressionLevel.Optimal, true), [..raw, 0])));
        // Exercise final-byte and buffer boundaries with different legal block
        // encodings, independently of the selected production encoder quality.
        foreach (var level in new[] { CompressionLevel.NoCompression, CompressionLevel.Fastest,
                     CompressionLevel.Optimal, CompressionLevel.SmallestSize })
        foreach (var length in new[] { 0, 1, 7, 127, 128, 8191, 8192, 8193, 20000 })
        {
            var value = Enumerable.Range(0, length).Select(i => (byte)(i % 31)).ToArray();
            var encoded = Wrap(stream => new DeflateStream(stream, level, true), Encode(value));
            Need(Decode(release.Flag, encoded).SequenceEqual(value), "Rejected a complete raw DEFLATE block encoding");
            Refuse(() => Decode(release.Flag, encoded[..^1]));
            Refuse(() => Decode(release.Flag, [..encoded, 0]));
            Refuse(() => Decode(release.Flag, [..encoded, ..new byte[8192]]));
        }

        // Only explicit compiler carrier declarations receive an emission policy.
        // CIR retains logical bytes until all tokens have been assigned.
        // The synthesized framework attributes bind their constructors in the System.Runtime contract.
        var core = typeof(object).Assembly.Location;
        var refs = ReferenceMetadataIndex.Build([core, Path.Combine(Path.GetDirectoryName(core)!, "System.Runtime.dll")]);
        var common = new[] {
            "DotKtAbi",
            "ClassifierIdentity", "CompanionInstance", "BasicEnum", "BasicEnumOrdinal", "EnumRuntimeApi",
        };
        var ordinary = new[] { "Body" };
        foreach (var mode in Enum.GetValues<BuildStdlibMode>())
        {
            var definitions = RoundtripMetadata.SynthDefsFile(refs, mode).Types;
            var expected = common.Concat(mode switch {
                    BuildStdlibMode.Runtime => ["AliasedCompanionInstance"],
                    BuildStdlibMode.Metadata => [.. ordinary, "StdlibCallable"],
                    _ => ordinary,
                })
                .Select(name => "DotKt.Runtime.CompilerServices.Kotlin" + name + "Attribute").Order(StringComparer.Ordinal);
            Need(definitions.Select(type => type.Name).Order(StringComparer.Ordinal).SequenceEqual(expected),
                $"Wrong synthesized vocabulary in {mode} mode");
            foreach (var definition in definitions)
                CheckDefinition(definition);
        }

        void CheckDefinition(CirTypeDeclaration definition)
        {
            var signature = definition.Ctors.Value.Single().Params.Select(p => p.Type).ToArray();
            var slot = signature switch {
                [TypeNode.Array { Elem: TypeNode.Fqn { Name: "System.Byte" } }] => 0,
                [TypeNode.Fqn { Name: "System.Int32" }, TypeNode.Array { Elem: TypeNode.Fqn { Name: "System.Byte" } }] => 1,
                _ => -1,
            };
            Need(CompilerCarrierCatalog.Find(definition.Name).PayloadSlot == slot, "Wrong transport registration for " + definition.Name);
            if (slot < 0) return;
            var args = new List<A>();
            if (slot == 1) args.Add(new A.Int32Value(3));
            args.Add(new A.BytesValue(raw));
            var attr = new AttributeApplication(new TypeNode.Fqn(definition.Name), [], args.ToArray());
            var selected = RoundtripMetadata.SelectCarrierTransport(attr, release: true);
            Need(selected.Args[slot] is A.BytesValue { FramedDeflate: true } bytes && bytes.Bytes.SequenceEqual(raw),
                "CIR must retain logical bytes and request framing explicitly");
        }
        var user = new AttributeApplication(new TypeNode.Fqn("User.Annotation"), [], [new A.BytesValue(raw)]);
        Need(RoundtripMetadata.SelectCarrierTransport(user, release: true).Args[0] is A.BytesValue { FramedDeflate: null },
            "Inferred a carrier from user arguments");
        var external = new AttributeApplication(new TypeNode.Fqn(TypeMetadataCodec.AttributeName),
            [new TypeNode.Fqn("System.Int32")], [new A.Int32Value(42)], AttrExternal: true, AttrAssembly: "User.Attributes");
        Need(ReferenceEquals(external, RoundtripMetadata.SelectCarrierTransport(external, release: true)),
            "Reinterpreted an external user annotation as compiler-owned metadata");
        Need(!DriverOptions.Parse(["out", "in.bir.json"]).Lowering.Release, "Default target became Release");
        foreach (var configuration in new[] { "Release", "release", "Debug", "Profile" })
            Need(DriverOptions.Parse(["out", "--configuration", configuration, "in.bir.json"]).Lowering.Release
                == configuration.Equals("Release", StringComparison.OrdinalIgnoreCase), "Wrong target configuration");
        Console.WriteLine("[carrier transport] self-test OK (raw DEFLATE, explicit framing, opaque bytes, malformed streams, target policy)");
    }

    static void Need(bool condition, string message) { if (!condition) throw new Exception(message); }
    static void Refuse(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is FormatException or MessagePackSerializationException or EndOfStreamException) { return; }
        throw new Exception("Malformed current compressed carrier was accepted");
    }
}
