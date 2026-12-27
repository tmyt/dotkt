using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

// Only the SDK build sees declaration IDs on both sides. Consumption follows
// the selected reference row into exactly one runtime module.
internal sealed partial class StdlibLinkMap
{
    static readonly TableIndex[] Tables = [TableIndex.TypeDef, TableIndex.MethodDef, TableIndex.Field];
    readonly int[][] _rows;
    readonly int[] _referenceFields, _referenceMethods;
    readonly Dictionary<int, int> _bridgeSources;
    StdlibLinkMap(int[][] rows, int[] fields, int[] methods, Dictionary<int, int> bridges) =>
        (_rows, _referenceFields, _referenceMethods, _bridgeSources) = (rows, fields, methods, bridges);
    internal int BridgeSource(int runtimeBody) => _bridgeSources.GetValueOrDefault(runtimeBody);
    internal static string PathFor(string reference) => reference + ".links";
    static Guid Mvid(MetadataReader reader) => reader.GetGuid(reader.GetModuleDefinition().Mvid);

    internal static void Write(string path, MetadataReader from, MetadataReader to, int[][] rows,
        Dictionary<int, int> bridges, IReadOnlyDictionary<int, StdlibDefinitionKey> definitions = null)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(Mvid(from).ToByteArray());
        writer.Write(Mvid(to).ToByteArray());
        foreach (var table in rows) writer.Write(table.Length);
        foreach (var table in rows)
            foreach (var token in table) writer.Write(token);
        writer.Write(bridges.Count);
        foreach (var (body, source) in bridges)
        {
            writer.Write(body);
            writer.Write(source);
        }
        writer.Write(definitions?.Count ?? 0);
        if (definitions == null) return;
        Span<byte> digest = stackalloc byte[StdlibDefinitionKey.Size];
        foreach (var (token, key) in definitions.OrderBy(pair => pair.Key))
        {
            writer.Write(token);
            key.WriteBytes(digest);
            writer.Write(digest);
        }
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
        var bridges = new Dictionary<int, int>();
        for (int remaining = ReadCount(reader, 2 * sizeof(int)); remaining > 0; remaining--)
            bridges.Add(reader.ReadInt32(), reader.ReadInt32());
        SkipDefinitions(reader, from);
        // A projected accessor or a suspend call can already be linked to the
        // runtime image. Its related declarations are described on the source side.
        return new(rows, Reverse(HandleKind.FieldDefinition), Reverse(HandleKind.MethodDefinition), bridges);

        int[] Reverse(HandleKind kind)
        {
            var table = Tables[Slot(kind)];
            var forward = rows[Slot(kind)];
            var reverse = new int[to.GetTableRowCount(table) + 1];
            for (var rid = 1; rid < forward.Length; rid++)
            {
                if (forward[rid] == 0) continue;
                ref var source = ref reverse[forward[rid] & 0xffffff];
                if (source != 0) throw new InvalidDataException($"Ambiguous stdlib {table} link to 0x{forward[rid]:X8}");
                source = ((int)table << 24) | rid;
            }
            return reverse;
        }
    }

    internal sealed record DefinitionIndex(IReadOnlyDictionary<int, StdlibDefinitionKey> Keys,
        IReadOnlyDictionary<StdlibDefinitionKey, int> Tokens);

    internal static DefinitionIndex LoadDefinitions(string image, Guid module)
    {
        using var pe = new PEReader(File.OpenRead(image), PEStreamOptions.PrefetchMetadata);
        var reference = pe.GetMetadataReader();
        using var reader = new BinaryReader(File.OpenRead(PathFor(image)));
        if (new Guid(reader.ReadBytes(16)) != module || Mvid(reference) != module)
            throw new InvalidDataException("The stdlib link map does not match the selected reference module");
        // The portable index is reference-side data; a caller need not load
        // the shipped image just to read or write an executable operand.
        Skip(reader, 16);
        foreach (var table in Tables)
            if (reader.ReadInt32() != reference.GetTableRowCount(table) + 1)
                throw new InvalidDataException("Invalid stdlib link map table length");
        Skip(reader, sizeof(int) * Tables.Sum(table => reference.GetTableRowCount(table) + 1));
        Skip(reader, 2L * sizeof(int) * ReadCount(reader, 2 * sizeof(int)));
        var count = ReadDefinitionCount(reader, reference);
        var keys = new Dictionary<int, StdlibDefinitionKey>(count);
        var tokens = new Dictionary<StdlibDefinitionKey, int>(count);
        Span<byte> digest = stackalloc byte[StdlibDefinitionKey.Size];
        for (int i = 0; i < count; i++)
        {
            var token = reader.ReadInt32();
            ValidateDefinitionToken(reference, token);
            reader.BaseStream.ReadExactly(digest);
            var key = StdlibDefinitionKey.FromBytes(digest);
            if (!keys.TryAdd(token, key) || !tokens.TryAdd(key, token))
                throw new InvalidDataException("Ambiguous stdlib definition key");
        }
        RequireEnd(reader);
        return new(keys, tokens);
    }

    static void ValidateDefinitionToken(MetadataReader from, int token)
    {
        var handle = MetadataTokens.EntityHandle(token);
        var rid = MetadataTokens.GetRowNumber(handle);
        if (rid == 0 || rid > from.GetTableRowCount(Tables[Slot(handle.Kind)]))
            throw new InvalidDataException($"Invalid selected stdlib definition token 0x{token:X8}");
    }

    const int DefinitionEntrySize = sizeof(int) + StdlibDefinitionKey.Size;

    static int ReadDefinitionCount(BinaryReader reader, MetadataReader reference) =>
        ReadCount(reader, DefinitionEntrySize, Tables.Sum(table => reference.GetTableRowCount(table)));

    static void SkipDefinitions(BinaryReader reader, MetadataReader reference)
    {
        Skip(reader, (long)DefinitionEntrySize * ReadDefinitionCount(reader, reference));
        RequireEnd(reader);
    }

    static int ReadCount(BinaryReader reader, int entrySize, int maximum = int.MaxValue)
    {
        var count = reader.ReadInt32();
        if (count < 0 || count > maximum || (long)count * entrySize > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("Invalid stdlib link map count");
        return count;
    }

    static void Skip(BinaryReader reader, long count)
    {
        if (count > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("Incomplete stdlib link map");
        reader.BaseStream.Seek(count, SeekOrigin.Current);
    }

    static void RequireEnd(BinaryReader reader)
    {
        if (reader.BaseStream.Position != reader.BaseStream.Length)
            throw new InvalidDataException("Trailing data in stdlib link map");
    }

    internal int Lookup(int token)
    {
        var handle = MetadataTokens.EntityHandle(token);
        return _rows[Slot(handle.Kind)][MetadataTokens.GetRowNumber(handle)];
    }

    internal int ReferenceMember(int runtimeToken) => MetadataTokens.EntityHandle(runtimeToken).Kind switch
    {
        HandleKind.FieldDefinition => _referenceFields[runtimeToken & 0xffffff],
        HandleKind.MethodDefinition => _referenceMethods[runtimeToken & 0xffffff],
        _ => throw new ArgumentOutOfRangeException(nameof(runtimeToken)),
    };
}
