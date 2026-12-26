#nullable enable
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using MessagePack;

namespace DotKt.Bir;

internal enum KotlinTypeRole { None = 0, Authored = 1, Implementation = 2, FileFacade = 3 }
internal enum UnsignedArrayElementKind { UByte = 1, UShort = 2, UInt = 3, ULong = 4 }

[Flags]
internal enum KotlinTypeFlags
{
    None = 0, Object = 2, Value = 8, ConstructedDispatch = 32, IndependentFrame = 64,
}

internal sealed record TypeMetadata(
    KotlinTypeRole Role = KotlinTypeRole.None,
    KotlinTypeFlags Flags = KotlinTypeFlags.None,
    string? Visibility = null,
    int? InnerCaptured = null,
    TypeNode? Representation = null,
    TypeHierarchyMetadata? Hierarchy = null,
    ManagedReferenceTypeMetadata? ManagedReference = null,
    CompanionTypeMetadata? Companion = null,
    StaticTypeMetadata? Statics = null,
    RichEnumMetadata? RichEnum = null,
    int? SingletonField = null,
    ValueStorageMetadata? ValueStorage = null,
    UnsignedArrayElementKind? UnsignedArrayElement = null)
{
    internal bool IsEmpty => Role == KotlinTypeRole.None && Flags == KotlinTypeFlags.None &&
        Visibility is null && InnerCaptured is null && Representation is null && Hierarchy is null &&
        ManagedReference is null && Companion is null && Statics is null && RichEnum is null
        && SingletonField is null && ValueStorage is null && UnsignedArrayElement is null;
    internal bool HasFlag(KotlinTypeFlags flag) => (Flags & flag) != 0;

    // T4 is the explicit Kotlin type of this representation. Neither the
    // generated name nor a CompilerGenerated annotation identifies a view.
    internal TypeNode.Fqn? StarProjection =>
        Representation is TypeNode.Fqn { Args: { Length: > 0 } args } source &&
        args.All(arg => arg is TypeNode.Star) ? source : null;

    // Each alternative actually declares an owner or attaches the TypeDef
    // to one. Unrelated type facts and mere ABI attribute presence do not.
    internal bool HasKotlinOwnerContract => Role is KotlinTypeRole.Authored or KotlinTypeRole.FileFacade ||
        HasFlag(KotlinTypeFlags.ConstructedDispatch) || Representation != null || Companion != null || Statics != null;
}

internal sealed record TypeHierarchyMetadata(
    TypeNode? Base = null,
    ImmutableArray<TypeNode> Interfaces = default,
    // One direct InterfaceImpl ordinal per restored interface (-1 for a
    // source-only edge). Multiple source interfaces can share one CLI row.
    ImmutableArray<int> InterfaceRows = default,
    ImmutableSortedDictionary<int, ImmutableArray<TypeNode>>? Bounds = null,
    ImmutableSortedDictionary<int, string>? Variances = null,
    NullableRepresentationFrame? NullableFrame = null,
    // Position 0 is the base, 1..n are the recorded interfaces, in lowering
    // order. Each value points into this class's own FIR supertype vector.
    ImmutableSortedDictionary<int, int>? FirParents = null)
{
    internal TypeHierarchyMetadata RewriteTypes(Func<TypeNode, TypeNode> rewrite) => this with {
        Base = Base is { } parent ? rewrite(parent) : null,
        Interfaces = Interfaces.IsDefault ? default : Interfaces.Select(rewrite).ToImmutableArray(),
        Bounds = Bounds?.ToImmutableSortedDictionary(pair => pair.Key,
            pair => pair.Value.Select(rewrite).ToImmutableArray()),
    };

    // A bound row with no entries is significant even when the other facts are absent.
    internal int PartCount => (Base is null ? 0 : 1) + (Interfaces.IsDefaultOrEmpty ? 0 : 1) +
        (InterfaceRows.IsDefaultOrEmpty ? 0 : 1) + (Bounds is { Count: > 0 } ? 1 : 0) +
        (Variances is { Count: > 0 } ? 1 : 0) + (NullableFrame is null ? 0 : 1) +
        (FirParents is null ? 0 : 1);
}

