using System.Collections.Immutable;

namespace DotKt.Build;

public sealed record LiteralChange(string Document, EditLiteral Before, EditLiteral After);
public sealed record RetainedSourceStatement(string Document, int PreviousMethod, int CandidateMethod,
    EditSourceSpan Before, EditSourceSpan After);

/// <summary>A new callback incarnation and the selected live source creator that must be rerun.</summary>
public sealed record RecreatedCallback(string Document, string Path, string? PreviousPath, EditOccurrence LiveCreator);

/// <summary>A source boundary whose state may be recreated, not a runtime delivery receipt.</summary>
public sealed record StateRecreation(string Document, int? Line, string Scope, string Reason);

/// <summary>Source correspondence only, not permission to apply a patch.
/// Check selected definitions, operands and the complete physical diff before emission.</summary>
public sealed record EditCorrespondence(Guid PreviousModule, Guid CandidateModule,
    ImmutableDictionary<int, int> CandidateToPrevious, ImmutableHashSet<int> ChangedCandidateMethods,
    ImmutableHashSet<int> ReplacementMethods)
{
    public ImmutableHashSet<int> RetiredStateTails { get; init; } = [];
    public ImmutableDictionary<int, StateRecreation> RecreateState { get; init; } = ImmutableDictionary<int, StateRecreation>.Empty;
    public ImmutableArray<LiteralChange> LiteralChanges { get; init; } = [];
    public ImmutableArray<RetainedSourceStatement> RetainedStatements { get; init; } = [];
    public ImmutableHashSet<int> AddedDefinitions { get; init; } = [];
    public ImmutableHashSet<int> RemovedDefinitions { get; init; } = [];
    public ImmutableDictionary<int, int> GeneratedStorage { get; init; } = ImmutableDictionary<int, int>.Empty;

    public ImmutableArray<EditDefinitionUse> ReboundUses { get; init; } = [];
    public ImmutableArray<RecreatedCallback> RecreatedCallbacks { get; init; } = [];
    public ImmutableHashSet<int> FreshCallbackMembers { get; init; } = [];
    public ImmutableHashSet<int> PreviousEscapedBodies { get; init; } = [];
    /// <summary>Candidate bodies still reachable from an implementation this session has retired.</summary>
    public ImmutableHashSet<int> ProtectedCallbackBodies { get; init; } = [];
}

public sealed partial record EditImage
{
    /// <summary>Match complete body edits within one compilation plan. An unsupported edit has no partial result.</summary>
    public EditCorrespondence? Match(EditImage candidate, out string? restartReason) =>
        Match(candidate, ImmutableHashSet<int>.Empty, ImmutableHashSet<int>.Empty, out restartReason);

