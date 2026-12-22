#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using MessagePack;

namespace DotKt.Bir;

internal enum DeclarationSlotRole { Ordinary = 0, ExtensionReceiver = 1, ContextParameter = 2 }
internal enum SlotMetadataTarget { Parameter, Return, Field }

// Source index, never a CLI sequence number. Null denotes the source return.
internal readonly record struct SlotSourceOccurrence(int? ParameterIndex, bool Projected = false)
{
    internal static SlotSourceOccurrence Return => new(null);

    internal TypeNode Select(IReadOnlyList<TypeNode> parameters, TypeNode result) => ParameterIndex is not int index
        ? result : (uint)index < (uint)parameters.Count ? parameters[index] : throw new FormatException("invalid source parameter index");

    internal TypeNode Resolve(DeclarationIdentityMetadata? identity, int physicalParameterCount, int sequence)
    {
        var signature = identity?.Signature ?? throw new FormatException("owning MethodDef has no trusted source signature");
        if (physicalParameterCount != signature.Parameters.Length + (identity!.NullableWitness?.Length ?? 0))
            throw new FormatException("source signature does not match the MethodDef parameter frame");
        if (ParameterIndex.HasValue && (sequence <= 0 || sequence > signature.Parameters.Length))
            throw new FormatException("signature reference on a hidden parameter");
        return Select(signature.Parameters, signature.ReturnType);
    }
}

