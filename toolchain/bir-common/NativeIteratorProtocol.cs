#nullable enable
using System;
using MessagePack;

namespace DotKt.Bir;

// The owner of each selected slot is a constructed declaration in the open
// frame of the projected Kotlin iterator, not a name to resolve on its receiver.
internal sealed record NativeIteratorSlot(TypeNode.Fqn Owner, string Member, string MethodKey);

internal sealed record NativeIteratorProtocol(
    NativeIteratorSlot Factory, NativeIteratorSlot Advance, NativeIteratorSlot Current)
{
    public string Encode() => Convert.ToBase64String(BirCarrier.EncodeMetadata(this, Write));

    public static NativeIteratorProtocol Decode(TypeNode.Fqn factoryOwner, string factoryMember, string content)
    {
        var reader = new MessagePackReader(Convert.FromBase64String(content));
        if (reader.ReadArrayHeader() != 3) throw new FormatException("Invalid CLR iterator protocol");
        var result = new NativeIteratorProtocol(Slot(factoryOwner, factoryMember, reader.ReadString()),
            ReadSlot(ref reader), ReadSlot(ref reader));
        if (!reader.End) throw new FormatException("Invalid CLR iterator protocol");
        return result;
    }

    static void Write(ref MessagePackWriter writer, NativeIteratorProtocol value)
    {
        writer.WriteArrayHeader(3);
        // The external declaration binding already names the factory owner
        // and member. Do not give that slot two independently stored owners.
        writer.Write(value.Factory.MethodKey);
        WriteSlot(ref writer, value.Advance);
        WriteSlot(ref writer, value.Current);
    }

    static void WriteSlot(ref MessagePackWriter writer, NativeIteratorSlot slot)
    {
        writer.WriteArrayHeader(3);
        TypeNodeMessagePack.Write(ref writer, slot.Owner);
        writer.Write(slot.Member);
        writer.Write(slot.MethodKey);
    }

    static NativeIteratorSlot ReadSlot(ref MessagePackReader reader)
    {
        if (reader.ReadArrayHeader() != 3 || TypeNodeMessagePack.Read(ref reader) is not TypeNode.Fqn owner)
            throw new FormatException("Invalid CLR iterator slot");
        return Slot(owner, reader.ReadString(), reader.ReadString());
    }

    static NativeIteratorSlot Slot(TypeNode.Fqn owner, string? member, string? key) =>
        owner.Assembly is { Length: > 0 } && member is { Length: > 0 } && key is { Length: > 0 }
            ? new NativeIteratorSlot(owner, member, key)
            : throw new FormatException("Invalid CLR iterator slot");
}
