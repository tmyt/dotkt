using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using MessagePack;

/// <summary>The transport of a single BIR input. Deflate uses raw RFC 1951 streams.</summary>
public enum BirFormat { Json, JsonDeflate, MessagePack, MessagePackDeflate }

/// <summary>A logical module input. Name is for diagnostics and output naming, never codec selection.</summary>
public readonly record struct BirBuffer(string Name, ReadOnlyMemory<byte> Content, BirFormat Format)
{
    /// <summary>Read a BIR file, using the same suffix and frame rules as the CLI.</summary>
    public static BirBuffer Read(string input)
    {
        var path = Path.GetFullPath(input);
        if (path.EndsWith(".bir.msgpack", StringComparison.Ordinal))
        {
            var content = File.ReadAllBytes(path);
            try { return new BirBuffer(path, content, BirFileCodec.MessagePackFormat(content)); }
            catch (FormatException ex) { throw new InvalidDataException($"Invalid BIR MessagePack frame: {path}", ex); }
        }
        if (path.EndsWith(".bir.json.deflate", StringComparison.Ordinal))
            return new BirBuffer(path, File.ReadAllBytes(path), BirFormat.JsonDeflate);
        if (path.EndsWith(".json", StringComparison.Ordinal))
            return new BirBuffer(path, File.ReadAllBytes(path), BirFormat.Json);
        throw new NotSupportedException($"unknown BIR input format: {path}");
    }
}

// Explicit artifact and codec framing. Input construction always owns typed BIR;
// neither transport reconstructs semantics or reparses a serialized IR graph.
static partial class BirFileCodec
{
    static ReadOnlySpan<byte> Header => "DOTKT\0BIR\0MSGPACK\0"u8;
    static ReadOnlySpan<byte> DeflateHeader => "DOTKT\0BIR\0MSGPACK+DEFLATE\0"u8;

    internal static BirFormat MessagePackFormat(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith(Header)) return BirFormat.MessagePack;
        if (content.StartsWith(DeflateHeader)) return BirFormat.MessagePackDeflate;
        throw new FormatException();
    }

    internal static BirFileDeclaration Decode(BirBuffer input, bool inlineOrigins = false)
    {
        var content = input.Content;
        switch (input.Format)
        {
            case BirFormat.Json:
                return BirGraphJson.ReadFile(content.Span);
            case BirFormat.JsonDeflate:
                using (var source = OpenBuffer(content))
                using (var stream = new DeflateStream(source, CompressionMode.Decompress))
                using (var json = new MemoryStream())
                {
                    stream.CopyTo(json);
                    return BirGraphJson.ReadFile(json.GetBuffer().AsSpan(0, (int)json.Length));
                }
            case BirFormat.MessagePack:
                return Decode(content, inlineOrigins ? input.Name : null);
            case BirFormat.MessagePackDeflate:
                using (var source = OpenBuffer(content))
                    return DecodePayload(IrMessagePack.ReadFile(source, DeflateHeader), inlineOrigins ? input.Name : null);
            default:
                throw new ArgumentOutOfRangeException(nameof(input.Format));
        }
    }

    static MemoryStream OpenBuffer(ReadOnlyMemory<byte> content) =>
        MemoryMarshal.TryGetArray(content, out var segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(content.ToArray(), writable: false);

    internal static byte[] Encode(BirFileDeclaration file)
    {
        var buffer = new ArrayBufferWriter<byte>();
        Header.CopyTo(buffer.GetSpan(Header.Length));
        buffer.Advance(Header.Length);
        var writer = new MessagePackWriter(buffer);
        FileBirMessagePack.Plain.Write(ref writer, file);
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    // Counterpart of Encode for an uncompressed in-memory frame.
    internal static BirFileDeclaration Decode(ReadOnlyMemory<byte> content, string hostedInputName = null)
    {
        if (!content.Span.StartsWith(Header)) throw new FormatException();
        return DecodePayload(content[Header.Length..], hostedInputName);
    }

    static BirFileDeclaration DecodePayload(ReadOnlyMemory<byte> payload, string hostedInputName)
    {
        var reader = new MessagePackReader(payload);
        var file = FileBirMessagePack.Plain.Read(ref reader, hostedInputName);
        if (!reader.End) throw new FormatException();
        return file;
    }
}
