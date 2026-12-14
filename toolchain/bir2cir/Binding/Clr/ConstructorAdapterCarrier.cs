using DotKt.Bir;
using DotKt.Bir.Lowering;
using MessagePack;

// Constructor adapters use the same declared codec dispatch and owning phase
// model as file and inline/default executable carriers. Bytes stay opaque to
// ordinary lowering; no body text or legacy carrier probing is involved.
static class ConstructorAdapterCarrier
{
    internal const string AttributeName = CompilerCarrierCatalog.ConstructorAdapter;
    internal const string Codec = BirCarrier.MessagePackV1;

    internal static byte[] Encode(string codec, BirConstructorAdapterPayload payload) => BirCarrier.EncodeBody(codec, payload,
        (writer, value) => value.WriteJson(writer),
        (ref MessagePackWriter writer, BirConstructorAdapterPayload value) =>
            EmbeddedBirMessagePack.WriteBirConstructorAdapterPayload(ref writer, value, 0));

    internal static BirConstructorAdapterPayload Decode(string codec, byte[] content)
    {
        var payload = BirCarrier.DecodeBody(codec, content, BirGraphJson.ReadBirConstructorAdapterPayload,
            EmbeddedBirMessagePack.ReadBirConstructorAdapterPayload);
        if (payload.Parameters.Value.Length != payload.Signature.Value.Length
            || payload.Arguments.Value.Length != payload.TerminalSignature.Value.Length)
            throw new FormatException("Constructor-adapter signature and argument arities differ");
        _ = payload.Statements.Value;
        return payload;
    }

    internal static BirConstructorAdapterPayload Import(string codec, byte[] content, string producerAssembly, string path) =>
        MaterializedBirPayload.AdmitImported(Decode(codec, content), producerAssembly, path);

    static byte[] Publish(string codec, BirConstructorAdapterPayload payload)
    {
        DeclarationSelectionCustody.Publish(payload, "constructor adapter payload");
        return Encode(codec, payload);
    }

    internal static bool Same(BirConstructorAdapterPayload left, BirConstructorAdapterPayload right) => ReferenceEquals(left, right)
        || Encode(Codec, left).AsSpan().SequenceEqual(Encode(Codec, right));

    internal static void Rewrite(BirAttribute attribute, Action<BirConstructorAdapterPayload> rewrite)
    {
        var arguments = attribute.Args.Value;
        var codec = ((BirLiteral.TextLiteral)((BirAttributeLiteral)arguments[0]).Value.Value).Value;
        var bytes = (BirOpaqueBytes)arguments[1];
        var payload = Decode(codec, bytes.Bytes.Value);
        rewrite(payload);
        bytes.Bytes = Publish(codec, payload);
    }

    internal static BirAttribute Create(BirConstructorAdapterPayload source)
    {
        var outgoing = (BirConstructorAdapterPayload)source.DeepClone();
        MaterializedBirPayload.HideSourceSpans(outgoing);
        return new BirAttribute {
            Attr = new TypeNode.Fqn(AttributeName),
            LocalCtorIndex = RoundtripMetadata.CompilerCarrierConstructorIndex,
            ArgTypes = new TypeNode[] { new TypeNode.Fqn("System.String"), new TypeNode.Array(new TypeNode.Fqn("System.Byte")) },
            Args = new IBirAttributeValue[] {
                new BirAttributeLiteral { Type = new TypeNode.Fqn("System.String"), Value = new BirLiteral.TextLiteral(Codec) },
                new BirOpaqueBytes { Bytes = Publish(Codec, outgoing) },
            },
        };
    }

}
