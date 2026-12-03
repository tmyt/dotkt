#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MessagePack;

namespace DotKt.Bir;

internal enum MemberMetadataTarget { Method, Constructor, Field }

[Flags]
internal enum MemberFlags
{
    None = 0, Infix = 1, Operator = 2, Suspend = 4, LowPriority = 8,
    FacadeOpen = 16, FacadeAbstract = 32, InheritedPublicDeclaration = 64,
}

// Presence is an explicit association even without a distinct name or a target ID.
internal sealed record MemberOrigin(string? SourceDeclaration = null, string? Name = null, bool UseOwnName = false)
{
    internal string ResolveName(string physicalName, DeclarationIdentityMetadata? identity) =>
        UseOwnName ? identity?.DistinctName ?? throw new FormatException("origin has no own declaration name")
            : Name ?? physicalName;
}

internal abstract record MemberSuspendResult
{
    internal sealed record Literal(TypeNode Type) : MemberSuspendResult;
    internal sealed record SourceReturn : MemberSuspendResult;

    internal TypeNode Resolve(DeclarationIdentityMetadata? identity) => this switch
    {
        Literal literal => literal.Type,
        SourceReturn => identity?.Signature?.ReturnType
            ?? throw new FormatException("suspend result has no own declaration signature"),
        _ => throw new InvalidOperationException("unknown suspend result reference"),
    };
}

internal sealed record MemberMetadata(
    MemberFlags Flags = MemberFlags.None,
    string? Visibility = null,
    MemberOrigin? Origin = null,
    IReadOnlyDictionary<int, TypeNode[]>? Bounds = null,
    MemberSuspendResult? SuspendResult = null)
{
    internal bool IsEmpty => Flags == MemberFlags.None && Visibility is null && Origin is null &&
        Bounds is null && SuspendResult is null;
}

internal static class MemberMetadataCodec
{
    internal const string AttributeName = "DotKt.Runtime.CompilerServices.KotlinMemberMetadataAttribute";
    private const int Flags = 0, Visibility = 1, Origin = 2, Bounds = 3, SuspendResult = 4;
    private const MemberFlags SupportedFlags = MemberFlags.Infix | MemberFlags.Operator | MemberFlags.Suspend |
        MemberFlags.LowPriority | MemberFlags.FacadeOpen | MemberFlags.FacadeAbstract | MemberFlags.InheritedPublicDeclaration;

    internal static byte[] Encode(MemberMetadata value, MemberMetadataTarget target, int sourceArity = 0)
    {
        Validate(value, target, sourceArity);
        return BirCarrier.EncodeMetadata(value, Write);
    }

    internal static MemberMetadata Decode(string codec, byte[] content, MemberMetadataTarget target, int sourceArity = 0)
    {
        try
        {
            var reader = new MessagePackReader(BirCarrier.LogicalMessagePack(codec, content));
            var count = reader.ReadMapHeader();
            if (count is < 1 or > 5) throw new FormatException("invalid field count");
            var seen = 0;
            var flags = MemberFlags.None;
            string? visibility = null;
            MemberOrigin? origin = null;
            Dictionary<int, TypeNode[]>? bounds = null;
            MemberSuspendResult? suspendResult = null;
            for (var i = 0; i < count; i++)
            {
                var key = reader.ReadInt32();
                if (key is < 0 or > 4 || (seen & (1 << key)) != 0)
                    throw new FormatException("unknown or duplicate field");
                seen |= 1 << key;
                switch (key)
                {
                    case Flags: flags = ReadFlags(ref reader); break;
                    case Visibility: visibility = IrMessagePack.ReadString(ref reader); break;
                    case Origin: origin = ReadOrigin(ref reader); break;
                    case Bounds: bounds = ReadBounds(ref reader, sourceArity); break;
                    case SuspendResult: suspendResult = ReadSuspendResult(ref reader); break;
                }
            }
            if (!reader.End) throw new FormatException("trailing member data");
            var value = new MemberMetadata(flags, visibility, origin, bounds, suspendResult);
            Validate(value, target, sourceArity);
            return value;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException
            or OverflowException or NotSupportedException or EndOfStreamException or MessagePackSerializationException)
        {
            throw new InvalidDataException("malformed [KotlinMemberMetadata] payload: " + ex.Message, ex);
        }
    }

    private static void Validate(MemberMetadata value, MemberMetadataTarget target, int sourceArity)
    {
        if (value.IsEmpty || sourceArity < 0 || (value.Flags & ~SupportedFlags) != 0)
            throw new FormatException("invalid member facts");
        if ((value.Flags & MemberFlags.Suspend) != 0 && value.SuspendResult is null)
            throw new FormatException("suspend member has no logical result");
        if (value.Visibility is not (null or "private" or "protected" or "internal" or "public"))
            throw new FormatException("invalid member visibility");
        if (target != MemberMetadataTarget.Method &&
            (value.Flags != MemberFlags.None || value.Origin is not null || value.Bounds is not null || value.SuspendResult is not null))
            throw new FormatException("method facts on a field or constructor");
        if (value.Origin is { } origin &&
            (origin.Name is { Length: 0 } || origin.SourceDeclaration is { Length: 0 } ||
                (origin.UseOwnName && origin.Name is not null)))
            throw new FormatException("invalid source origin");
        if (value.Bounds is { } bounds && (bounds.Count == 0 || bounds.Keys.Any(key => (uint)key >= (uint)sourceArity)))
            throw new FormatException("invalid method bound indices");
    }

