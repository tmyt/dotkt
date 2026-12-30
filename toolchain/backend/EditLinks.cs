using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Bir;
using DotKt.Cir;

namespace DotKt.Build;

// Join exact same-compilation edges only. The resulting image has no references
// to the compiler graphs and no IDs from another compilation's numbering space.
internal sealed class EditLinks
{
    readonly KotcEditOrigins source;
    internal IReadOnlyDictionary<string, byte[]> SourceChecksums => source.SourceChecksums
        .ToDictionary(file => file.Name, file => Convert.FromHexString(file.Sha256), StringComparer.Ordinal);
    readonly Dictionary<(string Kind, string Id), KotcEditOrigins.Edge?> declarations = [];
    readonly Dictionary<string, KotcEditOrigins.Edge?> captures = new(StringComparer.Ordinal);
    readonly Dictionary<(string File, long Offset), KotcEditOrigins.Edge?> carriers = [];
    readonly Dictionary<object, KotcEditOrigins.Edge?> constants = new(ReferenceEqualityComparer.Instance);
    readonly List<(object Method, int Offset, KotcEditOrigins.Edge Source)> loads = [];
    readonly List<(object Definition, KotcEditOrigins.Edge Source)> bodies = [];
    readonly Dictionary<object, EditOccurrence?> physical = new(ReferenceEqualityComparer.Instance);
    int adapterRoles;
    readonly HashSet<object> singletonFields = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<object, KotcEditOrigins.Edge?> directBodies = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<object, EditCaptureStorage> storage = new(ReferenceEqualityComparer.Instance);
    ImmutableArray<EditDefinitionUse> definitionUses = [];

    internal EditLinks(KotcEditOrigins batch)
    {
        source = batch;
        foreach (var edge in source.Origins)
        {
            if (edge.BirId is { } id) BindOnce(declarations, (edge.BirKind, id), edge);
            if (edge.BirKind is "inline-carrier" or "literal" && edge.BirFile is { } file && edge.BirOffset is long offset)
                BindOnce(carriers, (file, offset), edge);
            if (edge.BirKind == "closure" && edge.Captures is { } slots)
                foreach (var capture in slots) BindOnce(captures, capture, edge);
        }
    }

    static void BindOnce<TKey, TValue>(Dictionary<TKey, TValue?> map, TKey key, TValue value)
        where TKey : notnull where TValue : class
    {
        if (!map.TryAdd(key, value)) map[key] = null;
    }

    // A closure has no callable ID in input BIR. The producer explicitly
    // selects its capture descriptors. Require the complete set of links.
    KotcEditOrigins.Edge? Closure(IReadOnlyList<string> slots)
    {
        KotcEditOrigins.Edge? match = null;
        foreach (var id in slots)
        {
            if (!captures.TryGetValue(id, out var edge) || edge == null ||
                (match != null && !ReferenceEquals(match, edge))) return null;
            match = edge;
        }
        return match?.Captures is { } keys && keys.Length == slots.Count
            && new HashSet<string>(keys, StringComparer.Ordinal).SetEquals(slots) ? match : null;
    }

