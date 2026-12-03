#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using MessagePack;

namespace DotKt.Bir;

internal enum DeclarationSlotRole { Ordinary = 0, ExtensionReceiver = 1, ContextParameter = 2 }
internal enum SlotMetadataTarget { Parameter, Return, Field, Property }

// Different consumers may ask different questions about the same slot.
// Sharing a node must not erase the fact that a particular role is present.
internal sealed record SlotMetadata(
    TypeNode? Exact = null,
    TypeNode? SuspendFunction = null,
    TypeNode? Erased = null,
    DeclarationSlotRole Role = DeclarationSlotRole.Ordinary,
    int ContextCount = 0,
    bool Bottom = false,
    bool ReceiverFunction = false)
{
    internal TypeNode? Surface => Exact ?? SuspendFunction ?? Erased;
    internal bool IsEmpty => Surface is null && Role == DeclarationSlotRole.Ordinary
        && ContextCount == 0 && !Bottom && !ReceiverFunction;
}

internal static class SlotMetadataCodec
{
    internal const string AttributeName = "DotKt.Runtime.CompilerServices.KotlinSlotMetadataAttribute";
    internal const int CodecArgument = 0;
    private const int Role = 0, Nodes = 1, Exact = 2, SuspendFunction = 3, Erased = 4,
        ContextCount = 5, Bottom = 6, ReceiverFunction = 7;

    internal static bool IsSlot(HandleKind kind) => kind is HandleKind.Parameter
        or HandleKind.FieldDefinition or HandleKind.PropertyDefinition;

    internal static SlotMetadataTarget Target(HandleKind kind, int sequence = 0) => kind switch
    {
        HandleKind.Parameter => sequence == 0 ? SlotMetadataTarget.Return : SlotMetadataTarget.Parameter,
        HandleKind.FieldDefinition => SlotMetadataTarget.Field,
        HandleKind.PropertyDefinition => SlotMetadataTarget.Property,
        _ => throw new InvalidDataException("[KotlinSlotMetadata] is not applied to a declaration slot"),
    };

    internal static byte[] Encode(SlotMetadata value, SlotMetadataTarget target)
    {
        Validate(value, target);
        return BirCarrier.EncodeMetadata(value, Write);
    }

    private static void Write(ref MessagePackWriter writer, SlotMetadata value)
    {
        List<(TypeNode Type, byte[] Data)>? nodes = null;
        // First use is exact, suspend function, then erased. Compare the
        // full canonical encoding, not equality of CLR signature keys.
        var exact = Intern(value.Exact);
        var suspend = Intern(value.SuspendFunction);
        var erased = Intern(value.Erased);
        writer.WriteMapHeader((value.Role != DeclarationSlotRole.Ordinary ? 1 : 0)
            + (nodes is null ? 0 : 1) + (exact.HasValue ? 1 : 0) + (suspend.HasValue ? 1 : 0)
            + (erased.HasValue ? 1 : 0) + (value.ContextCount != 0 ? 1 : 0)
            + (value.Bottom ? 1 : 0) + (value.ReceiverFunction ? 1 : 0));
        if (value.Role != DeclarationSlotRole.Ordinary) { writer.Write(Role); writer.Write((int)value.Role); }
        if (nodes is not null)
        {
            writer.Write(Nodes);
            writer.WriteArrayHeader(nodes.Count);
            foreach (var node in nodes) writer.WriteRaw(node.Data);
        }
        if (exact.HasValue) { writer.Write(Exact); writer.Write(exact.Value); }
        if (suspend.HasValue) { writer.Write(SuspendFunction); writer.Write(suspend.Value); }
        if (erased.HasValue) { writer.Write(Erased); writer.Write(erased.Value); }
        if (value.ContextCount != 0) { writer.Write(ContextCount); writer.Write(value.ContextCount); }
        if (value.Bottom) { writer.Write(Bottom); writer.Write(true); }
        if (value.ReceiverFunction) { writer.Write(ReceiverFunction); writer.Write(true); }

        int? Intern(TypeNode? type)
        {
            if (type is null) return null;
            nodes ??= new(3);
            for (var i = 0; i < nodes.Count; i++)
                if (TypeNodeDataEquality.Equal(nodes[i].Type, type)) return i;
            var data = TypeNodeCarrier.Encode(TypeNodeCarrier.Codec, type);
            for (var i = 0; i < nodes.Count; i++)
                if (data.AsSpan().SequenceEqual(nodes[i].Data)) return i;
            nodes.Add((type, data));
            return nodes.Count - 1;
        }
    }

