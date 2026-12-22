#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using DotKt.Toolchain;
using MessagePack;

namespace DotKt.Bir;

internal enum DeclarationSlotRole { Ordinary = 0, ExtensionReceiver = 1, ContextParameter = 2 }
internal enum SlotMetadataTarget { Parameter, Return, Field }

// Source index, never a CLI sequence number. Null denotes the source return.
internal readonly record struct SlotSourceOccurrence(int? ParameterIndex, bool InFir = false)
{
    internal static SlotSourceOccurrence Return => new(null);

    internal TypeNode Select(IReadOnlyList<TypeNode> parameters, TypeNode result) => ParameterIndex is not int index
        ? result : (uint)index < (uint)parameters.Count ? parameters[index] : throw new FormatException("invalid source parameter index");

    internal TypeNode In(DeclarationIdentitySignature signature) => Select(signature.Parameters, signature.ReturnType);

    internal TypeNode In(FirMethodTypes source) => source.ParameterSlots is { } parameters
        ? parameters[ParameterIndex!.Value] : In(source.Signature!);
}

// The writer can offer this only after proving that the signature occurrence
// and the physical slot are the same declaration fact in the same frame.
internal sealed record SlotSignatureNode(SlotSourceOccurrence Occurrence, TypeNode Type, TypeNode? FirType = null);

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

    // A direct slot has a source type even when the CLI has no Param row.
    // A suspend function value is distinct from the enclosing method being suspend.
    internal static TypeNode? SuspendShape(TypeNode? type) =>
        (type is TypeNode.Nullable nullable ? nullable.Of : type) is TypeNode.Fn { Suspend: true } fn ? fn : null;

    // Only the selected physical slot can supply this operand. CIR primitive
    // tokens denote ECMA primitives; identically spelled nominal types do not.
    internal static TypeNode? CliType(TypeNode? physical)
    {
        if (physical is TypeNode.Fqn { Args: null, Assembly: null, KotlinAssembly: null, Classifier: null,
                ProducerRelative: null, LocalDefinition: not true } f &&
            ExactReferenceTypeName.PrimitiveShorthand(f.Name) is { } primitive)
            return new TypeNode.Fqn(primitive);
        return Verbatim(physical) ? physical : null;

        static bool Verbatim(TypeNode? type) => type switch {
            TypeNode.Tv => true,
            TypeNode.ByRef r => Verbatim(r.Of),
            TypeNode.Array a => Verbatim(a.Elem),
            TypeNode.Fqn { Classifier: null, KotlinAssembly: null, ProducerRelative: null, LocalDefinition: not true } n =>
                n.Assembly == null ? n.Args == null && ExactReferenceTypeName.IsPrimitiveName(n.Name) :
                !ExactReferenceTypeName.IsPrimitiveName(n.Name) && (n.Args == null || n.Args.All(Verbatim)),
            _ => false
        };
    }

    internal static SlotMetadata? FromSource(SlotMetadata? delta, TypeNode? type, int contexts)
    {
        var value = delta ?? new SlotMetadata();
        if (value.ContextCount == 0 && contexts != 0) value = value with { ContextCount = contexts };
        if (value.Surface == null && !value.Bottom && type != null)
            value = value with { Exact = type, SuspendFunction = SuspendShape(type) };
        return value.IsEmpty ? null : value;
    }
}

internal static class SlotMetadataCodec
{
    internal const string AttributeName = CompilerCarrierCatalog.DotKtAbi;
    internal const int CodecArgument = 0;
    private const int Role = 0, Nodes = 1, Exact = 2, SuspendFunction = 3, Erased = 4,
        ContextCount = 5, Bottom = 6, ReceiverFunction = 7;
    private readonly record struct Reference(int Index, SlotSourceOccurrence? Source = null);
    // A role can select the CLI type of this very row. All non-negative
    // indices are local type literals; source positions are separate operands.
    private const int CliSlot = -1;

    internal static SlotMetadataTarget Target(HandleKind kind, int sequence = 0) => kind switch
    {
        HandleKind.Parameter => sequence == 0 ? SlotMetadataTarget.Return : SlotMetadataTarget.Parameter,
        HandleKind.FieldDefinition => SlotMetadataTarget.Field,
        _ => throw new InvalidDataException("[KotlinDotKtAbi] is not applied to a declaration slot"),
    };