    private static void Write(ref MessagePackWriter writer, MemberMetadata value)
    {
        writer.WriteMapHeader((value.Flags != MemberFlags.None ? 1 : 0) + (value.Visibility is null ? 0 : 1)
            + (value.Origin is null ? 0 : 1) + (value.Bounds is null ? 0 : 1) + (value.SuspendResult is null ? 0 : 1));
        if (value.Flags != MemberFlags.None) { writer.Write(Flags); writer.Write((int)value.Flags); }
        if (value.Visibility is { } visibility) { writer.Write(Visibility); IrMessagePack.WriteString(ref writer, visibility); }
        if (value.Origin is { } origin)
        {
            writer.Write(Origin);
            writer.WriteMapHeader((origin.SourceDeclaration is null ? 0 : 1) + (origin.Name is null ? 0 : 1)
                + (origin.UseOwnName ? 1 : 0));
            if (origin.SourceDeclaration is { } id) { writer.Write("sourceDeclaration"); DeclarationIdentityCodec.WriteId(ref writer, id); }
            if (origin.Name is { } name) { writer.Write("name"); IrMessagePack.WriteString(ref writer, name); }
            if (origin.UseOwnName) { writer.Write("useOwnName"); writer.Write(true); }
        }
        if (value.Bounds is { } bounds)
        {
            writer.Write(Bounds);
            writer.WriteMapHeader(bounds.Count);
            foreach (var (index, types) in bounds.OrderBy(pair => pair.Key))
            {
                writer.Write(index.ToString(CultureInfo.InvariantCulture));
                writer.WriteArrayHeader(types.Length);
                foreach (var type in types) TypeNodeMessagePack.Write(ref writer, type);
            }
        }
        if (value.SuspendResult is { } suspend)
        {
            writer.Write(SuspendResult);
            if (suspend is MemberSuspendResult.Literal literal) TypeNodeMessagePack.Write(ref writer, literal.Type);
            else if (suspend is MemberSuspendResult.SourceReturn) writer.Write(0);
            else throw new FormatException("invalid suspend result");
        }
    }

    private static MemberFlags ReadFlags(ref MessagePackReader reader)
    {
        var flags = (MemberFlags)reader.ReadInt32();
        return flags != MemberFlags.None && (flags & ~SupportedFlags) == 0
            ? flags : throw new FormatException("invalid member flags");
    }

    private static MemberOrigin ReadOrigin(ref MessagePackReader reader)
    {
        var count = reader.ReadMapHeader();
        if (count > 2) throw new FormatException("invalid origin field count");
        string? id = null, name = null;
        var useOwnName = false;
        for (var i = 0; i < count; i++)
            switch (IrMessagePack.ReadString(ref reader))
            {
                case "sourceDeclaration" when id is null: id = DeclarationIdentityCodec.ReadId(ref reader); break;
                case "name" when name is null && !useOwnName: name = IrMessagePack.ReadString(ref reader); break;
                case "useOwnName" when name is null && !useOwnName && reader.ReadBoolean(): useOwnName = true; break;
                default: throw new FormatException("unknown, contradictory or duplicate origin field");
            }
        return new(id, name, useOwnName);
    }

    private static Dictionary<int, TypeNode[]> ReadBounds(ref MessagePackReader reader, int sourceArity)
    {
        var count = reader.ReadMapHeader();
        if (count < 1 || count > sourceArity) throw new FormatException("invalid method bound count");
        var bounds = new Dictionary<int, TypeNode[]>();
        for (var i = 0; i < count; i++)
        {
            var key = IrMessagePack.ReadString(ref reader);
            if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                index.ToString(CultureInfo.InvariantCulture) != key || (uint)index >= (uint)sourceArity || bounds.ContainsKey(index))
                throw new FormatException("invalid or duplicate method bound index");
            var size = reader.ReadArrayHeader();
            if (size > reader.Sequence.Length - reader.Consumed) throw new FormatException("invalid method bound length");
            var types = new TypeNode[size];
            for (var j = 0; j < types.Length; j++) types[j] = TypeNodeMessagePack.Read(ref reader);
            bounds.Add(index, types);
        }
        return bounds;
    }

    private static MemberSuspendResult ReadSuspendResult(ref MessagePackReader reader)
    {
        if (reader.NextMessagePackType != MessagePackType.Integer)
            return new MemberSuspendResult.Literal(TypeNodeMessagePack.Read(ref reader));
        return reader.ReadInt32() == 0 ? new MemberSuspendResult.SourceReturn() :
            throw new FormatException("invalid suspend result reference");
    }
}
