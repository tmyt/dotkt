using DotKt.Bir;
using DotKt.Bir.Lowering;
using MessagePack;

// Constructor adapters use the same raw MessagePack transport and owning phase
// model as inline/default executable carriers. Bytes stay opaque to
// ordinary lowering; no body text or legacy carrier probing is involved.
static class ConstructorAdapterCarrier
{
    internal const string AttributeName = CompilerCarrierCatalog.Body;
    internal static byte[] Encode(BirConstructorAdapterPayload payload) => BirCarrier.EncodeBody(payload,
        (ref MessagePackWriter writer, BirConstructorAdapterPayload value) =>
            EmbeddedBirMessagePack.Plain.WriteBirConstructorAdapterPayload(ref writer, value, 0));

    internal static BirConstructorAdapterPayload Decode(byte[] content, Guid? module = null,
        DefinitionImports imports = null)
    {
        var payload = BirCarrier.DecodeBody(content,
            new EmbeddedBirMessagePack(module, imports, privateAdapter: true).ReadBirConstructorAdapterPayload);
        if (payload.Parameters.Value.Length != payload.Signature.Value.Length
            || payload.Arguments.Value.Length != payload.TerminalSignature.Value.Length)
            throw new FormatException("Constructor-adapter signature and argument arities differ");
        _ = payload.Statements.Value;
        return payload;
    }

    internal static BirConstructorAdapterPayload Import(byte[] content, string producerAssembly, string path,
        Guid? module = null, DefinitionImports imports = null) =>
        MaterializedBirPayload.AdmitImported(Decode(content, module, imports),
            producerAssembly, path, module, imports);

    static byte[] Publish(BirConstructorAdapterPayload payload)
    {
        DeclarationSelectionCustody.Publish(payload, "constructor adapter payload");
        return Encode(payload);
    }

    internal static bool Same(BirConstructorAdapterPayload left, BirConstructorAdapterPayload right) => ReferenceEquals(left, right)
        || Encode(left).AsSpan().SequenceEqual(Encode(right));

    internal static void Rewrite(BirAttribute attribute, Action<BirConstructorAdapterPayload> rewrite)
    {
        var bytes = ExecutableBirCodec.Content(attribute);
        var payload = Decode(bytes.Bytes.Value);
        rewrite(payload);
        bytes.Bytes = Publish(payload);
    }

    internal static BirAttribute Create(BirConstructorAdapterPayload source)
    {
        var outgoing = (BirConstructorAdapterPayload)source.DeepClone();
        MaterializedBirPayload.HideSourceSpans(outgoing);
        return ExecutableBirCodec.Carrier(Publish(outgoing));
    }

}