    internal static byte[] Encode(SlotMetadata value, SlotMetadataTarget target, SlotSignatureNode? source = null,
        TypeNode? physical = null)
    {
        Validate(value, target);
        if (source is not null) ValidateOccurrence(source.Occurrence, target);
        return BirCarrier.EncodeMetadata((value, source, physical), Write);
    }

    internal static void WriteField(ref MessagePackWriter writer, SlotMetadata value, TypeNode? property, TypeNode? physical)
    {
        Validate(value, SlotMetadataTarget.Field);
        Write(ref writer, (value, property is null ? null :
            new SlotSignatureNode(new(null, InFir: true), property), physical));
    }

    private static void Write(ref MessagePackWriter writer, (SlotMetadata Value, SlotSignatureNode? Source, TypeNode? Physical) input)
    {
        var (value, source, physical) = input;
        List<(TypeNode Type, byte[] Data)>? nodes = null;
        // First use is exact, suspend function, then erased. Compare the
        // full canonical encoding, not equality of CLR signature keys.
        var exact = Intern(value.Exact);
        var suspend = value.SuspendFunction != null && TypeNodeDataEquality.Equal(
            value.SuspendFunction, SlotMetadata.SuspendShape(value.Exact)) ? null : Intern(value.SuspendFunction);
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
            if (source?.FirType != null && TypeNodeDataEquality.Equal(source.FirType, type))
                return new(0, source.Occurrence with { InFir = true });
            if (source != null && TypeNodeDataEquality.Equal(source.Type, type))
                return new(0, source.Occurrence);
            if (physical != null && TypeNodeDataEquality.Equal(physical, type))
                return new(CliSlot);
            if (nodes is not null)
                for (var i = 0; i < nodes.Count; i++)
                    if (TypeNodeDataEquality.Equal(nodes[i].Type, type)) return new(i);
            var data = TypeNodeCarrier.Encode(TypeNodeCarrier.Codec, type);
            nodes ??= new(3);
            for (var i = 0; i < nodes.Count; i++)
                if (data.AsSpan().SequenceEqual(nodes[i].Data)) return new(i);
            nodes.Add((type, data));
            return new(nodes.Count - 1);
        }
    }

    private static void WriteReference(ref MessagePackWriter writer, Reference reference)
    {
        if (reference.Source is not { } source) { writer.Write(reference.Index); return; }
        writer.WriteArrayHeader(2);
        writer.Write(source.InFir);
        writer.Write(source.ParameterIndex is int index ? index + 1 : 0);
    }

    private static Reference ReadReference(ref MessagePackReader reader)
    {
        if (reader.NextMessagePackType == MessagePackType.Integer) return new(reader.ReadInt32());
        if (reader.ReadArrayHeader() != 2) throw new FormatException("invalid signature reference");
        var fir = reader.ReadBoolean();
        var position = reader.ReadInt32();
        return new(0, new SlotSourceOccurrence(position == 0 ? null : position - 1, fir));
    }

    internal static SlotMetadata Decode(string codec, byte[] content, SlotMetadataTarget target,
        Func<SlotSourceOccurrence, TypeNode>? resolveSignature = null, Func<TypeNode>? resolvePhysical = null)
    {
        try
        {
            var reader = new MessagePackReader(BirCarrier.LogicalMessagePack(codec, content, BirCarrier.DotKtAbiV1));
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
            TypeNode? fir = null, lowered = null, physical = null;
            var logical = Resolve(exact);
            var result = new SlotMetadata(logical, Resolve(suspend) ?? SlotMetadata.SuspendShape(logical),
                Resolve(erased), role, contextCount, bottom, receiver);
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
                if (selected.Source is not { } occurrence)
                {
                    if (selected.Index == CliSlot) return physical ??= resolvePhysical!();
                    if (nodes is null || (uint)selected.Index >= (uint)nodes.Length)
                        throw new FormatException("invalid local node reference");
                    used |= 1 << selected.Index;
                    return nodes[selected.Index];
                }
                ValidateOccurrence(occurrence, target);
                ref var type = ref (occurrence.InFir ? ref fir : ref lowered);
                return type ??= resolveSignature?.Invoke(occurrence)
                    ?? throw new FormatException("missing declaring signature reference");
            }
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException
            or OverflowException or NotSupportedException or EndOfStreamException or MessagePackSerializationException)
        {
            throw new InvalidDataException("malformed [KotlinDotKtAbi] slot payload: " + ex.Message, ex);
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
            : target != SlotMetadataTarget.Return && !(target == SlotMetadataTarget.Field && occurrence.InFir))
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
