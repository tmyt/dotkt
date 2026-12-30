using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DotKt.Build;

// Private Portable PDB records. Attach facts to the physical rows chosen by
// the emitter; rebuilding the lookup tables on read never reselects a member.
internal static class EditImageFile
{
    static readonly Guid ModuleKind = new("7323a9df-68e9-43da-86c3-b86f9319ce58");
    static readonly Guid DefinitionKind = new("22462b4a-da9c-46f9-a249-c5cdec1a032e");
    static readonly Guid BodyKind = new("037c114a-3699-42af-bf7a-a79157eaf0f6");
    const int ModuleToken = 1;

    static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    readonly record struct Site(string Document, string Path)
    {
        internal (string Document, string Path) Key => (Document, Path);
    }
    readonly record struct SiteFact<T>(Site Site, T Value);
    readonly record struct UseFact(int Definition, short OpCode, int Offset);
    sealed record ModuleFacts(ImmutableArray<EditDocument> Documents,
        SiteFact<ImmutableArray<int?>>[] AmbiguousBodies, SiteFact<ImmutableArray<string>>[] Environments,
        SiteFact<string>[] Creators, UseFact[] UnboundUses, bool HasUnprovedOrderedUses,
        bool HasUnlinkedAdapters);
    sealed record DefinitionFacts(EditOccurrence? Origin, EditCaptureStorage? Capture, bool Singleton, bool Direct);
    sealed record BodyFacts(Site[] Owners, SiteFact<int>[] LiteralLoads, SiteFact<int>[] StateBoundaries, UseFact[] Uses);

    internal static bool IsKnown(Guid kind) => kind == ModuleKind || kind == DefinitionKind || kind == BodyKind;

    internal static IReadOnlyList<(int Parent, Guid Kind, byte[] Value)> Write(EditImage image)
    {
        var result = new List<(int Parent, Guid Kind, byte[] Value)>();
        var origins = image.Definitions.ToDictionary(pair => pair.Value, pair => pair.Key);
        var uses = image.DefinitionUses.ToLookup(use => use.Body);
        // Neither the PE's eventual MVID nor the host's edit policy is an authored fact.
        Add(ModuleToken, ModuleKind, new ModuleFacts(image.Documents,
            [.. Sites(image.NonUniqueBodies).Select(pair => new SiteFact<ImmutableArray<int?>>(At(pair.Key),
                [.. pair.Value.Select(origin => origin is { } found ? (int?)image.Definitions[found] : null).Order()]))],
            [.. Sites(image.Environments).Select(pair => new SiteFact<ImmutableArray<string>>(At(pair.Key), pair.Value))],
            [.. Sites(image.Creators).Select(pair => new SiteFact<string>(At(pair.Key), pair.Value))],
            OrderedUses(uses[0]), image.HasUnprovedOrderedUses, image.HasUnlinkedAdapters));

        foreach (int token in origins.Keys.Union(image.CaptureStorage.Keys).Union(image.SingletonFields).Order())
        {
            EditOccurrence? origin = origins.TryGetValue(token, out var found) ? found : null;
            Add(token, DefinitionKind, new DefinitionFacts(origin,
                image.CaptureStorage.TryGetValue(token, out var capture) ? capture : null,
                image.SingletonFields.Contains(token),
                origin is { } occurrence && image.DirectSynchronousBodies.Contains(occurrence)));
        }

        var owners = Sites(image.BodyOwners).ToLookup(pair => image.Definitions[pair.Value], pair => At(pair.Key));
        var literals = Sites(image.LiteralLoads).ToLookup(pair => pair.Value.Method,
            pair => new SiteFact<int>(At(pair.Key), pair.Value.Offset));
        var boundaries = Sites(image.StateBoundaries).ToLookup(pair => pair.Value.Method,
            pair => new SiteFact<int>(At(pair.Key), pair.Value.Offset));
        foreach (int method in owners.Select(group => group.Key).Union(literals.Select(group => group.Key))
            .Union(boundaries.Select(group => group.Key)).Union(uses.Select(group => group.Key).Where(token => token != 0))
            .Order())
            Add(method, BodyKind, new BodyFacts([.. owners[method]], [.. literals[method]],
                [.. boundaries[method]], OrderedUses(uses[method])));
        return result;

        void Add<T>(int parent, Guid kind, T value) =>
            result.Add((parent, kind, JsonSerializer.SerializeToUtf8Bytes(value, Options)));
    }

