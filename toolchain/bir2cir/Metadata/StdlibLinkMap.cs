using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

// Only the SDK build sees declaration IDs on both sides. Consumption follows
// the selected reference row into exactly one runtime module.
internal sealed class StdlibLinkMap
{
    static readonly TableIndex[] Tables = [TableIndex.TypeDef, TableIndex.MethodDef, TableIndex.Field];
    readonly int[][] _rows;
    readonly int[] _referenceFields;
    StdlibLinkMap(int[][] rows, int[] referenceFields) => (_rows, _referenceFields) = (rows, referenceFields);
    internal static string PathFor(string reference) => reference + ".links";
    static Guid Mvid(MetadataReader reader) => reader.GetGuid(reader.GetModuleDefinition().Mvid);

    internal static void Generate(string reference, string runtime)
    {
        using var source = new PEReader(File.OpenRead(reference), PEStreamOptions.PrefetchMetadata);
        using var target = new PEReader(File.OpenRead(runtime), PEStreamOptions.PrefetchMetadata);
        var from = source.GetMetadataReader();
        var to = target.GetMetadataReader();
        var shipped = new MetadataAttributes(to).ReadIdentityTable()
            .ToDictionary(pair => (MetadataTokens.EntityHandle(pair.Key).Kind, pair.Value.Id), pair => pair.Key);
        var rows = Tables.Select(table => new int[from.GetTableRowCount(table) + 1]).ToArray();
        foreach (var (token, declaration) in new MetadataAttributes(from).ReadIdentityTable())
        {
            var handle = MetadataTokens.EntityHandle(token);
            // A hoisted instance method is represented by its static helper on the shipped alias.
            var physical = shipped.GetValueOrDefault((handle.Kind, declaration.Id));
            if (handle.Kind == HandleKind.MethodDefinition &&
                shipped.TryGetValue((handle.Kind, AliasHelperHoist.DeclarationIdentity(declaration.Id)), out var helper))
            {
                if (physical != 0) throw new InvalidDataException("Conflicting shipped method and alias helper");
                physical = helper;
            }
            rows[Slot(handle.Kind)][MetadataTokens.GetRowNumber(handle)] = physical;
        }
        Write(PathFor(reference), from, to, rows);
    }

    internal static void Write(string path, MetadataReader from, MetadataReader to, int[][] rows)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(Mvid(from).ToByteArray());
        writer.Write(Mvid(to).ToByteArray());
        foreach (var table in rows) writer.Write(table.Length);
        foreach (var table in rows)
            foreach (var token in table) writer.Write(token);
    }

    static int Slot(HandleKind kind) => kind switch {
        HandleKind.TypeDefinition => 0,
        HandleKind.MethodDefinition => 1,
        HandleKind.FieldDefinition => 2,
        _ => throw new InvalidDataException($"Not a stdlib definition: {kind}")
    };

    internal static StdlibLinkMap Load(string path, MetadataReader from, MetadataReader to)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (new Guid(reader.ReadBytes(16)) != Mvid(from) || new Guid(reader.ReadBytes(16)) != Mvid(to))
            throw new InvalidDataException("The stdlib link map does not match the selected reference and runtime modules");
        var rows = Tables.Select(table => new int[from.GetTableRowCount(table) + 1]).ToArray();
        foreach (var table in rows)
            if (reader.ReadInt32() != table.Length)
                throw new InvalidDataException("Invalid stdlib link map table length");
        for (var i = 0; i < rows.Length; i++)
        {
            var count = to.GetTableRowCount(Tables[i]);
            for (var rid = 0; rid < rows[i].Length; rid++)
            {
                var token = reader.ReadInt32();
                if (token == 0) continue;
                var target = token & 0xffffff;
                if (rid == 0 || token >>> 24 != (int)Tables[i] || target == 0 || target > count)
                    throw new InvalidDataException($"Invalid stdlib link from {Tables[i]} row {rid} to 0x{token:X8}");
                rows[i][rid] = token;
            }
        }
        if (reader.BaseStream.Position != reader.BaseStream.Length)
            throw new InvalidDataException("Trailing data in stdlib link map");
        // A projected accessor can start from an already linked runtime field.
        // Invert just this table once, including when the field moved owners.
        var fields = rows[Slot(HandleKind.FieldDefinition)];
        var referenceFields = new int[to.GetTableRowCount(TableIndex.Field) + 1];
        for (var rid = 1; rid < fields.Length; rid++)
        {
            if (fields[rid] == 0) continue;
            ref var source = ref referenceFields[fields[rid] & 0xffffff];
            if (source != 0) throw new InvalidDataException($"Ambiguous stdlib field link to 0x{fields[rid]:X8}");
            source = MetadataTokens.GetToken(MetadataTokens.FieldDefinitionHandle(rid));
        }
        return new(rows, referenceFields);
    }

    internal int Lookup(int token)
    {
        var handle = MetadataTokens.EntityHandle(token);
        return _rows[Slot(handle.Kind)][MetadataTokens.GetRowNumber(handle)];
    }

    internal int ReferenceField(int runtimeToken) => _referenceFields[runtimeToken & 0xffffff];
}
