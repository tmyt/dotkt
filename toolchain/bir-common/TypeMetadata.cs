#nullable enable
using System;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using MessagePack;

namespace DotKt.Bir;

internal enum KotlinTypeRole { None = 0, Authored = 1, Implementation = 2, FileFacade = 3 }

[Flags]
internal enum KotlinTypeFlags
{
    None = 0, Data = 1, Object = 2, Sealed = 4, Value = 8,
    FunInterface = 16, ConstructedDispatch = 32,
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
    ImmutableArray<RichEnumEntryMetadata> RichEntries = default,
    string? SingletonFieldId = null,
    ValueStorageMetadata? ValueStorage = null)
{
    internal bool IsEmpty => Role == KotlinTypeRole.None && Flags == KotlinTypeFlags.None &&
        Visibility is null && InnerCaptured is null && Representation is null && Hierarchy is null &&
        ManagedReference is null && Companion is null && Statics is null && RichEntries.IsDefault
        && SingletonFieldId is null && ValueStorage is null;
    internal bool HasFlag(KotlinTypeFlags flag) => (Flags & flag) != 0;
}

internal sealed record TypeHierarchyMetadata(
    TypeNode? Base = null,
    ImmutableArray<TypeNode> Interfaces = default,
    ImmutableSortedDictionary<string, string>? InterfaceAliasTargets = null,
    ImmutableSortedDictionary<int, ImmutableArray<TypeNode>>? Bounds = null,
    ImmutableSortedDictionary<int, string>? Variances = null,
    NullableRepresentationFrame? NullableFrame = null)
{
    internal TypeHierarchyMetadata RewriteTypes(Func<TypeNode, TypeNode> rewrite) => this with {
        Base = Base is { } parent ? rewrite(parent) : null,
        Interfaces = Interfaces.IsDefault ? default : Interfaces.Select(rewrite).ToImmutableArray(),
        Bounds = Bounds?.ToImmutableSortedDictionary(pair => pair.Key,
            pair => pair.Value.Select(rewrite).ToImmutableArray()),
    };

    // A bound row with no entries is significant even when the other facts are absent.
    internal int PartCount => (Base is null ? 0 : 1) + (Interfaces.IsDefaultOrEmpty ? 0 : 1) +
        (InterfaceAliasTargets is { Count: > 0 } ? 1 : 0) + (Bounds is { Count: > 0 } ? 1 : 0) +
        (Variances is { Count: > 0 } ? 1 : 0) + (NullableFrame is null ? 0 : 1);
}

// Parameter i of the physical interface uses slot Slots[i] of the semantic owner.
// Synthetic contracts need not correspond to a source declaration ID.
internal sealed record ManagedReferenceTypeMetadata(string Owner, string? Declaration, ImmutableArray<int> Slots,
    string SlotId, string InvokerId);
internal sealed record CompanionTypeMetadata(string Owner, string Name, string Visibility);
internal sealed record StaticTypeMetadata(string Owner, ImmutableArray<string> ProtectedNested = default);
internal sealed record ValueStorageMetadata(string Property, string FieldId, string? GetterId);
internal sealed record RichEnumEntryMetadata(string Name, string? Field = null)
{
    internal string PhysicalField => Field ?? Name;
}