    internal static EditImage Read(MetadataReader pdb, Guid mvid)
    {
        ModuleFacts? module = null;
        var definitionRecords = new SortedDictionary<int, DefinitionFacts>();
        var bodyRecords = new SortedDictionary<int, BodyFacts>();
        foreach (var handle in pdb.CustomDebugInformation)
        {
            var record = pdb.GetCustomDebugInformation(handle);
            var kind = pdb.GetGuid(record.Kind);
            if (!IsKnown(kind)) continue;
            int token = MetadataTokens.GetToken(record.Parent);
            if (kind == ModuleKind)
            {
                if (token != ModuleToken || module != null) throw InvalidRecord();
                module = Decode<ModuleFacts>(record);
            }
            else if (kind == DefinitionKind)
            {
                if (record.Parent.IsNil ||
                    record.Parent.Kind is not (HandleKind.TypeDefinition or HandleKind.MethodDefinition or HandleKind.FieldDefinition) ||
                    !definitionRecords.TryAdd(token, Decode<DefinitionFacts>(record)))
                    throw InvalidRecord();
            }
            else if (kind == BodyKind)
            {
                if (record.Parent.IsNil || record.Parent.Kind != HandleKind.MethodDefinition ||
                    !bodyRecords.TryAdd(token, Decode<BodyFacts>(record)))
                    throw InvalidRecord();
            }
        }
        if (module == null) throw new InvalidDataException("No Kotlin edit origins in the Portable PDB.");

        var definitions = ImmutableDictionary.CreateBuilder<EditOccurrence, int>();
        var storage = ImmutableDictionary.CreateBuilder<int, EditCaptureStorage>();
        var singletonFields = ImmutableHashSet.CreateBuilder<int>();
        var direct = ImmutableHashSet.CreateBuilder<EditOccurrence>();
        foreach (var (token, fact) in definitionRecords)
        {
            var kind = MetadataTokens.EntityHandle(token).Kind;
            if ((fact.Singleton || fact.Capture.HasValue) && kind != HandleKind.FieldDefinition ||
                fact.Direct && (!fact.Origin.HasValue || kind != HandleKind.MethodDefinition))
                throw InvalidRecord();
            if (fact.Origin is { } origin)
            {
                Add(definitions, origin, token);
                if (fact.Direct) direct.Add(origin);
            }
            if (fact.Singleton) singletonFields.Add(token);
            if (fact.Capture is { } capture) storage.Add(token, capture);
        }

        var owners = ImmutableDictionary.CreateBuilder<(string, string), EditOccurrence>();
        var literalLoads = ImmutableDictionary.CreateBuilder<(string, string), (int, int)>();
        var stateBoundaries = ImmutableDictionary.CreateBuilder<(string, string), (int, int)>();
        var uses = ImmutableArray.CreateBuilder<EditDefinitionUse>();
        uses.AddRange(module.UnboundUses.Select(use => new EditDefinitionUse(0, use.Definition, use.OpCode, use.Offset)));
        foreach (var (method, fact) in bodyRecords)
        {
            foreach (var owner in fact.Owners) Add(owners, owner.Key, OriginOf(method));
            foreach (var load in fact.LiteralLoads) Add(literalLoads, load.Site.Key, (method, load.Value));
            foreach (var boundary in fact.StateBoundaries) Add(stateBoundaries, boundary.Site.Key, (method, boundary.Value));
            uses.AddRange(fact.Uses.Select(use => new EditDefinitionUse(method, use.Definition, use.OpCode, use.Offset)));
        }

        var ambiguous = ImmutableDictionary.CreateBuilder<(string, string), ImmutableArray<EditOccurrence?>>();
        foreach (var fact in module.AmbiguousBodies)
            Add(ambiguous, fact.Site.Key, [.. fact.Value.Select(token =>
                token is int row ? (EditOccurrence?)OriginOf(row) : null)]);
        return new EditImage(mvid, module.Documents, definitions.ToImmutable(), owners.ToImmutable())
        {
            NonUniqueBodies = ambiguous.ToImmutable(),
            LiteralLoads = literalLoads.ToImmutable(),
            StateBoundaries = stateBoundaries.ToImmutable(),
            Environments = ToMap(module.Environments),
            Creators = ToMap(module.Creators),
            HasUnprovedOrderedUses = module.HasUnprovedOrderedUses,
            HasUnlinkedAdapters = module.HasUnlinkedAdapters,
            DefinitionUses = uses.ToImmutable(),
            CaptureStorage = storage.ToImmutable(),
            SingletonFields = singletonFields.ToImmutable(),
            DirectSynchronousBodies = direct.ToImmutable(),
        };

        EditOccurrence OriginOf(int token) =>
            definitionRecords.TryGetValue(token, out var fact) && fact.Origin is { } occurrence
                ? occurrence : throw InvalidRecord();

        T Decode<T>(CustomDebugInformation record) where T : class
        {
            try { return JsonSerializer.Deserialize<T>(pdb.GetBlobBytes(record.Value), Options) ?? throw InvalidRecord(); }
            catch (JsonException error) { throw new InvalidDataException("Invalid Kotlin edit debug record.", error); }
        }
    }

    static Site At((string Document, string Path) key) => new(key.Document, key.Path);
    static IEnumerable<KeyValuePair<(string Document, string Path), T>> Sites<T>(
        ImmutableDictionary<(string Document, string Path), T> values) =>
        values.OrderBy(pair => pair.Key.Document, StringComparer.Ordinal).ThenBy(pair => pair.Key.Path, StringComparer.Ordinal);

    static UseFact[] OrderedUses(IEnumerable<EditDefinitionUse> uses) =>
        [.. uses.OrderBy(use => use.Offset).ThenBy(use => use.Definition).ThenBy(use => use.OpCode)
            .Select(use => new UseFact(use.Definition, use.OpCode, use.Offset))];

    static ImmutableDictionary<(string, string), T> ToMap<T>(SiteFact<T>[] facts)
    {
        var result = ImmutableDictionary.CreateBuilder<(string, string), T>();
        foreach (var fact in facts) Add(result, fact.Site.Key, fact.Value);
        return result.ToImmutable();
    }

    static void Add<TKey, TValue>(ImmutableDictionary<TKey, TValue>.Builder map, TKey key, TValue value)
        where TKey : notnull
    {
        if (!map.TryAdd(key, value)) throw InvalidRecord();
    }

    static InvalidDataException InvalidRecord() => new("Invalid Kotlin edit debug record.");
}
