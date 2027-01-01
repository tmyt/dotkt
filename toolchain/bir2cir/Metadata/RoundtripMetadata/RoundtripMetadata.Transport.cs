using DotKt.Bir;
using DotKt.Cir;
using A = DotKt.Cir.AttributeArgument;

static partial class RoundtripMetadata
{
    // A physical framing request, not a second schema selector. Token fixups
    // address the logical bytes, so the emitter frames them only after linking.
    internal static AttributeApplication SelectCarrierTransport(AttributeApplication attribute, bool release)
    {
        if (attribute.AttrExternal == true
            || CompilerCarrierCatalog.Find((attribute.Attr as TypeNode.Fqn)?.Name) is not { PayloadSlot: >= 0 } carrier)
            return attribute;
        var slot = carrier.PayloadSlot;
        attribute.Args[slot] = ((A.BytesValue)attribute.Args[slot]) with { FramedDeflate = release };
        return attribute;
    }
}