    /// <summary>Match using the callback bodies protected by the last acknowledged update.</summary>
    public EditCorrespondence? Match(EditImage candidate, IReadOnlySet<int> protectedCallbacks,
        IReadOnlySet<int> retiredTails, out string? restartReason)
    {
        var changed = new HashSet<(string Document, string Owner)>();
        var replacements = new HashSet<(string Document, string Owner)>();
        var maps = new Dictionary<string, SourceMap>(StringComparer.Ordinal);
        var literals = ImmutableArray.CreateBuilder<LiteralChange>();
        var documents = Documents.ToDictionary(d => d.Path, StringComparer.Ordinal);
        restartReason = "The set of source documents changed.";
        if (documents.Count != candidate.Documents.Length) return null;
        var orderedBodies = new HashSet<(string Document, string Owner)>();
        var changedDocuments = candidate.Documents.Count(d => documents.GetValueOrDefault(d.Path)?.Sha256 != d.Sha256);
        if (changedDocuments != 0 && (HasUnprovedOrderedUses || candidate.HasUnprovedOrderedUses))
        {
            restartReason = "An adapter ordered region has no verified registration.";
            return null;
        }

        foreach (var next in candidate.Documents)
        {
            if (!documents.Remove(next.Path, out var previous)) return null;
            var map = new SourceMap(previous, next);
            maps.Add(next.Path, map);
            if (previous.Sha256 == next.Sha256) continue;
            if (previous.OrderedRegions != null || next.OrderedRegions != null)
            {
                restartReason = $"The edit does not preserve the adapter's ordered region contract in {next.Path}.";
                if (StructuralEdits != StructuralEditPolicy.Grouped || candidate.StructuralEdits != StructuralEdits ||
                    changedDocuments != 1 || !OrderedRegionEdit.Match(previous, next, out var owner))
                    return null;
                if (owner != null)
                {
                    orderedBodies.Add((next.Path, owner));
                    replacements.Add((next.Path, owner));
                }
                continue;
            }
            restartReason = $"No unique correspondence for the declaration or closure structure in {next.Path}.";
            if (!map.Align(this, candidate)) return null;
            foreach (var link in map.Links)
                replacements.Add((next.Path, link.Owner));

            var bodies = previous.Bodies.Where(b => !map.Retired(b.OwnerPath)).ToDictionary(b => b.OwnerPath);
            foreach (var b in next.Bodies)
            {
                if (map.Previous(b.OwnerPath) is not { } path) continue;
                if (!bodies.Remove(path, out var a)) return null;
                if (a.Sha256 != b.Sha256) replacements.Add((next.Path, b.OwnerPath));
            }
            if (bodies.Count != 0) return null;

            var prior = previous.Literals.Where(l => !map.Retired(l.Path)).ToDictionary(l => l.Path);
            foreach (var b in next.Literals)
            {
                if (map.Previous(b.Path) is not { } path) continue;
                if (replacements.Contains((next.Path, b.OwnerPath))) continue;
                if (!prior.Remove(path, out var a) || a.OwnerPath != map.Previous(b.OwnerPath) || a.Kind != b.Kind)
                    return null;
                if (a.Value == b.Value) continue;
                changed.Add((next.Path, b.OwnerPath));
                literals.Add(new(next.Path, a, b));
            }
            var replaced = replacements.Where(o => o.Document == next.Path).Select(o => map.Previous(o.Owner)).ToHashSet();
            if (prior.Values.Any(l => !replaced.Contains(l.OwnerPath))) return null;
        }
        changed.UnionWith(replacements);
        var additions = ImmutableHashSet.CreateBuilder<int>();
        var removed = ImmutableHashSet.CreateBuilder<int>();
        // The creating cache selects a whole template, not a source occurrence.
        // Never interpret a missing/ambiguous role as a new template.
        restartReason = "A delegate adapter has no unique physical definition.";
        if (HasUnlinkedAdapters || candidate.HasUnlinkedAdapters) return null;
        foreach (var (image, incoming) in new[] { (this, false), (candidate, true) })
        {
            var other = incoming ? this : candidate;
            foreach (var (origin, token) in image.Definitions)
            {
                if (origin.Kind == BirDefinitionOriginKind.DelegateAdapter)
                {
                    var family = origin with { GeneratedRole = "type" };
                    if (!image.Definitions.ContainsKey(family)) return null;
                    if (!other.Definitions.ContainsKey(family)) (incoming ? additions : removed).Add(token);
                    continue;
                }
                if (!maps.TryGetValue(origin.Document, out var map) ||
                    !(incoming ? map.Previous(origin.Path) == null : map.Retired(origin.Path))) continue;
                // Source storage can be a retained operand. Unlike a new callback cache, it cannot be
                // introduced or retired by replacing a body: that would require initializing live state.
                if (origin.Role is "classifier" or "constructor" or "property-field" ||
                    origin.Kind is not (BirDefinitionOriginKind.ClosureType or BirDefinitionOriginKind.ClosureInvoke or
                        BirDefinitionOriginKind.ClosureConstructor or BirDefinitionOriginKind.ClosureField or
                        BirDefinitionOriginKind.SharedCell or BirDefinitionOriginKind.Declaration))
                {
                    restartReason = $"Cannot {(incoming ? "add" : "retire")} {origin.Kind} in {origin.Document} at {origin.Path}.";
                    return null;
                }
                (incoming ? additions : removed).Add(token);
            }
        }

        var targets = ImmutableHashSet.CreateBuilder<int>();
        var replace = ImmutableHashSet.CreateBuilder<int>();
        foreach (var owner in changed)
        {
            var map = maps[owner.Document];
            var prior = map.Previous(owner.Owner);
            if (prior == null || !BodyOwners.TryGetValue((owner.Document, prior), out var old) ||
                !candidate.BodyOwners.TryGetValue(owner, out var current))
            {
                bool multiple = NonUniqueBodies.ContainsKey((owner.Document, prior ?? "")) || candidate.NonUniqueBodies.ContainsKey(owner);
                restartReason = $"No unique implementation for the edited body in {owner.Document} at {owner.Owner}" +
                    (multiple ? " (ambiguous materialization)." : " (missing origin).");
                return null;
            }

            int token = candidate.Definitions[current];
            if (orderedBodies.Contains(owner) && (old != current ||
                current is not ({ Kind: BirDefinitionOriginKind.ClosureInvoke, Role: "body" } or
                    { Kind: BirDefinitionOriginKind.Declaration, Role: "lifted" }) ||
                !Environments.TryGetValue((old.Document, old.Path), out var oldEnvironment) || !oldEnvironment.IsEmpty ||
                !candidate.Environments.TryGetValue((current.Document, current.Path), out var newEnvironment) || !newEnvironment.IsEmpty))
            {
                restartReason = $"The ordered region must retain its separate, capture-free registration body in {owner.Document}.";
                return null;
            }
            restartReason = $"No stable body and capture contract for {owner.Document} at {owner.Owner}.";
            var implementation = maps.GetValueOrDefault(current.Document);
            var mapped = implementation == null ? current : implementation.Previous(current);
            if (old != mapped || current.Kind == BirDefinitionOriginKind.ClosureInvoke)
            {
                var beforeKey = (old.Document, old.Path);
                var afterKey = (current.Document, current.Path);
                if (implementation == null || !Environments.ContainsKey(beforeKey) ||
                    !candidate.Environments.ContainsKey(afterKey)) return null;
                if (old != mapped && (old.Document != current.Document ||
                    implementation.Previous(current.Path) != old.Path ||
                    !ClosureEdits.IsLambda(old) || !ClosureEdits.IsLambda(current))) return null;
            }
            if (replacements.Contains(owner)) replace.Add(token);
            targets.Add(token);
        }
        if (!ClosureEdits.TryPlan(this, candidate, maps, changed, protectedCallbacks, additions, removed,
            out var closures, out restartReason))
            return null;
        var resets = ImmutableDictionary.CreateBuilder<int, StateRecreation>();
        var retiredGroups = new HashSet<int>();
        var creators = EditAdmission.MemoizedOwners(candidate, closures.Callbacks);
        foreach (var map in maps.Values)
            if (!EditAdmission.Allows(this, candidate, map, creators[map.After.Path].ToHashSet(),
                resets, retiredGroups, retiredTails, out restartReason))
                return null;
        // Installing a body also installs its in-place expansions, whether
        // selected by a source edit, callback creation or an epoch change.
        replace.UnionWith(closures.Creators);
        replace.UnionWith(resets.Keys);
        foreach (var (body, token) in candidate.Definitions)
            if (replace.Contains(token) && !additions.Contains(token) &&
                (StructuralEdits == StructuralEditPolicy.Grouped || closures.Creators.Contains(token)) &&
                !EditAdmission.AdmitReplacement(this, candidate, maps, body, resets, out restartReason))
                return null;
        // An unchanged caller of a changed helper may need only the group
        // epoch updated. Select its linked body just as for an edited scope.
        targets.UnionWith(replace);
        // Correspondence can survive even when its generated storage is fresh.
        var storage = ImmutableDictionary.CreateBuilder<int, int>();
        foreach (var (key, getter) in candidate.Definitions)
        {
            if (key.Role != "cache-getter" || !additions.Contains(getter)) continue;
            restartReason = "A generated callback cache has no complete getter, storage and delegate body.";
            if (!candidate.Definitions.TryGetValue(key with { Role = "cache-field" }, out int field) ||
                !additions.Contains(field) ||
                !candidate.Definitions.TryGetValue(key with { Role = "lifted" }, out int body) ||
                !additions.Contains(body)) return null;
            storage.Add(getter, field);
        }
        replace.UnionWith(additions);
        // A physical replacement already includes the edits of all selected
        // inline bodies it owns. Verify individual loads only for a patch.
        literals.RemoveAll(l => replace.Contains(candidate.Definitions[
            candidate.BodyOwners[(l.Document, l.After.OwnerPath)]]));
        var rows = ImmutableDictionary.CreateBuilder<int, int>();
        foreach (var (occurrence, token) in candidate.Definitions)
        {
            if (additions.Contains(token)) continue;
            var mapped = maps.TryGetValue(occurrence.Document, out var map) ? map.Previous(occurrence) : occurrence;
            if (mapped is not { } key || !Definitions.TryGetValue(key, out var old) || removed.Contains(old))
            {
                restartReason = $"A generated role has no selected predecessor in {occurrence.Document} at {occurrence.Path}.";
                return null;
            }
            if (map?.Structural == true && occurrence.Kind == BirDefinitionOriginKind.ClosureInvoke &&
                occurrence.Role != "generated")
            {
                var a = (key.Document, key.Path);
                var b = (occurrence.Document, occurrence.Path);
                var oldCreator = Creators.GetValueOrDefault(a);
                var newCreator = candidate.Creators.GetValueOrDefault(b);
                if (newCreator == null ? oldCreator != null : oldCreator == null || map.Previous(newCreator) != oldCreator)
                {
                    restartReason = "A retained closure changed creator.";
                    return null;
                }
                if ((key.Path != occurrence.Path || Environments.ContainsKey(a) || candidate.Environments.ContainsKey(b)) &&
                    (!Environments.TryGetValue(a, out var from) || !candidate.Environments.TryGetValue(b, out var to) ||
                    !map.SameCaptures(from, to)))
                {
                    restartReason = $"No stable capture contract for {occurrence.Document} at {occurrence.Path}.";
                    return null;
                }
            }
            rows.Add(token, old);
        }
        if (rows.Count + removed.Count != Definitions.Count)
        {
            restartReason = "A previous definition is neither retained nor retired.";
            return null;
        }
        var liveGroups = StateBoundaries.Values.Select(g => g.Method).ToHashSet();
        var nextGroups = candidate.StateBoundaries.Values.Select(g => g.Method).ToHashSet();
        if (rows.Any(p => nextGroups.Contains(p.Key) != liveGroups.Contains(p.Value)))
        {
            restartReason = "An existing body gained or lost its state boundary.";
            return null;
        }
        if (closures.Creators.Any(creator => !rows.ContainsKey(creator)))
        {
            restartReason = "The recreated closure has an unselected live creator.";
            return null;
        }
        var retainedStatements = ImmutableArray.CreateBuilder<RetainedSourceStatement>();
        foreach (var map in maps.Values)
        {
            var previousStatements = map.Before.Statements.ToDictionary(s => s.Path, StringComparer.Ordinal);
            foreach (var next in map.After.Statements)
            {
                if (next.Span is not { } after || !map.TryGetRetainedStatement(next.Path, out var path) ||
                    map.Previous(next.Path) != path || map.Retired(path) ||
                    !previousStatements.TryGetValue(path, out var old) || old.Span is not { } before ||
                    map.Previous(next.OwnerPath) != old.OwnerPath ||
                    !BodyOwners.TryGetValue((map.Before.Path, old.OwnerPath), out var priorOwner) ||
                    !candidate.BodyOwners.TryGetValue((map.After.Path, next.OwnerPath), out var currentOwner))
                    continue;
                int prior = Definitions[priorOwner], current = candidate.Definitions[currentOwner];
                if (rows.TryGetValue(current, out var retained) && retained == prior)
                    retainedStatements.Add(new(map.After.Path, prior, current, before, after));
            }
        }
        restartReason = null;
        return new(ModuleVersionId, candidate.ModuleVersionId, rows.ToImmutable(), targets.ToImmutable(), replace.ToImmutable())
        {
            LiteralChanges = literals.ToImmutable(),
            RetainedStatements = retainedStatements.ToImmutable(),
            RecreateState = resets.ToImmutable(),
            RetiredStateTails = [.. candidate.StateBoundaries.Values.Select(v => v.Method)
                .Where(m => !resets.ContainsKey(m) && (retiredGroups.Contains(m) ||
                    rows.TryGetValue(m, out var old) && retiredTails.Contains(old)))],
            AddedDefinitions = additions.ToImmutable(),
            RemovedDefinitions = removed.ToImmutable(),
            GeneratedStorage = storage.ToImmutable(),
            ReboundUses = closures.Uses,
            RecreatedCallbacks = closures.Callbacks,
            FreshCallbackMembers = closures.FreshMembers,
            PreviousEscapedBodies = closures.PreviousEscapedBodies,
            ProtectedCallbackBodies = closures.ProtectedBodies,
        };
    }
}
