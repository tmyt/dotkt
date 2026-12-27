using DotKt.Bir;
using DotKt.Bir.Lowering;
using MessagePack;

// Constructor adapters use the same declared codec dispatch and owning phase
// model as file and inline/default executable carriers. Bytes stay opaque to
// ordinary lowering; no body text or legacy carrier probing is involved.
static class ConstructorAdapterCarrier
{
    internal const string AttributeName = CompilerCarrierCatalog.Body;
    internal const string Codec = BirCarrier.MessagePackV1;

    internal static byte[] Encode(string codec, BirConstructorAdapterPayload payload) => BirCarrier.EncodeBody(codec, payload,
        (writer, value) => value.WriteJson(writer),
        (ref MessagePackWriter writer, BirConstructorAdapterPayload value) =>
            EmbeddedBirMessagePack.Plain.WriteBirConstructorAdapterPayload(ref writer, value, 0));

    internal static BirConstructorAdapterPayload Decode(string codec, byte[] content, Guid? module = null,
        StdlibDefinitionScope stdlibDefinitions = null)
    {
        var payload = BirCarrier.DecodeBody(codec, content, BirGraphJson.ReadBirConstructorAdapterPayload,
            new EmbeddedBirMessagePack(module, stdlibDefinitions).ReadBirConstructorAdapterPayload);
        if (payload.Parameters.Value.Length != payload.Signature.Value.Length
            || payload.Arguments.Value.Length != payload.TerminalSignature.Value.Length)
            throw new FormatException("Constructor-adapter signature and argument arities differ");
        _ = payload.Statements.Value;
        return payload;
    }

    internal static BirConstructorAdapterPayload Import(string codec, byte[] content, string producerAssembly, string path,
        Guid? module = null, StdlibDefinitionScope stdlibDefinitions = null) =>
        MaterializedBirPayload.AdmitImported(Decode(codec, content, module, stdlibDefinitions),
            producerAssembly, path, module, stdlibDefinitions);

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
        var codec = ((BirLiteral.TextLiteral)((BirConstant)arguments[1]).Value.Value).Value;
        var bytes = (BirOpaqueBytes)arguments[2];
        var payload = Decode(codec, bytes.Bytes.Value);
        rewrite(payload);
        bytes.Bytes = Publish(codec, payload);
    }

    internal static BirAttribute Create(BirConstructorAdapterPayload source)
    {
        var outgoing = (BirConstructorAdapterPayload)source.DeepClone();
        MaterializedBirPayload.HideSourceSpans(outgoing);
        return ExecutableBirCodec.Carrier(Publish(Codec, outgoing));
    }

}
