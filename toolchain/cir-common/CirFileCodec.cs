#nullable enable
using System;
using System.Buffers;
using System.IO;
using DotKt.Bir;
using MessagePack;

namespace DotKt.Cir;

public enum CirFileFormat { Json, MessagePack }

public static class CirFileCodec
{
    // Explicit artifact kind and codec, not a compatibility or migration version.
    private static ReadOnlySpan<byte> Header => "DOTKT\0CIR\0MSGPACK\0"u8;
    private static ReadOnlySpan<byte> FileHeader => "DOTKT\0CIR\0MSGPACK+DEFLATE\0"u8;

    public static byte[] Encode(CirFileDeclaration file)
    {
        var buffer = new ArrayBufferWriter<byte>();
        Header.CopyTo(buffer.GetSpan(Header.Length));
        buffer.Advance(Header.Length);
        Pack(buffer, file);
        return buffer.WrittenSpan.ToArray();
    }

    private static void Pack(ArrayBufferWriter<byte> buffer, CirFileDeclaration file)
    {
        var writer = new MessagePackWriter(buffer);
        CirMessagePack.Write(ref writer, file);
        writer.Flush();
    }

    public static CirFileDeclaration Decode(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Span.StartsWith(Header)) return DecodePayload(bytes[Header.Length..]);
        using var input = new MemoryStream(bytes.ToArray());
        return DecodePayload(IrMessagePack.ReadFile(input, FileHeader));
    }

    private static CirFileDeclaration DecodePayload(ReadOnlyMemory<byte> payload)
    {
        var reader = new MessagePackReader(payload);
        var file = CirMessagePack.Read(ref reader);
        if (!reader.End) throw new FormatException();
        return file;
    }

    public static CirFileDeclaration Read(string path)
    {
        if (path.EndsWith(".cir.msgpack", StringComparison.Ordinal))
        {
            using var input = File.OpenRead(path);
            return DecodePayload(IrMessagePack.ReadFile(input, FileHeader));
        }
        if (path.EndsWith(".json", StringComparison.Ordinal)) return DeclarationJson.ReadFile(path);
        throw new FormatException();
    }

    public static void Write(string path, CirFileDeclaration file, CirFileFormat format)
    {
        switch (format)
        {
            case CirFileFormat.Json: File.WriteAllText(path, DeclarationJson.Write(file)); break;
            case CirFileFormat.MessagePack:
                var buffer = new ArrayBufferWriter<byte>();
                Pack(buffer, file);
                IrMessagePack.WriteFile(path, FileHeader, buffer.WrittenSpan);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(format));
        }
    }
}
