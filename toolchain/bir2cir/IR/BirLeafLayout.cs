global using FileBirMessagePack = DotKt.Bir.Lowering.BirGraphMessagePack<DotKt.Bir.Lowering.FileBirLeafLayout>;
global using EmbeddedBirMessagePack = DotKt.Bir.Lowering.BirGraphMessagePack<DotKt.Bir.Lowering.EmbeddedBirLeafLayout>;
using System.Buffers;
using System.Buffers.Binary;
using System.Text.Json;
using MessagePack;

namespace DotKt.Bir.Lowering;

// In a published executable, a producer-local definition uses its metadata
// token and a selected private stdlib definition uses its portable key.
// Foreign definitions, literals and splice-local declarations are unchanged.
internal sealed partial class BirGraphMessagePack<TLayout> where TLayout : IBirLeafLayout
{
    internal static readonly BirGraphMessagePack<TLayout> Plain = new();
    readonly Guid? _module;
    readonly DefinitionOperands? _operands;
    readonly IReadOnlyDictionary<string, string>? _definitions;
    readonly StdlibDefinitionScope _stdlibDefinitions;

    internal BirGraphMessagePack(Guid? module = null, StdlibDefinitionScope stdlibDefinitions = null) =>
        (_module, _stdlibDefinitions) = (module, stdlibDefinitions);
    internal BirGraphMessagePack(IReadOnlyDictionary<string, string> definitions, StdlibDefinitionScope stdlibDefinitions)
    {
        _definitions = definitions;
        _operands = new(definitions);
        _stdlibDefinitions = stdlibDefinitions;
    }

    string ReadDefinition(ref MessagePackReader reader)
    {
        if (reader.NextMessagePackType != MessagePackType.Binary) return IrMessagePack.ReadString(ref reader);
        var bytes = reader.ReadBytes()!.Value;
        Span<byte> operand = stackalloc byte[StdlibDefinitionKey.Size];
        if (bytes.Length != sizeof(int) && bytes.Length != StdlibDefinitionKey.Size)
            throw new InvalidDataException("Invalid executable definition operand");
        bytes.CopyTo(operand);
        return bytes.Length == sizeof(int)
            ? $"{_module!.Value:N}:{BinaryPrimitives.ReadInt32LittleEndian(operand):X8}"
            : (_stdlibDefinitions ?? throw new InvalidDataException("No private stdlib selected for an executable operand"))
                .Resolve(StdlibDefinitionKey.FromBytes(operand));
    }

    void WriteDefinition(ref MessagePackWriter writer, string id)
    {
        if (_operands?.TryWrite(ref writer, id) == true) return;
        if (_stdlibDefinitions?.TryGetKey(id, out var key) == true)
        {
            Span<byte> bytes = stackalloc byte[StdlibDefinitionKey.Size];
            key.WriteBytes(bytes);
            writer.Write(bytes);
        }
        else IrMessagePack.WriteString(ref writer, id);
    }

    internal void Publish(BirOpaqueBytes bytes, BirGraphValue body)
    {
        // A saved inline body can itself own parameters with opaque defaults.
        body.Visit(node => {
            if (node is BirAttribute attribute && DefaultBirCarrier.IsDefault(attribute))
                new EmbeddedBirMessagePack(_definitions!, _stdlibDefinitions).Publish((BirOpaqueBytes)attribute.Args.Value[2],
                    (BirGraphValue)DefaultBirCarrier.Decode(attribute));
        });
        var writer = new MessagePackWriter(_operands!.Output);
        if (body is BirInlinePayload inline) WriteBirInlinePayload(ref writer, inline, 0);
        else if (body is BirConstructorAdapterPayload adapter) WriteBirConstructorAdapterPayload(ref writer, adapter, 0);
        else WriteBirExpression(ref writer, (IBirExpression)body, 0);
        writer.Flush();
        bytes.Bytes = _operands!.Output.WrittenSpan.ToArray();
        if (_operands.Fixups.Count == 0)
        {
            bytes.TokenOffsets = default;
            bytes.TokenKeys = default;
            return;
        }
        bytes.TokenOffsets = _operands.Fixups.Select(r => r.Offset).ToArray();
        bytes.TokenKeys = _operands.Fixups.Select(r => r.Key).ToArray();
    }

