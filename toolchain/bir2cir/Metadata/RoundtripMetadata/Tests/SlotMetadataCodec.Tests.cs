using DotKt.Bir;
using MessagePack;

static class SlotMetadataCodecTests
{
    internal static void Run()
    {
        const string codec = TypeNodeCarrier.Codec;
        const SlotMetadataTarget parameter = SlotMetadataTarget.Parameter;
        const SlotMetadataTarget result = SlotMetadataTarget.Return;
        var owner = new TypeNode.Nullable(new TypeNode.Tv("type", 0));
        var method = new TypeNode.Nullable(new TypeNode.Tv("method", 0));
        var shared = SlotMetadataCodec.Encode(new(Exact: owner, Erased: owner), parameter);
        var wire = new MessagePackReader(shared);
        if (wire.ReadMapHeader() != 3 || wire.ReadInt32() != 1 || wire.ReadArrayHeader() != 1)
            throw new InvalidOperationException("Equal slot types did not share one node");
        _ = TypeNodeMessagePack.Read(ref wire);
        if (wire.ReadInt32() != 2 || wire.ReadInt32() != 0 || wire.ReadInt32() != 4 || wire.ReadInt32() != 0 || !wire.End)
            throw new InvalidOperationException("An exact/erased slot must retain both distinct role keys");

        var exact = new TypeNode.Fn(false, owner, [method]);
        var alternate = exact with { Ctx = [] };
        var checkedCanonical = SlotMetadataCodec.Decode(codec,
            SlotMetadataCodec.Encode(new(Exact: exact, Erased: alternate), parameter), parameter);
        if (!ReferenceEquals(checkedCanonical.Exact, checkedCanonical.Erased))
            throw new InvalidOperationException("Pool equality must use the canonical TypeNode encoding");

        var suspend = new TypeNode.Fn(true, owner, [], method);
        var distinct = SlotMetadataCodec.Decode(codec,
            SlotMetadataCodec.Encode(new(owner, suspend, method, DeclarationSlotRole.ContextParameter), parameter), parameter);
        if (!TypeNodeDataEquality.Equal(distinct.Exact, owner) || !TypeNodeDataEquality.Equal(distinct.SuspendFunction, suspend)
            || !TypeNodeDataEquality.Equal(distinct.Erased, method) || distinct.Role != DeclarationSlotRole.ContextParameter)
            throw new InvalidOperationException("Scoped types or declaration role were not preserved");

        var unsorted = BirCarrier.EncodeMetadata(owner, static (ref MessagePackWriter writer, TypeNode type) => {
            writer.WriteMapHeader(3);
            writer.Write(4); writer.Write(0);
            writer.Write(2); writer.Write(0);
            writer.Write(1); writer.WriteArrayHeader(1);
            TypeNodeMessagePack.Write(ref writer, type);
        });
        var reordered = SlotMetadataCodec.Decode(codec, unsorted, SlotMetadataTarget.Field);
        if (!TypeNodeDataEquality.Equal(reordered.Exact, owner) || !ReferenceEquals(reordered.Exact, reordered.Erased))
            throw new InvalidOperationException("Slot maps must decode independently of field order");
        var bottom = SlotMetadataCodec.Encode(new(Bottom: true), result);
        if (!SlotMetadataCodec.Decode(codec, bottom, result).Bottom)
            throw new InvalidOperationException("Native fallback return lost bottom role");

        Reject([0x80], parameter); // empty record
        Reject([0x81, 0x02, 0x01], parameter); // missing pool
        Reject([0x82, 0x00, 0x01, 0x00, 0x02], parameter); // contradictory roles
        Reject([0x81, 0x05, 0x00], parameter); // explicit zero context count
        Reject([0x81, 0x07, 0xc2], parameter); // false cannot carry a residual role
        Reject([0x81, 0x00, 0x01], SlotMetadataTarget.Property);
        Reject([0x81, 0x00, 0x01], result);
        Reject(bottom, SlotMetadataTarget.Field);
        Reject([.. bottom, 0x00], result); // extra MessagePack after complete record

        Console.WriteLine("[typed slot metadata] self-test OK (local pool, separate roles, exact frames and malformed records)");

        static void Reject(byte[] bytes, SlotMetadataTarget target)
        {
            try { _ = SlotMetadataCodec.Decode(TypeNodeCarrier.Codec, bytes, target); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Malformed current slot metadata was accepted");
        }
    }
}