    internal static SlotMetadata Decode(string codec, byte[] content, SlotMetadataTarget target)
    {
        try
        {
            var reader = new MessagePackReader(BirCarrier.LogicalMessagePack(codec, content));
            var count = reader.ReadMapHeader();
            if (count is < 1 or > 8) throw new FormatException("invalid field count");
            TypeNode[]? nodes = null;
            int? exact = null, suspend = null, erased = null;
            var role = DeclarationSlotRole.Ordinary;
            var contextCount = 0;
            var bottom = false;
            var receiver = false;
            var seen = 0;
            for (var i = 0; i < count; i++)
            {
                var key = reader.ReadInt32();
                if (key is < Role or > ReceiverFunction || (seen & (1 << key)) != 0)
                    throw new FormatException("unknown or duplicate field");
                seen |= 1 << key;
                switch (key)
                {
                    case Role:
                        role = reader.ReadInt32() switch
                        {
                            1 => DeclarationSlotRole.ExtensionReceiver,
                            2 => DeclarationSlotRole.ContextParameter,
                            _ => throw new FormatException("invalid declaration parameter role"),
                        };
                        break;
                    case Nodes:
                        var size = reader.ReadArrayHeader();
                        if (size is < 1 or > 3) throw new FormatException("invalid local node count");
                        nodes = new TypeNode[size];
                        for (var j = 0; j < size; j++) nodes[j] = TypeNodeMessagePack.Read(ref reader);
                        break;
                    case Exact: exact = reader.ReadInt32(); break;
                    case SuspendFunction: suspend = reader.ReadInt32(); break;
                    case Erased: erased = reader.ReadInt32(); break;
                    case ContextCount: contextCount = Positive(ref reader); break;
                    case Bottom: bottom = True(ref reader); break;
                    case ReceiverFunction: receiver = True(ref reader); break;
                }
            }
            if (!reader.End) throw new FormatException("trailing data");
            var used = 0;
            var result = new SlotMetadata(Resolve(exact), Resolve(suspend), Resolve(erased), role, contextCount, bottom, receiver);
            if (nodes is not null)
            {
                if (used != (1 << nodes.Length) - 1) throw new FormatException("unused local node");
                if (nodes.Length > 1)
                {
                    var encoded = new byte[nodes.Length][];
                    for (var i = 0; i < nodes.Length; i++)
                    {
                        var data = encoded[i] = TypeNodeCarrier.Encode(TypeNodeCarrier.Codec, nodes[i]);
                        for (var j = 0; j < i; j++)
                            if (data.AsSpan().SequenceEqual(encoded[j])) throw new FormatException("duplicate local node");
                    }
                }
            }
            Validate(result, target);
            return result;

            TypeNode? Resolve(int? index)
            {
                if (!index.HasValue) return null;
                if (nodes is null || (uint)index.Value >= (uint)nodes.Length)
                    throw new FormatException("invalid local node reference");
                used |= 1 << index.Value;
                return nodes[index.Value];
            }
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException
            or OverflowException or NotSupportedException or EndOfStreamException or MessagePackSerializationException)
        {
            throw new InvalidDataException("malformed [KotlinSlotMetadata] payload: " + ex.Message, ex);
        }
    }

    private static int Positive(ref MessagePackReader reader) =>
        reader.ReadInt32() is var count && count > 0 ? count : throw new FormatException("invalid context count");

    private static bool True(ref MessagePackReader reader) =>
        reader.ReadBoolean() ? true : throw new FormatException("present flag must be true");

    private static void Validate(SlotMetadata value, SlotMetadataTarget target)
    {
        if (target is < SlotMetadataTarget.Parameter or > SlotMetadataTarget.Property)
            throw new FormatException("invalid declaration slot");
        if (value.IsEmpty) throw new FormatException("empty slot metadata");
        if (value.Role is < DeclarationSlotRole.Ordinary or > DeclarationSlotRole.ContextParameter
            || value.Role != DeclarationSlotRole.Ordinary && target != SlotMetadataTarget.Parameter)
            throw new FormatException("declaration role requires a non-return Param");
        if (value.ContextCount < 0) throw new FormatException("invalid context count");
        if (value.Bottom && (target != SlotMetadataTarget.Return || value.Surface is not null
            || value.ContextCount != 0 || value.ReceiverFunction))
            throw new FormatException("bottom is only a fallback for a return");
    }
}