// Parameter i of the physical interface uses slot Slots[i] of the semantic owner.
// Synthetic contracts need not correspond to a source declaration ID.
internal sealed record ManagedReferenceTypeMetadata(string Owner, int? Declaration, ImmutableArray<int> Slots,
    int SlotMethod, int InvokerMethod);
internal sealed record CompanionTypeMetadata(string Owner, string Name, string Visibility);
// A non-generic implementation TypeDef is hosted separately from its generic
// declaring TypeDef. Only an owner without a matching FIR name needs a spelling.
internal sealed record StaticTypeMetadata(int OwnerToken, string? Owner = null);
internal sealed record ValueStorageMetadata(string? Property, int FieldToken, int? GetterToken);
// Source order is explicit. Both the FIR extension and a source-less
// header carry the selected name/ordinal fields, values/valueOf methods,
// then one FieldDef per entry. Only the latter needs standalone names.
internal sealed record RichEnumMetadata(ImmutableArray<string> Entries, byte[] Rows)
{
    internal int Row(int position) => BinaryPrimitives.ReadInt32LittleEndian(Rows.AsSpan(sizeof(int) * position));
}

internal static class TypeMetadataCodec
{
    internal const string AttributeName = CompilerCarrierCatalog.DotKtAbi;
    private const int Role = 0, Flags = 1, Visibility = 2, InnerCaptured = 3, Representation = 4, Hierarchy = 5;
    private const int Companion = 6, Statics = 7, ManagedReference = 8, RichEnum = 9;
    private const int SingletonField = 10, ValueStorage = 11, UnsignedArrayElement = 12;
    private static readonly char[] ForbiddenCompanionNameCharacters = ['.', '/', '\\', '<', '>', ':', '[', ']', '$'];
    private const KotlinTypeFlags SupportedFlags = KotlinTypeFlags.Object |
        KotlinTypeFlags.Value | KotlinTypeFlags.ConstructedDispatch | KotlinTypeFlags.IndependentFrame;

    internal static byte[] Encode(TypeMetadata value)
    {
        Validate(value);
        return BirCarrier.EncodeMetadata(value, Write);
    }

