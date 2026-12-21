using System.Buffers;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using MessagePack;

// Explicit artifact and codec framing. Input construction always owns typed BIR;
// neither transport reconstructs semantics or reparses a serialized IR graph.
static partial class BirFileCodec
{
    static ReadOnlySpan<byte> Header => "DOTKT\0BIR\0MSGPACK\0"u8;
    static ReadOnlySpan<byte> FileHeader => "DOTKT\0BIR\0MSGPACK+DEFLATE\0"u8;

    internal static BirFileDeclaration Read(string path)
    {
        if (path.EndsWith(".bir.msgpack", StringComparison.Ordinal))
        {
            using var input = File.OpenRead(path);
            return DecodePayload(IrMessagePack.ReadFile(input, FileHeader));
        }
        if (path.EndsWith(".json", StringComparison.Ordinal)) return BirGraphJson.ReadFile(File.ReadAllBytes(path));
        throw new FormatException();
    }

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

    internal static BirFileDeclaration Decode(ReadOnlyMemory<byte> content)
    {
        if (content.Span.StartsWith(Header)) return DecodePayload(content[Header.Length..]);
        // Hosts can also pass the bytes of a kotc file to Bir2Cir.Lower.
        using var input = new MemoryStream(content.ToArray());
        return DecodePayload(IrMessagePack.ReadFile(input, FileHeader));
    }

    static BirFileDeclaration DecodePayload(ReadOnlyMemory<byte> payload)
    {
        var reader = new MessagePackReader(payload);
        var file = FileBirMessagePack.Plain.Read(ref reader);
        if (!reader.End) throw new FormatException();
        return file;
    }
}
