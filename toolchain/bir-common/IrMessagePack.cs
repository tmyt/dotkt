#nullable enable
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using MessagePack;

namespace DotKt.Bir;

// MessagePack strings are UTF-8. Kotlin/CLR strings are UTF-16 code units and may
// contain lone surrogates: extension 1 stores those strings as little-endian units.
// This is a transport representation, not a new logical IR value or compatibility path.
public static class IrMessagePack
{
    public const sbyte Utf16Extension = 1;

    // Intermediate files, unlike embedded attributes, always use fast raw DEFLATE.
    // The length lets the next stage inflate directly into its MessagePack input.
    internal static void WriteFile(string path, ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload)
    {
        using var output = File.Create(path);
        output.Write(header);
        Span<byte> size = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(size, payload.Length);
        output.Write(size);
        using var stream = new DeflateStream(output, CompressionLevel.Fastest);
        stream.Write(payload);
    }

    internal static byte[] ReadFile(Stream input, ReadOnlySpan<byte> header)
    {
        Span<byte> prefix = stackalloc byte[header.Length + sizeof(int)];
        input.ReadExactly(prefix);
        if (!prefix.StartsWith(header)) throw new FormatException();
        var payload = new byte[BinaryPrimitives.ReadInt32BigEndian(prefix[header.Length..])];
        using var stream = new DeflateStream(input, CompressionMode.Decompress);
        stream.ReadExactly(payload);
        if (stream.ReadByte() != -1) throw new FormatException();
        return payload;
    }

    // V1 frames both attributes and managed resources after linking their operands.
    internal static (byte Flag, byte[] Content) Frame(byte[] content, bool tryDeflate)
        => tryDeflate && TryDeflate(content) is { } smaller ? ((byte)1, smaller) : ((byte)0, content);

    static byte[]? TryDeflate(byte[] content)
    {
        if (content.Length < 128) return null;
        var compressed = Deflate(content);
        var saved = (long)content.Length - compressed.Length;
        return saved >= 32 && saved * 10 >= content.Length ? compressed : null;
    }

    internal static byte[] Deflate(byte[] content)
    {
        using var output = new MemoryStream();
        // DeflateStream writes RFC 1951, without a zlib or gzip wrapper. Quality
        // is an encoder policy, independent of the assembly profile.
        using (var stream = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
            stream.Write(content);
        return output.ToArray();
    }

    static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    public static void WriteString(ref MessagePackWriter writer, string value)
    {
        if (!LiteralText.RequiresCodeUnits(value)) { writer.Write(value); return; }
        var bytes = new byte[checked(value.Length * 2)];
        for (var i = 0; i < value.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), value[i]);
        writer.WriteExtensionFormat(new ExtensionResult(Utf16Extension, bytes));
    }

    public static string ReadString(ref MessagePackReader reader)
    {
        if (reader.NextMessagePackType == MessagePackType.String)
        {
            var text = reader.ReadStringSequence()!.Value;
            return text.IsSingleSegment ? StrictUtf8.GetString(text.FirstSpan) : StrictUtf8.GetString(text.ToArray());
        }
        var extension = reader.ReadExtensionFormat();
        if (extension.TypeCode != Utf16Extension || extension.Data.Length % 2 != 0) throw new FormatException();
        var bytes = extension.Data.ToArray();
        var units = new char[bytes.Length / 2];
        for (var i = 0; i < units.Length; i++) units[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2));
        return new string(units);
    }
}