    private static void Write(ref MessagePackWriter writer, TypeMetadata value)
    {
        writer.WriteMapHeader((value.Role != KotlinTypeRole.None ? 1 : 0) +
            (value.Flags != KotlinTypeFlags.None ? 1 : 0) + (value.Visibility is null ? 0 : 1) +
            (value.InnerCaptured.HasValue ? 1 : 0) + (value.Representation is null ? 0 : 1) +
            (value.Hierarchy is null ? 0 : 1) + (value.Companion is null ? 0 : 1) +
            (value.Statics is null ? 0 : 1) + (value.ManagedReference is null ? 0 : 1) +
            (value.RichEnum is null ? 0 : 1) + (value.SingletonField is null ? 0 : 1)
            + (value.ValueStorage is null ? 0 : 1) + (value.UnsignedArrayElement is null ? 0 : 1));
        if (value.Role != KotlinTypeRole.None) { writer.Write(Role); writer.Write((int)value.Role); }
        if (value.Flags != KotlinTypeFlags.None) { writer.Write(Flags); writer.Write((int)value.Flags); }
        if (value.Visibility is { } visibility) { writer.Write(Visibility); IrMessagePack.WriteString(ref writer, visibility); }
        if (value.InnerCaptured is int width) { writer.Write(InnerCaptured); writer.Write(width); }
        if (value.Representation is { } representation) { writer.Write(Representation); TypeNodeMessagePack.Write(ref writer, representation); }
        if (value.Hierarchy is { } hierarchy) { writer.Write(Hierarchy); WriteHierarchy(ref writer, hierarchy); }
        if (value.Companion is { } companion)
        {
            writer.Write(Companion); writer.WriteMapHeader(3);
            writer.Write("owner"); IrMessagePack.WriteString(ref writer, companion.Owner);
            writer.Write("name"); IrMessagePack.WriteString(ref writer, companion.Name);
            writer.Write("visibility"); IrMessagePack.WriteString(ref writer, companion.Visibility);
        }
        if (value.Statics is { } statics)
        {
            writer.Write(Statics);
            writer.WriteArrayHeader(statics.Owner is null ? 1 : 2);
            if (statics.Owner is { } owner) IrMessagePack.WriteString(ref writer, owner);
            var row = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(row, statics.OwnerToken);
            writer.Write(row);
        }
        if (value.RichEnum is { } rich)
        {
            writer.Write(RichEnum);
            writer.WriteArrayHeader(2);
            writer.WriteArrayHeader(rich.Entries.Length);
            foreach (var entry in rich.Entries) IrMessagePack.WriteString(ref writer, entry);
            writer.Write(rich.Rows);
        }
        // Definition row placeholders are terminal. Earlier metadata must
        // precede a payload whose final bytes receive FieldDef/MethodDef tokens.
        if (value.UnsignedArrayElement is { } unsigned)
        {
            writer.Write(UnsignedArrayElement);
            writer.Write((int)unsigned);
        }
        if (value.SingletonField is { } singleton)
        {
            writer.Write(SingletonField);
            var row = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(row, singleton);
            writer.Write(row);
        }
        if (value.ValueStorage is { } storage)
        {
            writer.Write(ValueStorage);
            writer.WriteArrayHeader(storage.Property == null ? 1 : 2);
            if (storage.Property is { } property) IrMessagePack.WriteString(ref writer, property);
            var rows = new byte[storage.GetterToken == null ? sizeof(int) : 2 * sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(rows, storage.FieldToken);
            if (storage.GetterToken is { } getter) BinaryPrimitives.WriteInt32LittleEndian(rows.AsSpan(sizeof(int)), getter);
            writer.Write(rows);
        }
        if (value.ManagedReference is { } reference)
        {
            writer.Write(ManagedReference);
            writer.WriteArrayHeader(3);
            IrMessagePack.WriteString(ref writer, reference.Owner);
            DeclarationIdentityCodec.WriteIndices(ref writer, reference.Slots);
            var rows = new byte[(reference.Declaration == null ? 2 : 3) * sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(rows, reference.SlotMethod);
            BinaryPrimitives.WriteInt32LittleEndian(rows.AsSpan(sizeof(int)), reference.InvokerMethod);
            if (reference.Declaration is { } selected) BinaryPrimitives.WriteInt32LittleEndian(rows.AsSpan(2 * sizeof(int)), selected);
            writer.Write(rows);
        }
    }

    internal static TypeMetadata Decode(string codec, byte[] content, int physicalArity)
    {
        try
        {
            var reader = new MessagePackReader(BirCarrier.LogicalMessagePack(codec, content, BirCarrier.DotKtAbiV1));
            var count = reader.ReadMapHeader();
            if (count is < 1 or > UnsignedArrayElement + 1) throw new FormatException("invalid field count");
            var role = KotlinTypeRole.None;
            var flags = KotlinTypeFlags.None;
            string? visibility = null;
            int? innerCaptured = null;
            TypeNode? representation = null;
            TypeHierarchyMetadata? hierarchy = null;
            ManagedReferenceTypeMetadata? managedReference = null;
            CompanionTypeMetadata? companion = null;
            StaticTypeMetadata? statics = null;
            RichEnumMetadata? richEnum = null;
            int? singleton = null;
            ValueStorageMetadata? valueStorage = null;
            UnsignedArrayElementKind? unsignedArrayElement = null;
            var seen = 0;
            for (var i = 0; i < count; i++)
            {
                var key = reader.ReadInt32();
                if (key is < Role or > UnsignedArrayElement || (seen & (1 << key)) != 0)
                    throw new FormatException("unknown or duplicate field");
                seen |= 1 << key;
                switch (key)
                {
                    case Role:
                        role = (KotlinTypeRole)reader.ReadInt32();
                        if (role == KotlinTypeRole.None) throw new FormatException("empty type role");
                        break;
                    case Flags:
                        flags = (KotlinTypeFlags)reader.ReadInt32();
                        if (flags == KotlinTypeFlags.None) throw new FormatException("empty type flags");
                        break;
                    case Visibility: visibility = IrMessagePack.ReadString(ref reader); break;
                    case InnerCaptured: innerCaptured = reader.ReadInt32(); break;
                    case Representation: representation = TypeNodeMessagePack.Read(ref reader); break;
                    case Hierarchy: hierarchy = ReadHierarchy(ref reader, physicalArity); break;
                    case Companion: companion = ReadCompanion(ref reader); break;
                    case Statics: statics = ReadStatics(ref reader); break;
                    case ManagedReference: managedReference = ReadManagedReference(ref reader); break;
                    case RichEnum:
                        reader.ReadArrayHeader();
                        var entries = ImmutableArray.CreateBuilder<string>(reader.ReadArrayHeader());
                        while (entries.Count < entries.Capacity) entries.Add(IrMessagePack.ReadString(ref reader));
                        richEnum = new(entries.MoveToImmutable(), reader.ReadBytes()!.Value.ToArray());
                        break;
                    case SingletonField: singleton = BinaryPrimitives.ReadInt32LittleEndian(reader.ReadBytes()!.Value.ToArray()); break;
                    case ValueStorage:
                        var property = reader.ReadArrayHeader() == 2 ? ReadText(ref reader) : null;
                        var rows = reader.ReadBytes()!.Value.ToArray();
                        valueStorage = new(property, BinaryPrimitives.ReadInt32LittleEndian(rows),
                            rows.Length == sizeof(int) ? null : BinaryPrimitives.ReadInt32LittleEndian(rows.AsSpan(sizeof(int))));
                        break;
                    case UnsignedArrayElement:
                        unsignedArrayElement = (UnsignedArrayElementKind)reader.ReadInt32();
                        break;
                }
            }
            if (!reader.End) throw new FormatException("trailing type data");
            var value = new TypeMetadata(role, flags, visibility, innerCaptured, representation, hierarchy, managedReference,
                companion, statics, richEnum, singleton, valueStorage, unsignedArrayElement);
            Validate(value);
            if (innerCaptured > physicalArity || managedReference is not null && managedReference.Slots.Length != physicalArity)
                throw new FormatException("type metadata does not match the physical generic frame");
            return value;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException
            or OverflowException or NotSupportedException or EndOfStreamException or MessagePackSerializationException)
        {
            throw new InvalidDataException("malformed [KotlinDotKtAbi] type payload: " + ex.Message, ex);
        }
    }

    private static void WriteHierarchy(ref MessagePackWriter writer, TypeHierarchyMetadata value)
    {
        writer.WriteMapHeader(value.PartCount);
        if (value.Base is { } parent) { writer.Write("base"); TypeNodeMessagePack.Write(ref writer, parent); }
        if (!value.Interfaces.IsDefaultOrEmpty) { writer.Write("interfaces"); WriteTypes(ref writer, value.Interfaces); }
        if (value.FirParents is { } parents)
        {
            writer.Write("firParents"); writer.WriteMapHeader(parents.Count);
            foreach (var (position, index) in parents) { writer.Write(position); writer.Write(index); }
        }
        if (!value.InterfaceRows.IsDefaultOrEmpty)
        {
            writer.Write("interfaceRows"); writer.WriteArrayHeader(value.InterfaceRows.Length);
            foreach (var row in value.InterfaceRows) writer.Write(row);
        }
        if (value.Bounds is { Count: > 0 } bounds)
        {
            writer.Write("bounds"); writer.WriteMapHeader(bounds.Count);
            foreach (var (index, constraint) in bounds) { WriteIndex(ref writer, index); WriteTypes(ref writer, constraint); }
        }
        if (value.Variances is { Count: > 0 } variances)
        {
            writer.Write("variances"); writer.WriteMapHeader(variances.Count);
            foreach (var (index, variance) in variances) { WriteIndex(ref writer, index); IrMessagePack.WriteString(ref writer, variance); }
        }
        if (value.NullableFrame is { } frame)
        {
            writer.Write(NullableRepresentationFrame.MetadataKey);
            DeclarationIdentityCodec.WriteFrame(ref writer, frame);
        }
    }

    private static TypeHierarchyMetadata ReadHierarchy(ref MessagePackReader reader, int physicalArity)
    {
        var count = reader.ReadMapHeader();
        if (count is < 1 or > 7) throw new FormatException("invalid hierarchy field count");
        TypeNode? parent = null;
        ImmutableArray<TypeNode> interfaces = default;
        ImmutableSortedDictionary<int, int>? firParents = null;
        ImmutableArray<int> rows = default;
        ImmutableSortedDictionary<int, ImmutableArray<TypeNode>>? bounds = null;
        ImmutableSortedDictionary<int, string>? variances = null;
        NullableRepresentationFrame? frame = null;
        for (var i = 0; i < count; i++)
            switch (IrMessagePack.ReadString(ref reader))
            {
                case "base" when parent is null: parent = TypeNodeMessagePack.Read(ref reader); break;
                case "interfaces" when interfaces.IsDefault: interfaces = ReadTypes(ref reader, allowEmpty: false); break;
                case "firParents" when firParents is null:
                    var links = ImmutableSortedDictionary.CreateBuilder<int, int>();
                    for (var n = reader.ReadMapHeader(); n > 0; --n) links.Add(reader.ReadInt32(), reader.ReadInt32());
                    firParents = links.ToImmutable();
                    break;
                case "interfaceRows" when rows.IsDefault:
                    var indices = ImmutableArray.CreateBuilder<int>(reader.ReadArrayHeader());
                    while (indices.Count < indices.Capacity) indices.Add(reader.ReadInt32());
                    rows = indices.MoveToImmutable();
                    break;
                case "bounds" when bounds is null:
                    bounds = ReadIndexed(ref reader, physicalArity,
                        static (ref MessagePackReader r) => ReadTypes(ref r, allowEmpty: true)); break;
                case "variances" when variances is null:
                    variances = ReadIndexed(ref reader, physicalArity, ReadText); break;
                case NullableRepresentationFrame.MetadataKey when frame is null:
                    frame = DeclarationIdentityCodec.ReadFrame(ref reader, physicalArity); break;
                default: throw new FormatException("unknown or duplicate hierarchy field");
            }
        var sourceArity = frame?.SourceArity ?? physicalArity;
        if (bounds?.Keys.Any(i => i >= sourceArity) == true || variances?.Keys.Any(i => i >= sourceArity) == true)
            throw new FormatException("hierarchy row index outside source frame");
        // The TypeDef owns the type variables. Synthetic closure hierarchies
        // can still carry method variables from a different binder.
        DeclarationIdentityCodec.CheckSignatureVariables(parent, arity: null, ownerArity: sourceArity);
        if (!interfaces.IsDefault)
            foreach (var edge in interfaces)
                DeclarationIdentityCodec.CheckSignatureVariables(edge, arity: null, ownerArity: sourceArity);
        if (bounds is not null)
            foreach (var vector in bounds.Values)
                foreach (var bound in vector)
                    DeclarationIdentityCodec.CheckSignatureVariables(bound, arity: null, ownerArity: sourceArity);
        return new(parent, interfaces, rows, bounds, variances, frame, firParents);
    }

    private delegate T ReadValue<T>(ref MessagePackReader reader);

    private static CompanionTypeMetadata ReadCompanion(ref MessagePackReader reader)
    {
        if (reader.ReadMapHeader() != 3) throw new FormatException("incomplete companion metadata");
        string? owner = null, name = null, visibility = null;
        for (var i = 0; i < 3; i++)
            switch (IrMessagePack.ReadString(ref reader))
            {
                case "owner" when owner is null: owner = ReadText(ref reader); break;
                case "name" when name is null: name = ReadText(ref reader); break;
                case "visibility" when visibility is null: visibility = ReadText(ref reader); break;
                default: throw new FormatException("unknown or duplicate companion field");
            }
        return new(owner!, name!, visibility!);
    }

    private static StaticTypeMetadata ReadStatics(ref MessagePackReader reader)
    {
        var owner = reader.ReadArrayHeader() == 2 ? ReadText(ref reader) : null;
        return new(BinaryPrimitives.ReadInt32LittleEndian(reader.ReadBytes()!.Value.ToArray()), owner);
    }

    private static ImmutableSortedDictionary<int, T> ReadIndexed<T>(ref MessagePackReader reader, int physicalArity, ReadValue<T> read)
    {
        var count = reader.ReadMapHeader();
        if (count < 1 || count > physicalArity) throw new FormatException("invalid hierarchy row count");
        var builder = ImmutableSortedDictionary.CreateBuilder<int, T>();
        for (var i = 0; i < count; i++)
        {
            var key = IrMessagePack.ReadString(ref reader);
            if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                index >= physicalArity || key != index.ToString(CultureInfo.InvariantCulture) || builder.ContainsKey(index))
                throw new FormatException("invalid or duplicate hierarchy row index");
            builder.Add(index, read(ref reader));
        }
        return builder.ToImmutable();
    }

    private static string ReadText(ref MessagePackReader reader) => IrMessagePack.ReadString(ref reader) is { Length: > 0 } value
        ? value : throw new FormatException("empty type metadata text");

    private static void WriteIndex(ref MessagePackWriter writer, int index) => writer.Write(index.ToString(CultureInfo.InvariantCulture));

    private static void WriteTypes(ref MessagePackWriter writer, ImmutableArray<TypeNode> types)
    {
        writer.WriteArrayHeader(types.Length);
        foreach (var type in types) TypeNodeMessagePack.Write(ref writer, type);
    }

    private static ImmutableArray<TypeNode> ReadTypes(ref MessagePackReader reader, bool allowEmpty)
    {
        var count = reader.ReadArrayHeader();
        if (!allowEmpty && count == 0 || count > reader.Sequence.Length - reader.Consumed)
            throw new FormatException("invalid hierarchy type vector length");
        var result = ImmutableArray.CreateBuilder<TypeNode>(count);
        for (var i = 0; i < count; i++) result.Add(TypeNodeMessagePack.Read(ref reader));
        return result.MoveToImmutable();
    }

    private static ManagedReferenceTypeMetadata ReadManagedReference(ref MessagePackReader reader)
    {
        if (reader.ReadArrayHeader() != 3) throw new FormatException("invalid managed-reference contract");
        var owner = IrMessagePack.ReadString(ref reader);
        var slots = DeclarationIdentityCodec.ReadIndices(ref reader);
        var rows = reader.ReadBytes()!.Value.ToArray();
        return new(owner, rows.Length == 2 * sizeof(int) ? null : BinaryPrimitives.ReadInt32LittleEndian(rows.AsSpan(2 * sizeof(int))), ImmutableArray.CreateRange(slots),
            BinaryPrimitives.ReadInt32LittleEndian(rows), BinaryPrimitives.ReadInt32LittleEndian(rows.AsSpan(sizeof(int))));
    }

    private static void Validate(TypeMetadata value)
    {
        if (value.IsEmpty || value.Role is < KotlinTypeRole.None or > KotlinTypeRole.FileFacade ||
            (value.Flags & ~SupportedFlags) != 0 || value.InnerCaptured is < 0)
            throw new FormatException("invalid type facts");
        if (value.Visibility is not (null or "private" or "protected" or "internal" or "public" or "protectedInternal"))
            throw new FormatException("invalid type visibility");
        if (value.Companion is { } companion)
        {
            static bool Segment(string name) => !string.IsNullOrEmpty(name) &&
                name.IndexOfAny(ForbiddenCompanionNameCharacters) < 0 && !name.Any(char.IsControl);
            if (string.IsNullOrEmpty(companion.Owner) || !companion.Owner.Split('.').All(Segment) || !Segment(companion.Name))
                throw new FormatException("invalid semantic owner/name in companion metadata");
            if (value.Visibility is not null || companion.Visibility is not ("private" or "protected" or "internal" or "public" or "protectedInternal"))
                throw new FormatException("invalid companion visibility");
        }
        if (value.Hierarchy is { } hierarchy && (hierarchy.PartCount == 0 || hierarchy.NullableFrame is { RequiresMetadata: false } ||
            hierarchy.Bounds?.Any(pair => pair.Key < 0 || pair.Value.IsDefault) == true ||
            hierarchy.Variances?.Any(pair => pair.Key < 0 || pair.Value is not ("in" or "out")) == true))
            throw new FormatException("invalid type hierarchy");
        if (value.ManagedReference is { } reference &&
            (string.IsNullOrEmpty(reference.Owner) ||
             reference.Slots.IsDefaultOrEmpty || reference.Slots.Any(slot => slot < 0) || reference.Slots.Distinct().Count() != reference.Slots.Length))
            throw new FormatException("invalid managed-reference contract");
        if (value.UnsignedArrayElement is { } element &&
            (value.ValueStorage?.GetterToken is null || !value.HasFlag(KotlinTypeFlags.Value) ||
             element is < UnsignedArrayElementKind.UByte or > UnsignedArrayElementKind.ULong))
            throw new FormatException("invalid unsigned-array view contract");
    }
}