    internal void Lowered(BirDefinitionOrigin fact)
    {
        if (fact.Kind == BirDefinitionOriginKind.ObjectSingleton)
        {
            singletonFields.Add(fact.Definition);
            return;
        }
        if (fact.Kind is BirDefinitionOriginKind.DelegateAdapter or BirDefinitionOriginKind.CompilerCarrierConstructor)
        {
            if (fact.Kind == BirDefinitionOriginKind.DelegateAdapter) adapterRoles++;
            var templateRole = fact.Kind == BirDefinitionOriginKind.DelegateAdapter ? "adapter" : "carrier-constructor";
            var template = new EditOccurrence("", fact.SourceId, templateRole, fact.Kind, fact.GeneratedRole);
            if (!physical.TryAdd(fact.Definition, template)) physical[fact.Definition] = null;
            return;
        }
        if (fact.InputRegion is { } region)
        {
            var address = (Path.GetFileName(region.InputName), region.Offset);
            if (carriers.GetValueOrDefault(address) is not { } source) return;
            if (fact.Kind == BirDefinitionOriginKind.Literal && source.BirKind == "literal")
                BindOnce(constants, fact.Definition, source);
            else if (fact.Kind == BirDefinitionOriginKind.InlineRegion && source.BirKind == "inline-carrier")
                bodies.Add((fact.Definition, source));
            else if (fact.Kind == BirDefinitionOriginKind.MaterializedClosureType && source.BirKind == "inline-carrier")
            {
                // Materializing a function value establishes the type's origin,
                // not permission to replace a body or reuse its captured slots.
                var type = new EditOccurrence(source.Document, source.Path, source.Role, fact.Kind, null);
                if (!physical.TryAdd(fact.Definition, type)) physical[fact.Definition] = null;
            }
            return;
        }
        var edge = fact.Kind switch
        {
            BirDefinitionOriginKind.SharedCell => declarations.GetValueOrDefault(("cell", fact.SourceId)),
            BirDefinitionOriginKind.Declaration or BirDefinitionOriginKind.GeneratedMethod or BirDefinitionOriginKind.ExecutableBody
                or BirDefinitionOriginKind.DirectSynchronousBody =>
                declarations.GetValueOrDefault((fact.SourceKind == BirDefinitionOriginKind.LocalFunction ?
                    "local-function" : "declaration", fact.SourceId)),
            BirDefinitionOriginKind.LocalFunction => declarations.GetValueOrDefault(("local-function", fact.SourceId)),
            BirDefinitionOriginKind.ClosureType or BirDefinitionOriginKind.ClosureConstructor
                or BirDefinitionOriginKind.ClosureInvoke or BirDefinitionOriginKind.ClosureField => Closure(fact.CaptureIds),
            _ => null,
        };
        if (edge == null) return;
        if (fact.Kind == BirDefinitionOriginKind.DirectSynchronousBody)
        {
            BindOnce(directBodies, fact.Definition, edge);
            return;
        }
        if (fact.Kind == BirDefinitionOriginKind.ExecutableBody)
        {
            if (edge.Role != "cache-getter") bodies.Add((fact.Definition, edge));
            return;
        }
        if (fact.Kind == BirDefinitionOriginKind.GeneratedMethod && fact.GeneratedRole == null) return;
        string? role = fact.GeneratedRole;
        if (fact.Kind == BirDefinitionOriginKind.ClosureField)
        {
            // Capture IDs are local to this build. The producer explicitly
            // associates each one with its pre-plugin variable occurrence.
            if (edge.Captures is not { } ids || edge.Environment is not { } sources ||
                sources.Length != ids.Length) return;
            int index = Array.IndexOf(ids, fact.SourceId);
            if (index < 0) return;
            role = sources[index];
            if (edge.Storage is { } slots && slots.Length == ids.Length && fact.Definition is CirField field)
            {
                var slot = slots[index];
                storage.TryAdd(field, new(slot.Kind, TypeNode.Write(field.Type).ToJsonString(), slot.Callable, slot.Initializer));
            }
        }
        var occurrence = new EditOccurrence(edge.Document, edge.Path, edge.Role, fact.Kind, role);
        if (!physical.TryAdd(fact.Definition, occurrence)) physical[fact.Definition] = null;
    }

    internal EditImage? Image { get; private set; }

    internal InlineBodyDependency? InlineDependency(BirInlineBodyUse use)
    {
        if (declarations.GetValueOrDefault(("declaration", use.ProducerId)) is not { } producer ||
            declarations.GetValueOrDefault(("declaration", use.ConsumerId)) is not { } consumer)
            return null;
        // Kotlin records invariant separators. Join only the already-selected
        // occurrences, then use native filesystem paths for source comparison.
        var source = Path.GetFullPath(producer.Document);
        var target = Path.GetFullPath(consumer.Document);
        return source != target ? new(source, target) : null;
    }

    internal void Constant(object method, object constant, int offset)
    {
        if (constants.GetValueOrDefault(constant) is { } source) loads.Add((method, offset, source));
    }

    internal void Uses(IReadOnlyList<IlEmitDefinitionUse> uses) =>
        definitionUses = [.. uses.Select(u => new EditDefinitionUse(u.Body, u.Definition, u.OpCode, u.Offset))];

