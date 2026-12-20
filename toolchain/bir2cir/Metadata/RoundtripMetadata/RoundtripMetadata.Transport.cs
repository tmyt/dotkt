using DotKt.Bir;
using DotKt.Cir;
using A = DotKt.Cir.AttributeArgument;

static partial class RoundtripMetadata
{
    // These are the compiler-owned, explicitly declared MessagePack carrier
    // contracts. Do not infer a carrier from an arbitrary attribute's arguments.
    // All source capture/rewriting is complete before the physical projection
    // invokes this boundary. Nested opaque bytes remain byte-for-byte intact.
    internal static int CarrierCodecSlot(string name) => CompilerCarrierCatalog.Find(name)?.CodecSlot ?? -1;

    internal static AttributeApplication PhysicalDeclarationIdentity(string id, bool release) => SelectCarrierTransport(new(
        new TypeNode.Fqn(AKDeclarationIdentity),
        [new TypeNode.Fqn("System.String"), new TypeNode.Array(new TypeNode.Fqn("System.Byte"))],
        [new A.TextValue(BirCarrier.MessagePackV1), new A.BytesValue(DeclarationIdentityCodec.Encode(new(id, PhysicalOnly: true)))],
        LocalCtorIndex: CompilerCarrierConstructorIndex), release);

    internal static AttributeApplication SelectCarrierTransport(AttributeApplication attribute, bool release)
    {
        if (!release || attribute.AttrExternal == true) return attribute;
        var slot = CarrierCodecSlot((attribute.Attr as TypeNode.Fqn)?.Name);
        if (slot < 0) return attribute;
        var codec = (A.TextValue)attribute.Args[slot];
        var bytes = (A.BytesValue)attribute.Args[slot + 1];
        if (bytes.TokenKeys != null)
        {
            // The bytes become final only after the emitter has allocated the requested rows.
            if (codec.Value == BirCarrier.MessagePackV1)
                attribute.Args[slot + 1] = bytes with { DeflateCodec = BirCarrier.MessagePackDeflateV1 };
            return attribute;
        }
        var selected = BirCarrier.SelectTransport(codec.Value, bytes.Bytes, release);
        if (selected.Codec == codec.Value) return attribute;
        attribute.Args[slot] = new A.TextValue(selected.Codec);
        attribute.Args[slot + 1] = new A.BytesValue(selected.Content);
        return attribute;
    }
}
