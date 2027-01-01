using System.Globalization;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using MessagePack;

sealed partial class SourceTypeFacts
{
    // The V1 map carries source facts in their authored order. Every declared
    // type position uses the same closed type codec as direct body operands.
    internal static SourceTypeFacts ReadBody(ref MessagePackReader reader)
    {
        TypeNode baseType = null;
        TypeNode[] interfaces = null;
        int[] rows = null;
        var bounds = new Dictionary<int, TypeNode[]>();
        NullableRepresentationFrame nullableFrame = null;
        var variances = new Dictionary<int, string>();
        var parts = new List<Part>();
        for (var n = ReadCount(ref reader, map: true); n > 0; --n)
        {
            var part = IrMessagePack.ReadString(ref reader) switch {
                "base" => Part.Base, "interfaces" => Part.Interfaces, "bounds" => Part.Bounds,
                "nullableFrame" => Part.NullableFrame, "variances" => Part.Variances,
                _ => throw new FormatException(),
            };
            if (parts.Contains(part)) throw new FormatException();
            parts.Add(part);
            switch (part)
            {
                case Part.Base:
                    baseType = TypeNodeMessagePack.ReadBody(ref reader);
                    break;
                case Part.Interfaces:
                    var items = ReadCount(ref reader, map: false);
                    if ((items & 1) != 0) throw new FormatException();
                    interfaces = new TypeNode[items / 2];
                    rows = new int[interfaces.Length];
                    for (var i = 0; i < interfaces.Length; i++)
                    {
                        rows[i] = reader.ReadInt32();
                        interfaces[i] = TypeNodeMessagePack.ReadBody(ref reader);
                    }
                    reader.Depth--;
                    break;
                case Part.Bounds:
                    for (var count = ReadCount(ref reader, map: true); count > 0; --count)
                    {
                        var index = ReadIndex(ref reader);
                        var types = new TypeNode[ReadCount(ref reader, map: false)];
                        for (var i = 0; i < types.Length; i++) types[i] = TypeNodeMessagePack.ReadBody(ref reader);
                        reader.Depth--;
                        if (!bounds.TryAdd(index, types)) throw new FormatException();
                    }
                    reader.Depth--;
                    break;
                case Part.NullableFrame:
                    nullableFrame = NullableRepresentationFrame.ReadFrozenText(EmbeddedBirLeafLayout.ReadRecord(ref reader));
                    break;
                case Part.Variances:
                    for (var count = ReadCount(ref reader, map: true); count > 0; --count)
                        if (!variances.TryAdd(ReadIndex(ref reader), IrMessagePack.ReadString(ref reader))) throw new FormatException();
                    reader.Depth--;
                    break;
            }
        }
        reader.Depth--;
        return new(baseType, interfaces, bounds, parts, nullableFrame, variances, rows);
    }

    internal static void WriteBody(ref MessagePackWriter writer, SourceTypeFacts value, int depth)
    {
        CheckDepth(depth);
        writer.WriteMapHeader(value.order.Length);
        foreach (var part in value.order)
            switch (part)
            {
                case Part.Base:
                    writer.Write("base");
                    TypeNodeMessagePack.WriteBody(ref writer, value.Base, depth + 1);
                    break;
                case Part.Interfaces:
                    CheckDepth(depth + 1);
                    writer.Write("interfaces");
                    writer.WriteArrayHeader(checked(value.Interfaces.Count * 2));
                    for (var i = 0; i < value.Interfaces.Count; i++)
                    {
                        writer.Write(value.interfaceRows[i]);
                        TypeNodeMessagePack.WriteBody(ref writer, value.Interfaces[i], depth + 2);
                    }
                    break;
                case Part.Bounds:
                    CheckDepth(depth + 1);
                    writer.Write("bounds");
                    writer.WriteMapHeader(value.Bounds.Count);
                    foreach (var (index, constraints) in value.Bounds)
                    {
                        CheckDepth(depth + 2);
                        writer.Write(index.ToString(CultureInfo.InvariantCulture));
                        writer.WriteArrayHeader(constraints.Length);
                        foreach (var constraint in constraints) TypeNodeMessagePack.WriteBody(ref writer, constraint, depth + 3);
                    }
                    break;
                case Part.NullableFrame:
                    writer.Write("nullableFrame");
                    EmbeddedBirLeafLayout.WriteRecord(ref writer, value.NullableFrame.FrozenText, depth + 1);
                    break;
                case Part.Variances:
                    CheckDepth(depth + 1);
                    writer.Write("variances");
                    writer.WriteMapHeader(value.Variances.Count);
                    foreach (var (index, variance) in value.Variances)
                    {
                        writer.Write(index.ToString(CultureInfo.InvariantCulture));
                        IrMessagePack.WriteString(ref writer, variance);
                    }
                    break;
            }
    }

    static int ReadIndex(ref MessagePackReader reader) =>
        int.Parse(IrMessagePack.ReadString(ref reader), CultureInfo.InvariantCulture);

    static int ReadCount(ref MessagePackReader reader, bool map)
    {
        CheckDepth(reader.Depth);
        reader.Depth++;
        var count = map ? reader.ReadMapHeader() : reader.ReadArrayHeader();
        if (count > (reader.Sequence.Length - reader.Consumed) / (map ? 2 : 1)) throw new FormatException();
        return count;
    }

    static void CheckDepth(int depth) { if (depth >= BirJson.MaxDepth) throw new FormatException(); }
}