    internal void Emitted(Guid mvid, IReadOnlyList<(object Declaration, int MetadataToken)> rows)
    {
        var candidates = new Dictionary<EditOccurrence, int?>();
        var unique = new HashSet<int>();
        var shared = new HashSet<int>();
        foreach (var (declaration, token) in rows)
        {
            if (!unique.Add(token)) shared.Add(token);
            if (physical.GetValueOrDefault(declaration) is not { } occurrence) continue;
            if (!candidates.TryAdd(occurrence, token)) candidates[occurrence] = null;
        }
        var definitions = candidates
            .Where(pair => pair.Value is int row && !shared.Contains(row))
            .ToImmutableDictionary(pair => pair.Key, pair => pair.Value!.Value);

        // In-place arguments are regions of the method that actually consumed
        // them. They do not acquire a second MethodDef. Coalesce multiple
        // expansions only inside that same implementation.
        var owners = new Dictionary<(string Document, string Path), HashSet<EditOccurrence?>>();
        foreach (var (origin, token) in definitions)
            if (MetadataTokens.EntityHandle(token).Kind == HandleKind.MethodDefinition &&
                origin.Kind == BirDefinitionOriginKind.ClosureInvoke && origin.Role != "generated")
                Claim((origin.Document, origin.Path), origin);
        foreach (var (definition, edge) in bodies)
        {
            var owner = physical.GetValueOrDefault(definition);
            Claim((edge.Document, edge.Path), owner is { } value && definitions.ContainsKey(value) ? value : null);
        }
        var sites = ImmutableDictionary.CreateBuilder<(string, string), (int, int)>();
        var boundaries = ImmutableDictionary.CreateBuilder<(string, string), (int, int)>();
        foreach (var group in loads.GroupBy(load => (load.Source.Document, load.Source.Path)))
        {
            // A second materialization is ambiguous even if one copy belongs
            // to an implementation which cannot itself be matched.
            if (group.Count() != 1) continue;
            var load = group.Single();
            if (physical.GetValueOrDefault(load.Method) is { } key && definitions.TryGetValue(key, out int token))
                (load.Source.Role == "boundary" ? boundaries : sites).Add(group.Key, (token, load.Offset));
        }
        var closureEdges = source.Origins.Where(e => e.BirKind == "closure" && e.Role != "generated" ||
                e.BirKind == "declaration" && e.Role == "lifted")
            .GroupBy(e => (e.Document, e.Path)).Where(g => g.Count() == 1).Select(g => g.Single()).ToArray();
        Image = new(mvid, [.. source.Documents], definitions,
            owners.Where(kv => Unique(kv.Value)).ToImmutableDictionary(kv => kv.Key, kv => kv.Value.Single()!.Value))
        {
            NonUniqueBodies = owners.Where(kv => kv.Value.Count > 1).ToImmutableDictionary(kv => kv.Key, kv => kv.Value.ToImmutableArray()),
            LiteralLoads = sites.ToImmutable(),
            StateBoundaries = boundaries.ToImmutable(),
            DirectSynchronousBodies = rows.Where(r => !shared.Contains(r.MetadataToken)
                    && directBodies.GetValueOrDefault(r.Declaration) is { Role: "body" } edge
                    && physical.GetValueOrDefault(r.Declaration) is { Kind: BirDefinitionOriginKind.Declaration, Role: "body" } owner
                    && owner.Document == edge.Document && owner.Path == edge.Path
                    && definitions.ContainsKey(owner))
                .Select(r => physical[r.Declaration]!.Value).ToImmutableHashSet(),
            HasUnprovedOrderedUses = source.HasUnprovedOrderedUses,
            HasUnlinkedAdapters = adapterRoles != definitions.Keys.Count(k => k.Kind == BirDefinitionOriginKind.DelegateAdapter),
            DefinitionUses = definitionUses,
            CaptureStorage = rows.Where(r => !shared.Contains(r.MetadataToken) && storage.ContainsKey(r.Declaration) &&
                    physical.GetValueOrDefault(r.Declaration) is { } origin && definitions.ContainsKey(origin))
                .ToImmutableDictionary(r => r.MetadataToken, r => storage[r.Declaration]),
            SingletonFields = rows.Where(r => singletonFields.Contains(r.Declaration) && !shared.Contains(r.MetadataToken))
                .Select(r => r.MetadataToken).ToImmutableHashSet(),
            Creators = closureEdges.Where(e => e.CreatorPath != null)
                .ToImmutableDictionary(e => (e.Document, e.Path), e => e.CreatorPath!),
            Environments = closureEdges.Where(e => e.Environment != null)
                .ToImmutableDictionary(e => (e.Document, e.Path), e => ImmutableArray.CreateRange(e.Environment!))
        };

        static bool Unique(HashSet<EditOccurrence?> claims) => claims.Count == 1 && !claims.Contains(null);

        void Claim((string, string) sourceBody, EditOccurrence? implementation)
        {
            if (!owners.TryGetValue(sourceBody, out var claims)) owners[sourceBody] = claims = [];
            claims.Add(implementation);
        }
    }
}
