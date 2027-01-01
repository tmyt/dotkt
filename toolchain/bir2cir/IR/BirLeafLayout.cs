global using FileBirMessagePack = DotKt.Bir.Lowering.BirGraphMessagePack<DotKt.Bir.Lowering.FileBirLeafLayout>;
global using EmbeddedBirMessagePack = DotKt.Bir.Lowering.BirGraphMessagePack<DotKt.Bir.Lowering.EmbeddedBirLeafLayout>;
using System.Text.Json;
using DotKt.Cir;
using DotKt.Toolchain;
using MessagePack;

namespace DotKt.Bir.Lowering;

// In a published executable, a producer-local definition uses its metadata
// token, a foreign one a MemberRef and a private stdlib one a portable key.
// Literals and splice-local declarations are unchanged.
internal sealed partial class BirGraphMessagePack<TLayout> where TLayout : IBirLeafLayout
{
    internal static readonly BirGraphMessagePack<TLayout> Plain = new();
    // Only the final writer and DLL importer cross the published boundary.
    // Other embedded graphs are transient spools for the owning passes.
    readonly bool PublishedBody;
    TypeNode ReadType(ref MessagePackReader reader, bool frozen = false) =>
        PublishedBody ? TypeNodeMessagePack.ReadBody(ref reader) :
        frozen ? TLayout.ReadType(ref reader) : TypeNodeMessagePack.Read(ref reader);

    void WriteType(ref MessagePackWriter writer, TypeNode type, int depth, bool frozen = false)
    {
        if (PublishedBody) TypeNodeMessagePack.WriteBody(ref writer, type, depth);
        else if (frozen) TLayout.WriteType(ref writer, type, depth);
        else TypeNodeMessagePack.Write(ref writer, type, depth);
    }

    readonly Guid? _module;
    readonly DefinitionOperands _operands;
    readonly IReadOnlyDictionary<string, string> _definitions;
    readonly DefinitionImports _imports;
    readonly DefinitionPublication _publication;

    internal BirGraphMessagePack(Guid? module = null, DefinitionImports imports = null, bool privateAdapter = false) =>
        (_module, _imports, PublishedBody) = (module, imports, module.HasValue && !privateAdapter);
    internal BirGraphMessagePack(IReadOnlyDictionary<string, string> definitions, DefinitionPublication publication, bool privateAdapter = false)
    {
        PublishedBody = !privateAdapter;
        _definitions = definitions;
        _operands = DefinitionPublication.PublicationOperands(definitions, publication);
        _publication = publication;
    }

    string ReadDefinition(ref MessagePackReader reader) =>
        DefinitionImports.Resolve(DefinitionOperands.ReadSelected(ref reader, _module), _imports);

    void WriteDefinition(ref MessagePackWriter writer, string id) =>
        DefinitionOperands.WriteSelected(ref writer, new(id), _operands);

    string ReadNativeKey(ref MessagePackReader reader) =>
        reader.NextMessagePackType == MessagePackType.Binary
            ? _imports.Members.NativeKey(ReadDefinition(ref reader))
            : IrMessagePack.ReadString(ref reader);

    void WriteNativeKey(ref MessagePackWriter writer, string key)
    {
        if (_operands != null && RawSignatureTypeProvider<object>.IsDefinitionReference(key))
            WriteDefinition(ref writer, RawSignatureTypeProvider<object>.SelectedDefinition(key));
        else IrMessagePack.WriteString(ref writer, key);
    }

    internal void Publish(BirOpaqueBytes bytes, BirGraphValue body)
    {
        // The detached inline envelope binds arguments. It is not another
        // declaration of the public method or its lowered parameter slots.
        if (body is BirInlinePayload envelope)
        {
            if (envelope.Params.HasValue)
                envelope.Params = envelope.Params.Value.Select(p => {
                    var formal = new BirParameter { Name = p.Name, Binding = p.Binding, Type = p.Type, Default = p.Default };
                    if (p.Attrs.OrEmpty().SingleOrDefault(DefaultBirCarrier.IsDefault) is { } attr)
                        formal.DefaultBir = DefaultBirCarrier.Unpack(attr);
                    return formal;
                }).ToArray();
        }
        // A saved inline body can itself own parameters with opaque defaults.
        body.Visit(node => {
            // The containing payload already selects its lifts, including
            // those in default expressions. Placement belongs to the splice.
            if (PublishedBody && node is BirFunctionDeclaration lift)
            {
                lift.PayloadLift = default;
                lift.DeclarationSourceName = default;
            }
            if (PublishedBody && node is BirClosureDefinition closure)
            {
                closure.OuterTypeParamCount = default;
                closure.OuterTypeParamOffset = default;
            }
            // Native-location marks belong to this graph's address walk.
            // A consumer uses the selected field and the address operation
            // in its own RefreshPhysicalNativeLocations after expansion.
            if (PublishedBody && node is BirFieldGet field)
                field._nativeLocation = field._nativeFieldAddress = default;
            if (PublishedBody && node is BirStaticFieldGet storage)
                storage._nativeLocation = storage._nativeFieldAddress = default;
            if (node is BirAttribute attribute && DefaultBirCarrier.IsDefault(attribute))
            {
                attribute.LocalCtorIndex = default;
                new EmbeddedBirMessagePack(_definitions!, _publication).Publish(ExecutableBirCodec.Content(attribute),
                    (BirGraphValue)DefaultBirCarrier.Decode(attribute));
            }
        });
        if (PublishedBody) CallEvalLowering.PublishPlanIds(body);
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
