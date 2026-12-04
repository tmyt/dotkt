#nullable enable
using System;
using System.IO;
using System.Reflection.Metadata;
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
    int? InnerCaptured = null)
{
    internal bool IsEmpty => Role == KotlinTypeRole.None && Flags == KotlinTypeFlags.None &&
        Visibility is null && InnerCaptured is null;
    internal bool HasFlag(KotlinTypeFlags flag) => (Flags & flag) != 0;
}

internal static class TypeMetadataCodec
{
    internal const string AttributeName = "DotKt.Runtime.CompilerServices.KotlinTypeMetadataAttribute";
    internal const HandleKind Target = HandleKind.TypeDefinition;
    private const int Role = 0, Flags = 1, Visibility = 2, InnerCaptured = 3;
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
            (value.InnerCaptured.HasValue ? 1 : 0));
        if (value.Role != KotlinTypeRole.None) { writer.Write(Role); writer.Write((int)value.Role); }
        if (value.Flags != KotlinTypeFlags.None) { writer.Write(Flags); writer.Write((int)value.Flags); }
        if (value.Visibility is { } visibility) { writer.Write(Visibility); IrMessagePack.WriteString(ref writer, visibility); }
        if (value.InnerCaptured is int width) { writer.Write(InnerCaptured); writer.Write(width); }
    }

    internal static TypeMetadata Decode(string codec, byte[] content)
    {
        try
        {
            var reader = new MessagePackReader(BirCarrier.LogicalMessagePack(codec, content));
            var count = reader.ReadMapHeader();
            if (count < 1 || count > InnerCaptured + 1) throw new FormatException("invalid field count");
            var role = KotlinTypeRole.None;
            var flags = KotlinTypeFlags.None;
            string? visibility = null;
            int? innerCaptured = null;
            var seen = 0;
            for (var i = 0; i < count; i++)
            {
                var key = reader.ReadInt32();
                if (key is < Role or > InnerCaptured || (seen & (1 << key)) != 0)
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
                }
            }
            if (!reader.End) throw new FormatException("trailing type data");
            var value = new TypeMetadata(role, flags, visibility, innerCaptured);
            Validate(value);
            return value;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException
            or OverflowException or NotSupportedException or EndOfStreamException or MessagePackSerializationException)
        {
            throw new InvalidDataException("malformed [KotlinTypeMetadata] payload: " + ex.Message, ex);
        }
    }

    private static void Validate(TypeMetadata value)
    {
        if (value.IsEmpty || value.Role is < KotlinTypeRole.None or > KotlinTypeRole.FileFacade ||
            (value.Flags & ~SupportedFlags) != 0 || value.InnerCaptured is < 0)
            throw new FormatException("invalid type facts");
        if (value.Visibility is not (null or "private" or "protected" or "internal" or "public" or "protectedInternal"))
            throw new FormatException("invalid type visibility");
    }
}