// The writer can offer this only after proving that the signature occurrence
// and the physical slot are the same declaration fact in the same frame.
internal sealed record SlotSignatureNode(SlotSourceOccurrence Occurrence, TypeNode Type);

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
    internal const string AttributeName = CompilerCarrierCatalog.Binding;
    internal const int CodecArgument = 0;
    private const int Role = 0, Nodes = 1, Exact = 2, SuspendFunction = 3, Erased = 4,
        ContextCount = 5, Bottom = 6, ReceiverFunction = 7;
    private enum ReferenceKind { Local, Parameter, Return }
    private readonly record struct Reference(ReferenceKind Kind, int Index = 0, bool Projected = false);

    internal static SlotMetadataTarget Target(HandleKind kind, int sequence = 0) => kind switch
    {
        HandleKind.Parameter => sequence == 0 ? SlotMetadataTarget.Return : SlotMetadataTarget.Parameter,
        HandleKind.FieldDefinition => SlotMetadataTarget.Field,
        _ => throw new InvalidDataException("[KotlinSlotMetadata] is not applied to a declaration slot"),
    };

    internal static byte[] Encode(SlotMetadata value, SlotMetadataTarget target, SlotSignatureNode? source = null)
    {
        Validate(value, target);
        if (source is not null) ValidateOccurrence(source.Occurrence, target);
        return BirCarrier.EncodeMetadata((value, source), Write);
    }

    internal static void WriteField(ref MessagePackWriter writer, SlotMetadata value)
    {
        Validate(value, SlotMetadataTarget.Field);
        Write(ref writer, (value, null));
    }

    private static void Write(ref MessagePackWriter writer, (SlotMetadata Value, SlotSignatureNode? Source) input)
    {
        var (value, source) = input;
        List<(TypeNode Type, byte[] Data)>? nodes = null;
        byte[]? sourceData = null;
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
        if (exact.HasValue) { writer.Write(Exact); WriteReference(ref writer, exact.Value); }
        if (suspend.HasValue) { writer.Write(SuspendFunction); WriteReference(ref writer, suspend.Value); }
        if (erased.HasValue) { writer.Write(Erased); WriteReference(ref writer, erased.Value); }
        if (value.ContextCount != 0) { writer.Write(ContextCount); writer.Write(value.ContextCount); }
        if (value.Bottom) { writer.Write(Bottom); writer.Write(true); }
        if (value.ReceiverFunction) { writer.Write(ReceiverFunction); writer.Write(true); }

        Reference? Intern(TypeNode? type)
        {
            if (type is null) return null;
            if (source is not null && TypeNodeDataEquality.Equal(source.Type, type))
                return SourceReference(source.Occurrence);
            if (nodes is not null)
                for (var i = 0; i < nodes.Count; i++)
                    if (TypeNodeDataEquality.Equal(nodes[i].Type, type)) return new(ReferenceKind.Local, i);
            var data = TypeNodeCarrier.Encode(TypeNodeCarrier.Codec, type);
            if (source is not null && data.AsSpan().SequenceEqual(sourceData ??=
                    TypeNodeCarrier.Encode(TypeNodeCarrier.Codec, source.Type)))
                return SourceReference(source.Occurrence);
            nodes ??= new(3);
            for (var i = 0; i < nodes.Count; i++)
                if (data.AsSpan().SequenceEqual(nodes[i].Data)) return new(ReferenceKind.Local, i);
            nodes.Add((type, data));
            return new(ReferenceKind.Local, nodes.Count - 1);
        }
    }

    private static Reference SourceReference(SlotSourceOccurrence occurrence) => occurrence.ParameterIndex is int index
        ? new(ReferenceKind.Parameter, index, occurrence.Projected) : new(ReferenceKind.Return, Projected: occurrence.Projected);

    private static void WriteReference(ref MessagePackWriter writer, Reference reference)
    {
        if (reference.Kind == ReferenceKind.Local) { writer.Write(reference.Index); return; }
        if (reference.Kind == ReferenceKind.Parameter)
        {
            writer.WriteArrayHeader(2);
            writer.Write(reference.Projected ? "projectedParam" : "param");
            writer.Write(reference.Index);
        }
        else
        {
            writer.WriteArrayHeader(1);
            writer.Write(reference.Projected ? "projectedReturn" : "return");
        }
    }

    private static Reference ReadReference(ref MessagePackReader reader)
    {
        if (reader.NextMessagePackType == MessagePackType.Integer)
            return new(ReferenceKind.Local, reader.ReadInt32());
        var length = reader.ReadArrayHeader();
        if (length is < 1 or > 2) throw new FormatException("invalid signature reference size");
        return IrMessagePack.ReadString(ref reader) switch
        {
            "param" when length == 2 => new(ReferenceKind.Parameter, reader.ReadInt32()),
            "return" when length == 1 => new(ReferenceKind.Return),
            "projectedParam" when length == 2 => new(ReferenceKind.Parameter, reader.ReadInt32(), true),
            "projectedReturn" when length == 1 => new(ReferenceKind.Return, Projected: true),
            _ => throw new FormatException("invalid signature reference"),
        };
    }

    internal static SlotMetadata Decode(string codec, byte[] content, SlotMetadataTarget target,
        Func<SlotSourceOccurrence, TypeNode>? resolveSignature = null)
    {
        try
        {
            var reader = new MessagePackReader(BirCarrier.LogicalMessagePack(codec, content, BirCarrier.BindingV1));
            var count = reader.ReadMapHeader();
            if (count is < 1 or > 8) throw new FormatException("invalid field count");
            TypeNode[]? nodes = null;
            Reference? exact = null, suspend = null, erased = null;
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
                    case Exact: exact = ReadReference(ref reader); break;
                    case SuspendFunction: suspend = ReadReference(ref reader); break;
                    case Erased: erased = ReadReference(ref reader); break;
                    case ContextCount: contextCount = Positive(ref reader); break;
                    case Bottom: bottom = True(ref reader); break;
                    case ReceiverFunction: receiver = True(ref reader); break;
                }
            }
            if (!reader.End) throw new FormatException("trailing data");
            var used = 0;
            SlotSignatureNode? source = null;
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

            TypeNode? Resolve(Reference? reference)
            {
                if (reference is not { } selected) return null;
                if (selected.Kind == ReferenceKind.Local)
                {
                    if (nodes is null || (uint)selected.Index >= (uint)nodes.Length)
                        throw new FormatException("invalid local node reference");
                    used |= 1 << selected.Index;
                    return nodes[selected.Index];
                }
                var occurrence = new SlotSourceOccurrence(selected.Kind == ReferenceKind.Parameter ? selected.Index : null, selected.Projected);
                ValidateOccurrence(occurrence, target);
                if (source is not null && source.Occurrence != occurrence)
                    throw new FormatException("one slot references different source occurrences");
                return (source ??= new(occurrence, resolveSignature?.Invoke(occurrence)
                    ?? throw new FormatException("missing declaring signature reference"))).Type;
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

    private static void ValidateOccurrence(SlotSourceOccurrence occurrence, SlotMetadataTarget target)
    {
        if (occurrence.ParameterIndex is int index
            ? target != SlotMetadataTarget.Parameter || index < 0
            : target != SlotMetadataTarget.Return)
            throw new FormatException("signature reference does not describe this slot target");
    }

    private static void Validate(SlotMetadata value, SlotMetadataTarget target)
    {
        if (target is < SlotMetadataTarget.Parameter or > SlotMetadataTarget.Field)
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