    void WriteAttributeBytes(ref MessagePackWriter writer, BirOpaqueBytes bytes, int depth)
    {
        if (_operands == null || !bytes.TokenKeys.HasValue)
        {
            WriteBirOpaqueBytes(ref writer, bytes, depth);
            return;
        }
        // The containing blob owns these fixups; never persist compiler keys.
        WriteBirOpaqueBytes(ref writer, new BirOpaqueBytes { Bytes = bytes.Bytes }, depth);
        writer.Flush();
        int start = _operands.Output.WrittenCount - bytes.Bytes.Value.Length;
        for (int i = 0; i < bytes.TokenKeys.Value.Length; ++i)
            _operands.Fixups.Add((start + bytes.TokenOffsets.Value[i], bytes.TokenKeys.Value[i]));
    }
}

// The annotated leaves are strings in the inter-stage file schema. Attributes
// carry their structures; ordinary BIR string fields never pass through here.
internal interface IBirLeafLayout
{
    static abstract TypeNode ReadType(ref MessagePackReader reader);
    static abstract void WriteType(ref MessagePackWriter writer, TypeNode type, int depth);
    static abstract string ReadRecord(ref MessagePackReader reader);
    static abstract void WriteRecord(ref MessagePackWriter writer, string frozen, int depth);
}

internal readonly struct FileBirLeafLayout : IBirLeafLayout
{
    public static TypeNode ReadType(ref MessagePackReader reader) => TypeNode.Parse(IrMessagePack.ReadString(ref reader));
    public static void WriteType(ref MessagePackWriter writer, TypeNode type, int depth) => IrMessagePack.WriteString(ref writer, TypeNode.ToJson(type));
    public static string ReadRecord(ref MessagePackReader reader) => IrMessagePack.ReadString(ref reader);
    public static void WriteRecord(ref MessagePackWriter writer, string frozen, int depth) => IrMessagePack.WriteString(ref writer, frozen);
}

internal readonly struct EmbeddedBirLeafLayout : IBirLeafLayout
{
    public static TypeNode ReadType(ref MessagePackReader reader) => TypeNodeMessagePack.Read(ref reader);
    public static void WriteType(ref MessagePackWriter writer, TypeNode type, int depth) => TypeNodeMessagePack.Write(ref writer, type, depth);

    // These leaves retain frozen text in the lowering model. Transcode just
    // that declared leaf, not its surrounding executable graph or literals.
    public static string ReadRecord(ref MessagePackReader reader) =>
        BirCarrier.ReadMetadataValue(ref reader, reader.Depth)?.ToJsonString(BirJson.Writer) ?? throw new FormatException();

    public static void WriteRecord(ref MessagePackWriter writer, string frozen, int depth)
    {
        using var record = JsonDocument.Parse(frozen, BirJson.DocOptions);
        Write(ref writer, record.RootElement, depth);
    }

    static void Write(ref MessagePackWriter writer, JsonElement value, int depth)
    {
        if (depth >= BirJson.MaxDepth) throw new FormatException();
        switch (value.ValueKind)
        {
            case JsonValueKind.Array:
                writer.WriteArrayHeader(value.GetArrayLength());
                foreach (var item in value.EnumerateArray()) Write(ref writer, item, depth + 1);
                break;
            case JsonValueKind.Object:
                writer.WriteMapHeader(value.GetPropertyCount());
                foreach (var field in value.EnumerateObject()) {
                    IrMessagePack.WriteString(ref writer, field.Name);
                    Write(ref writer, field.Value, depth + 1);
                }
                break;
            case JsonValueKind.String: IrMessagePack.WriteString(ref writer, value.GetString()!); break;
            case JsonValueKind.Number: writer.Write(value.GetInt32()); break;
            case JsonValueKind.True: case JsonValueKind.False: writer.Write(value.GetBoolean()); break;
            case JsonValueKind.Null: writer.WriteNil(); break;
            default: throw new FormatException();
        }
    }
}