internal static class TypeMetadataCodec
{
    internal const string AttributeName = "DotKt.Runtime.CompilerServices.KotlinTypeMetadataAttribute";
    private const int Role = 0, Flags = 1, Visibility = 2, InnerCaptured = 3, Representation = 4, Hierarchy = 5;
    private const int Companion = 6, Statics = 7, ManagedReference = 8, RichEntries = 9;
    private const int SingletonField = 10, ValueStorage = 11;
    private static readonly char[] ForbiddenCompanionNameCharacters = ['.', '/', '\\', '<', '>', ':', '[', ']', '$'];
    private const KotlinTypeFlags SupportedFlags = KotlinTypeFlags.Data | KotlinTypeFlags.Object |
        KotlinTypeFlags.Sealed | KotlinTypeFlags.Value | KotlinTypeFlags.FunInterface | KotlinTypeFlags.ConstructedDispatch;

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
            (value.RichEntries.IsDefault ? 0 : 1) + (value.SingletonFieldId is null ? 0 : 1)
            + (value.ValueStorage is null ? 0 : 1));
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
            writer.Write(Statics); writer.WriteMapHeader(statics.ProtectedNested.IsDefaultOrEmpty ? 1 : 2);
            writer.Write("owner"); IrMessagePack.WriteString(ref writer, statics.Owner);
            if (!statics.ProtectedNested.IsDefaultOrEmpty)
            {
                writer.Write("protectedNested"); writer.WriteArrayHeader(statics.ProtectedNested.Length);
                foreach (var name in statics.ProtectedNested) IrMessagePack.WriteString(ref writer, name);
            }
        }
        if (value.ManagedReference is { } reference)
        {
            writer.Write(ManagedReference);
            writer.WriteMapHeader(reference.Declaration is null ? 4 : 5);
            writer.Write("owner"); IrMessagePack.WriteString(ref writer, reference.Owner);
            if (reference.Declaration is { } id) { writer.Write("declaration"); DeclarationIdentityCodec.WriteId(ref writer, id); }
            writer.Write("slots"); DeclarationIdentityCodec.WriteIndices(ref writer, reference.Slots);
            writer.Write("slotId"); DeclarationIdentityCodec.WriteId(ref writer, reference.SlotId);
            writer.Write("invokerId"); DeclarationIdentityCodec.WriteId(ref writer, reference.InvokerId);
        }
        if (!value.RichEntries.IsDefault)
        {
            writer.Write(RichEntries); writer.WriteArrayHeader(value.RichEntries.Length);
            foreach (var entry in value.RichEntries)
            {
                writer.WriteMapHeader(entry.Field is null ? 1 : 2);
                writer.Write("name"); IrMessagePack.WriteString(ref writer, entry.Name);
                if (entry.Field is { } field) { writer.Write("field"); IrMessagePack.WriteString(ref writer, field); }
            }
        }
        if (value.SingletonFieldId is { } singleton)
        {
            writer.Write(SingletonField);
            DeclarationIdentityCodec.WriteId(ref writer, singleton);
        }
        if (value.ValueStorage is { } storage)
        {
            writer.Write(ValueStorage);
            writer.WriteArrayHeader(storage.GetterId is null ? 3 : 4);
            IrMessagePack.WriteString(ref writer, storage.Property);
            DeclarationIdentityCodec.WriteId(ref writer, storage.FieldId);
            // Field storage and an accessor with a missing selection are not
            // the same state. The producer explicitly chooses the storage role.
            writer.Write(storage.GetterId is not null);
            if (storage.GetterId is { } getter) DeclarationIdentityCodec.WriteId(ref writer, getter);
        }
    }

    internal static TypeMetadata Decode(string codec, byte[] content, int physicalArity)
    {
        try
        {
            var reader = new MessagePackReader(BirCarrier.LogicalMessagePack(codec, content));
            var count = reader.ReadMapHeader();
            if (count is < 1 or > ValueStorage + 1) throw new FormatException("invalid field count");
            var role = KotlinTypeRole.None;
            var flags = KotlinTypeFlags.None;
            string? visibility = null;
            int? innerCaptured = null;
            TypeNode? representation = null;
            TypeHierarchyMetadata? hierarchy = null;
            ManagedReferenceTypeMetadata? managedReference = null;
            CompanionTypeMetadata? companion = null;
            StaticTypeMetadata? statics = null;
            ImmutableArray<RichEnumEntryMetadata> richEntries = default;
            string? singleton = null;
            ValueStorageMetadata? valueStorage = null;
            var seen = 0;
            for (var i = 0; i < count; i++)
            {
                var key = reader.ReadInt32();
                if (key is < Role or > ValueStorage || (seen & (1 << key)) != 0)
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
                    case RichEntries: richEntries = ReadRichEntries(ref reader); break;
                    case SingletonField: singleton = DeclarationIdentityCodec.ReadId(ref reader); break;
                    case ValueStorage:
                        var width = reader.ReadArrayHeader();
                        if (width is not (3 or 4)) throw new FormatException("invalid value-class storage shape");
                        var property = IrMessagePack.ReadString(ref reader);
                        var fieldId = DeclarationIdentityCodec.ReadId(ref reader);
                        var hasGetter = reader.ReadBoolean();
                        if (hasGetter != (width == 4)) throw new FormatException("value-class storage disagrees with its accessor role");
                        valueStorage = new(property, fieldId, hasGetter ? DeclarationIdentityCodec.ReadId(ref reader) : null);
                        break;
                }
            }
            if (!reader.End) throw new FormatException("trailing type data");
            var value = new TypeMetadata(role, flags, visibility, innerCaptured, representation, hierarchy, managedReference,
                companion, statics, richEntries, singleton, valueStorage);
            Validate(value);
            if (innerCaptured > physicalArity || managedReference is not null && managedReference.Slots.Length != physicalArity)
                throw new FormatException("type metadata does not match the physical generic frame");
            return value;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException
            or OverflowException or NotSupportedException or EndOfStreamException or MessagePackSerializationException)
        {
            throw new InvalidDataException("malformed [KotlinTypeMetadata] payload: " + ex.Message, ex);
        }
    }

    private static void WriteHierarchy(ref MessagePackWriter writer, TypeHierarchyMetadata value)
    {
        writer.WriteMapHeader(value.PartCount);
        if (value.Base is { } parent) { writer.Write("base"); TypeNodeMessagePack.Write(ref writer, parent); }
        if (!value.Interfaces.IsDefaultOrEmpty) { writer.Write("interfaces"); WriteTypes(ref writer, value.Interfaces); }
        if (value.InterfaceAliasTargets is { Count: > 0 } aliases)
        {
            writer.Write("interfaceAliasTargets"); writer.WriteMapHeader(aliases.Count);
            foreach (var (source, target) in aliases) { IrMessagePack.WriteString(ref writer, source); IrMessagePack.WriteString(ref writer, target); }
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
        if (count is < 1 or > 6) throw new FormatException("invalid hierarchy field count");
        TypeNode? parent = null;
        ImmutableArray<TypeNode> interfaces = default;
        ImmutableSortedDictionary<string, string>? aliases = null;
        ImmutableSortedDictionary<int, ImmutableArray<TypeNode>>? bounds = null;
        ImmutableSortedDictionary<int, string>? variances = null;
        NullableRepresentationFrame? frame = null;
        for (var i = 0; i < count; i++)
            switch (IrMessagePack.ReadString(ref reader))
            {
                case "base" when parent is null: parent = TypeNodeMessagePack.Read(ref reader); break;
                case "interfaces" when interfaces.IsDefault: interfaces = ReadTypes(ref reader, allowEmpty: false); break;
                case "interfaceAliasTargets" when aliases is null:
                    var items = reader.ReadMapHeader();
                    if (items < 1 || items > (reader.Sequence.Length - reader.Consumed) / 2)
                        throw new FormatException("invalid interface alias count");
                    var builder = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
                    for (var j = 0; j < items; j++)
                        if (!builder.TryAdd(ReadText(ref reader), ReadText(ref reader)))
                            throw new FormatException("duplicate interface alias target");
                    aliases = builder.ToImmutable();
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
        return new(parent, interfaces, aliases, bounds, variances, frame);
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
        var count = reader.ReadMapHeader();
        if (count is < 1 or > 2) throw new FormatException("invalid static placement field count");
        string? owner = null;
        ImmutableArray<string> nested = default;
        for (var i = 0; i < count; i++)
            switch (IrMessagePack.ReadString(ref reader))
            {
                case "owner" when owner is null: owner = ReadText(ref reader); break;
                case "protectedNested" when nested.IsDefault:
                    var size = reader.ReadArrayHeader();
                    if (size < 1 || size > reader.Sequence.Length - reader.Consumed)
                        throw new FormatException("invalid protected nested vector length");
                    var items = ImmutableArray.CreateBuilder<string>(size);
                    for (var j = 0; j < size; j++) items.Add(ReadText(ref reader));
                    nested = items.MoveToImmutable();
                    break;
                default: throw new FormatException("unknown or duplicate static placement field");
            }
        if (owner is null) throw new FormatException("missing static placement owner");
        return new(owner, nested);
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

    private static ImmutableArray<RichEnumEntryMetadata> ReadRichEntries(ref MessagePackReader reader)
    {
        var count = reader.ReadArrayHeader();
        if (count > (reader.Sequence.Length - reader.Consumed) / 3)
            throw new FormatException("invalid rich enum entry count");
        var entries = ImmutableArray.CreateBuilder<RichEnumEntryMetadata>(count);
        for (var i = 0; i < count; i++)
        {
            var fields = reader.ReadMapHeader();
            if (fields is < 1 or > 2) throw new FormatException("invalid rich enum entry field count");
            string? name = null, field = null;
            for (var j = 0; j < fields; j++)
                switch (IrMessagePack.ReadString(ref reader))
                {
                    case "name" when name is null: name = ReadText(ref reader); break;
                    case "field" when field is null: field = ReadText(ref reader); break;
                    default: throw new FormatException("unknown or duplicate rich enum entry field");
                }
            entries.Add(new(name ?? throw new FormatException("missing rich enum entry name"), field));
        }
        return entries.MoveToImmutable();
    }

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
        var count = reader.ReadMapHeader();
        if (count is < 4 or > 5) throw new FormatException("invalid managed-reference contract field count");
        string? owner = null, declaration = null, slot = null, invoker = null;
        int[]? slots = null;
        for (var i = 0; i < count; i++)
            switch (IrMessagePack.ReadString(ref reader))
            {
                case "owner" when owner is null: owner = IrMessagePack.ReadString(ref reader); break;
                case "declaration" when declaration is null: declaration = DeclarationIdentityCodec.ReadId(ref reader); break;
                case "slots" when slots is null: slots = DeclarationIdentityCodec.ReadIndices(ref reader); break;
                case "slotId" when slot is null: slot = DeclarationIdentityCodec.ReadId(ref reader); break;
                case "invokerId" when invoker is null: invoker = DeclarationIdentityCodec.ReadId(ref reader); break;
                default: throw new FormatException("unknown or duplicate managed-reference contract field");
            }
        if (owner is null || slots is null || slot is null || invoker is null)
            throw new FormatException("incomplete managed-reference contract");
        return new(owner, declaration, ImmutableArray.CreateRange(slots), slot, invoker);
    }

    private static void Validate(TypeMetadata value)
    {
        if (value.IsEmpty || value.Role is < KotlinTypeRole.None or > KotlinTypeRole.FileFacade ||
            (value.Flags & ~SupportedFlags) != 0 || value.InnerCaptured is < 0)
            throw new FormatException("invalid type facts");
        if (value.Visibility is not (null or "private" or "protected" or "internal" or "public" or "protectedInternal"))
            throw new FormatException("invalid type visibility");
        if (value.ValueStorage is { } storage && (!value.HasFlag(KotlinTypeFlags.Value)
            || string.IsNullOrEmpty(storage.Property) || string.IsNullOrEmpty(storage.FieldId)
            || storage.GetterId is "" || storage.GetterId == storage.FieldId))
            throw new FormatException("invalid value-class storage");
        if (value.Companion is { } companion)
        {
            static bool Segment(string name) => !string.IsNullOrEmpty(name) &&
                name.IndexOfAny(ForbiddenCompanionNameCharacters) < 0 && !name.Any(char.IsControl);
            if (string.IsNullOrEmpty(companion.Owner) || !companion.Owner.Split('.').All(Segment) || !Segment(companion.Name))
                throw new FormatException("invalid semantic owner/name in companion metadata");
            if (value.Visibility is not null || companion.Visibility is not ("private" or "protected" or "internal" or "public" or "protectedInternal"))
                throw new FormatException("invalid companion visibility");
        }
        if (value.Statics is { } statics && (string.IsNullOrEmpty(statics.Owner) ||
            !statics.ProtectedNested.IsDefaultOrEmpty && (statics.ProtectedNested.Any(string.IsNullOrEmpty) ||
                statics.ProtectedNested.Distinct(StringComparer.Ordinal).Count() != statics.ProtectedNested.Length)))
            throw new FormatException("invalid static placement metadata");
        if (value.Hierarchy is { } hierarchy && (hierarchy.PartCount == 0 || hierarchy.NullableFrame is { RequiresMetadata: false } ||
            hierarchy.Bounds?.Any(pair => pair.Key < 0 || pair.Value.IsDefault) == true ||
            hierarchy.Variances?.Any(pair => pair.Key < 0 || pair.Value is not ("in" or "out")) == true ||
            hierarchy.InterfaceAliasTargets?.Any(pair => pair.Key.Length == 0 || string.IsNullOrEmpty(pair.Value)) == true))
            throw new FormatException("invalid type hierarchy");
        if (value.ManagedReference is { } reference &&
            (string.IsNullOrEmpty(reference.Owner) || string.IsNullOrEmpty(reference.SlotId) ||
             string.IsNullOrEmpty(reference.InvokerId) || reference.SlotId == reference.InvokerId || reference.Declaration is "" ||
             reference.Slots.IsDefaultOrEmpty || reference.Slots.Any(slot => slot < 0) || reference.Slots.Distinct().Count() != reference.Slots.Length))
            throw new FormatException("invalid managed-reference contract");
        if (!value.RichEntries.IsDefault && (value.RichEntries.Any(entry =>
                string.IsNullOrEmpty(entry.Name) || entry.Field is "" || entry.Field == entry.Name) ||
            value.RichEntries.Select(entry => entry.Name).Distinct(StringComparer.Ordinal).Count() != value.RichEntries.Length ||
            value.RichEntries.Select(entry => entry.PhysicalField).Distinct(StringComparer.Ordinal).Count() != value.RichEntries.Length))
            throw new FormatException("rich enum entries require unique names and fields; omit an identical field name");
    }
}
