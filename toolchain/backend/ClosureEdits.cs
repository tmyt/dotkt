using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DotKt.Build;

// Source correspondence and live definition identity are independent. A new
// incarnation can keep its authored occurrence without sharing a live row.
internal static class ClosureEdits
{
    internal sealed record Plan(ImmutableHashSet<int> Creators, ImmutableArray<EditDefinitionUse> Uses,
        ImmutableArray<RecreatedCallback> Callbacks, ImmutableHashSet<int> FreshMembers,
        ImmutableHashSet<int> PreviousEscapedBodies, ImmutableHashSet<int> ProtectedBodies);

    sealed record Family(EditOccurrence Origin, int Body, int Entry, int Getter, int[] Rows,
        ImmutableArray<string> Captures, ImmutableArray<EditCaptureStorage> Storage, bool Complete);

    sealed class Graph(EditImage image)
    {
        internal readonly Dictionary<(string Document, string Path), Family> Sources = image.Definitions
            .Where(p => IsLambda(p.Key)).Select(p => ReadFamily(image, p.Key, p.Value))
            .GroupBy(f => Source(f.Origin)).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
        internal readonly Dictionary<int, EditOccurrence> Definitions = image.Definitions.ToDictionary(p => p.Value, p => p.Key);
        internal readonly ILookup<int, EditDefinitionUse> Incoming = image.DefinitionUses.ToLookup(u => u.Definition);
        internal readonly ILookup<int, EditDefinitionUse> Outgoing = image.DefinitionUses.ToLookup(u => u.Body);
        internal Dictionary<int, Family> Members() => Sources.Values.SelectMany(f => f.Rows.Select(row => (row, f)))
            .ToDictionary(p => p.row, p => p.f);
        internal IEnumerable<Family> Captured(Family family) => family.Storage.Where(s => s.Initializer != null)
            .Select(s => Sources.GetValueOrDefault((family.Origin.Document, s.Initializer!))).OfType<Family>();
        internal bool ProvesEnvironment(Family family) => family.Complete && family.Storage.All(s => !s.Callable ||
            s.Initializer != null && Sources.ContainsKey((family.Origin.Document, s.Initializer)));
    }

    internal static bool TryPlan(EditImage previous, EditImage candidate, IReadOnlyDictionary<string, SourceMap> maps,
        HashSet<(string Document, string Owner)> changed, IReadOnlySet<int> previouslyProtected,
        ImmutableHashSet<int>.Builder added,
        ImmutableHashSet<int>.Builder retired, out Plan plan, out string? reason)
    {
        var before = new Graph(previous);
        var after = new Graph(candidate);
        var oldMembers = before.Members();
        var newMembers = after.Members();
        var pairs = new Dictionary<Family, Family>();
        var versioned = new HashSet<Family>();
        foreach (var family in after.Sources.Values)
        {
            var source = Source(family.Origin);
            var map = maps[source.Document];
            if (map.Previous(source.Path) is not { } path ||
                !before.Sources.TryGetValue((source.Document, path), out var prior)) continue;
            pairs.Add(prior, family);
            bool bodyChanged = changed.Contains(source);
            if (bodyChanged && (!prior.Complete || !family.Complete))
                return Reject(family, "the edited callback's capture storage is incomplete", out plan, out reason);
            bool lexicalMismatch = !prior.Captures.IsDefault && !family.Captures.IsDefault &&
                !map.SameCaptures(prior.Captures, family.Captures);
            bool representationMismatch = prior.Complete && family.Complete &&
                !SameStorage(prior, family, map);
            if (prior.Origin.Kind == family.Origin.Kind && !lexicalMismatch && !representationMismatch) continue;
            if (!bodyChanged && map.Before.Sha256 == map.After.Sha256)
                return Reject(family, "a capture change has no corresponding source edit", out plan, out reason);
            if (!Version(prior, family))
                return Reject(family, "the capture storage or implementation family is incomplete", out plan, out reason);
        }

        // A previously escaped creator can still construct its old children.
        // Freeze a reachable implementation only when sharing it would expose a
        // changed child body, environment, or downstream construction path.
        var editedBodies = changed.Select(o => candidate.Definitions[candidate.BodyOwners[o]]).ToHashSet();
        var affected = pairs.Where(p => editedBodies.Contains(p.Value.Body) || retired.Contains(p.Key.Entry))
            .Select(p => p.Key).Concat(before.Sources.Values.Where(f => retired.Contains(f.Entry))).ToHashSet();
        // Include exact intermediate calls that can reach callback definitions.
        // A hoisted local function, for example, can create a child even though
        // it is not itself a closure family. Do not follow unrelated helpers.
        var incomingCalls = previous.DefinitionUses.Where(IsMethodUse).ToLookup(u => u.Definition, u => u.Body);
        var pathsToCallbacks = oldMembers.Keys.Where(t => Is(t, HandleKind.MethodDefinition)).ToHashSet();
        pathsToCallbacks.UnionWith(previous.Definitions.Where(p => Is(p.Value, HandleKind.MethodDefinition) &&
            (p.Key.Kind == BirDefinitionOriginKind.LocalFunction || p.Key.Role == "callable-reference")).Select(p => p.Value));
        var methods = new Queue<int>(pathsToCallbacks);
        while (methods.TryDequeue(out int target))
            foreach (int caller in incomingCalls[target])
                if (caller != 0 && pathsToCallbacks.Add(caller)) methods.Enqueue(caller);
        var helpers = new Dictionary<Family, HashSet<int>>();
        var usages = before.Sources.Values.SelectMany(parent => FindChildren(parent).Where(child => child != parent)
            .Select(child => (Parent: parent, Child: child))).ToArray();

        IEnumerable<Family> FindChildren(Family parent)
        {
            var bridges = new HashSet<int>();
            helpers.Add(parent, bridges);
            var pending = new Queue<int>(parent.Rows);
            var descendants = before.Captured(parent).ToHashSet();
            while (pending.TryDequeue(out int row))
                foreach (var use in before.Outgoing[row])
                {
                    if (oldMembers.TryGetValue(use.Definition, out var child)) descendants.Add(child);
                    else if (IsMethodUse(use) && pathsToCallbacks.Contains(use.Definition) && bridges.Add(use.Definition))
                        pending.Enqueue(use.Definition);
                }
            return descendants;
        }
        var parents = usages.ToLookup(u => u.Child, u => u.Parent);
        var children = usages.ToLookup(u => u.Parent, u => u.Child);
        var queue = new Queue<Family>(affected);
        while (queue.TryDequeue(out var child))
            foreach (var parent in parents[child])
                if (affected.Add(parent)) queue.Enqueue(parent);
        var protectedBefore = new HashSet<Family>();
        var protectedHelpers = new HashSet<int>();
        foreach (int row in previouslyProtected)
        {
            if (oldMembers.TryGetValue(row, out var shared)) protectedBefore.Add(shared);
            else if (before.Definitions.ContainsKey(row) && Is(row, HandleKind.MethodDefinition)) protectedHelpers.Add(row);
            else
            {
                plan = null!;
                reason = $"An acknowledged escaped callback body (0x{row:x8}) has no source definition link.";
                return false;
            }
        }
        foreach (var shared in protectedBefore.Where(f => affected.Contains(f) && !retired.Contains(f.Entry)))
            if (!pairs.TryGetValue(shared, out var next) || !Version(shared, next))
                return Reject(shared, "an escaped creator still uses this implementation and no fresh one can be proved",
                    out plan, out reason);
        var frozen = before.Sources.Values.Where(f => retired.Contains(f.Entry)).ToHashSet();
        queue = new Queue<Family>(frozen);
        while (queue.TryDequeue(out var parent))
        {
            foreach (var child in children[parent])
            {
                if (!affected.Contains(child) || !frozen.Add(child)) continue;
                if (pairs.TryGetValue(child, out var next) && !Version(child, next))
                    return Reject(next, "an old creator reaches a child without complete capture storage", out plan, out reason);
                if (!retired.Contains(child.Entry))
                    return Reject(child, "an old creator reaches a child with no selected successor or retirement", out plan, out reason);
                queue.Enqueue(child);
            }
        }

        // A compatible child need not be duplicated now. If it can still be
        // reached from a retired creator, remember it in the next acknowledged
        // image so editing it in a later save cannot update the escaped path.
        var reachable = frozen.Concat(protectedBefore).ToHashSet();
        queue = new Queue<Family>(reachable);
        while (queue.TryDequeue(out var parent))
            foreach (var child in children[parent])
                if (reachable.Add(child)) queue.Enqueue(child);
        var protectedAfter = ImmutableHashSet.CreateBuilder<int>();
        foreach (var family in reachable)
        {
            if (!before.ProvesEnvironment(family))
                return Reject(family, "an escaped path has incomplete capture storage or an unproved callable binding", out plan, out reason);
            protectedHelpers.UnionWith(helpers[family]);
        }
        foreach (var shared in reachable.Where(f => !retired.Contains(f.Entry)))
        {
            if (!pairs.TryGetValue(shared, out var next))
                return Reject(shared, "an implementation reachable from an escaped creator has no proved correspondence",
                    out plan, out reason);
            protectedAfter.UnionWith(next.Rows.Where(t => Is(t, HandleKind.MethodDefinition)));
        }
        if (protectedHelpers.Count != 0)
        {
            var unmatched = protectedHelpers.Where(t => !retired.Contains(t)).ToHashSet();
            foreach (var (origin, token) in candidate.Definitions)
            {
                if (!Is(token, HandleKind.MethodDefinition) || !maps.TryGetValue(origin.Document, out var map) ||
                    map.Previous(origin) is not { } old || !previous.Definitions.TryGetValue(old, out int row) ||
                    !unmatched.Remove(row)) continue;
                if (!added.Contains(token)) protectedAfter.Add(token);
                else unmatched.Add(row);
            }
            if (unmatched.Count != 0)
            {
                plan = null!;
                reason = $"An escaped creation path has no retained link for method 0x{unmatched.Min():x8}.";
                return false;
            }
        }

        versioned.UnionWith(after.Sources.Values.Where(f => f.Getter != 0 && added.Contains(f.Getter)));
        // The source map deliberately does not pair the descendants of some
        // recreated scopes. Verify the fresh descendants using their own emitted
        // edges without forming new old/new source pairs.
        queue = new Queue<Family>(versioned);
        while (queue.TryDequeue(out var family))
        {
            var dependencies = family.Rows.SelectMany(row => after.Outgoing[row]).Select(u => u.Definition)
                .Concat(family.Rows.SelectMany(row => after.Incoming[row]).Select(u => u.Body))
                .Concat(after.Captured(family).Select(child => child.Entry));
            foreach (int dependency in dependencies)
                if (newMembers.TryGetValue(dependency, out var next) && added.Contains(next.Entry) &&
                    versioned.Add(next)) queue.Enqueue(next);
        }

        var creators = ImmutableHashSet.CreateBuilder<int>();
        var uses = ImmutableArray.CreateBuilder<EditDefinitionUse>();
        var callbacks = ImmutableArray.CreateBuilder<RecreatedCallback>();
        var visited = new Dictionary<Family, ImmutableHashSet<EditOccurrence>>();
        var active = new HashSet<Family>();
        string? failure = null;
        foreach (var family in versioned.OrderBy(f => f.Origin.Document, StringComparer.Ordinal)
            .ThenBy(f => f.Origin.Path, StringComparer.Ordinal))
        {
            if (Boundaries(family) is not { } boundaries)
                return Reject(family, failure ?? "no stable live creator", out plan, out reason);
            var source = Source(family.Origin);
            foreach (var boundary in boundaries.OrderBy(b => b.Document, StringComparer.Ordinal).ThenBy(b => b.Path, StringComparer.Ordinal))
                callbacks.Add(new(family.Origin.Document, family.Origin.Path, maps[source.Document].Previous(source.Path), boundary));
        }

        plan = new(creators.ToImmutable(), uses.ToImmutable(), callbacks.ToImmutable(),
            versioned.SelectMany(f => f.Rows).Where(IsMember).ToImmutableHashSet(),
            reachable.SelectMany(f => f.Rows).Where(t => Is(t, HandleKind.MethodDefinition))
                .Concat(protectedHelpers).ToImmutableHashSet(),
            protectedAfter.ToImmutable());
        reason = null;
        return true;

        bool Version(Family prior, Family next)
        {
            if (!before.ProvesEnvironment(prior) || !after.ProvesEnvironment(next) ||
                prior.Rows.Any(retired.Contains) || next.Rows.Any(added.Contains) ||
                !before.Incoming[prior.Entry].Any(u => IsEntryUse(u, prior) && u.Body != prior.Body)) return false;
            retired.UnionWith(prior.Rows);
            added.UnionWith(next.Rows);
            versioned.Add(next);
            return true;
        }

        ImmutableHashSet<EditOccurrence>? Boundaries(Family family)
        {
            if (visited.TryGetValue(family, out var known)) return known;
            if (!active.Add(family))
            {
                failure = "creator paths form a cycle";
                return null;
            }
            if (!after.ProvesEnvironment(family) || !family.Rows.All(added.Contains))
            {
                failure = "a creator's capture storage or generated cache is incomplete";
                return null;
            }
            if (!after.Incoming[family.Entry].Any(u => IsEntryUse(u, family) && u.Body != family.Body))
            {
                failure = "the new implementation has no emitted construction or delegate binding";
                return null;
            }
            var boundaries = ImmutableHashSet.CreateBuilder<EditOccurrence>();
            foreach (var use in family.Rows.SelectMany(row => after.Incoming[row]))
            {
                if (family.Rows.Contains(use.Body))
                {
                    uses.Add(use);
                    continue;
                }
                if (!IsBoundaryUse(use, family))
                {
                    failure = $"unsupported creation operand 0x{use.OpCode:x4} in method 0x{use.Body:x8}";
                    return null;
                }
                uses.Add(use);
                if (newMembers.TryGetValue(use.Body, out var outer) && versioned.Contains(outer))
                {
                    if (Boundaries(outer) is not { } from) return null;
                    boundaries.UnionWith(from);
                    continue;
                }
                if (protectedAfter.Contains(use.Body))
                {
                    failure = "a creator is still shared with an escaped callback";
                    return null;
                }
                if (!after.Definitions.TryGetValue(use.Body, out var creator) || added.Contains(use.Body) ||
                    !maps.TryGetValue(creator.Document, out var map) ||
                    map.Previous(creator) is not { } old || !previous.Definitions.TryGetValue(old, out int row) ||
                    retired.Contains(row) || !IsStableCreator(creator, old, map, newMembers.GetValueOrDefault(use.Body)))
                {
                    failure = $"no verified live creator for emitted method 0x{use.Body:x8}";
                    return null;
                }
                boundaries.Add(creator);
                creators.Add(use.Body);
            }
            if (boundaries.Count == 0)
            {
                failure = "no verified path from a live creator";
                return null;
            }
            active.Remove(family);
            return visited[family] = boundaries.ToImmutable();
        }

        bool IsStableCreator(EditOccurrence creator, EditOccurrence prior, SourceMap map, Family? family)
        {
            if (family == null)
                return creator.Kind is BirDefinitionOriginKind.Declaration or BirDefinitionOriginKind.LocalFunction &&
                    candidate.BodyOwners.GetValueOrDefault(Source(creator)) == creator &&
                    previous.BodyOwners.GetValueOrDefault(Source(prior)) == prior;
            var oldCreator = previous.Creators.GetValueOrDefault(Source(prior));
            var newCreator = candidate.Creators.GetValueOrDefault(Source(creator));
            return family.Body == candidate.Definitions[creator] && family.Complete &&
                before.Sources.TryGetValue(Source(prior), out var original) && original.Complete &&
                map.SameCaptures(original.Captures, family.Captures) && SameStorage(original, family, map) &&
                (newCreator == null ? oldCreator == null : oldCreator != null && map.Previous(newCreator) == oldCreator);
        }
    }

    static bool SameStorage(Family before, Family after, SourceMap map) =>
        before.Storage.Length == after.Storage.Length && before.Storage.Zip(after.Storage).All(p =>
            p.First.Kind == p.Second.Kind && p.First.Representation == p.Second.Representation &&
            p.First.Callable == p.Second.Callable && (p.Second.Initializer == null
                ? p.First.Initializer == null : p.First.Initializer != null && map.Previous(p.Second.Initializer) == p.First.Initializer));

    static bool Reject(Family family, string failure, out Plan plan, out string? reason)
    {
        plan = null!;
        reason = $"Cannot recreate callback in {family.Origin.Document} at {family.Origin.Path}: {failure}.";
        return false;
    }

    static Family ReadFamily(EditImage image, EditOccurrence origin, int body)
    {
        var captures = image.Environments.GetValueOrDefault(Source(origin));
        int entry = body, getter = 0;
        var rows = new List<int> { body };
        var storage = ImmutableArray.CreateBuilder<EditCaptureStorage>();
        bool complete = Is(body, HandleKind.MethodDefinition) && !captures.IsDefault;
        if (origin.Role == "lifted")
        {
            complete &= captures.IsDefaultOrEmpty;
            getter = image.Definitions.GetValueOrDefault(origin with { Role = "cache-getter" });
            int field = image.Definitions.GetValueOrDefault(origin with { Role = "cache-field" });
            if (getter != 0 || field != 0)
            {
                complete &= Is(getter, HandleKind.MethodDefinition) && Is(field, HandleKind.FieldDefinition);
                if (getter != 0) rows.Add(getter);
                if (field != 0) rows.Add(field);
            }
        }
        else
        {
            int type = Find(BirDefinitionOriginKind.ClosureType);
            entry = Find(BirDefinitionOriginKind.ClosureConstructor);
            if (type != 0) rows.Add(type);
            if (entry != 0) rows.Add(entry);
            complete &= Is(type, HandleKind.TypeDefinition) && Is(entry, HandleKind.MethodDefinition) &&
                !captures.IsDefaultOrEmpty;
            if (!captures.IsDefault)
                foreach (string capture in captures)
                {
                    int field = Find(BirDefinitionOriginKind.ClosureField, capture);
                    if (field != 0) rows.Add(field);
                    if (!Is(field, HandleKind.FieldDefinition) || !image.CaptureStorage.TryGetValue(field, out var physical))
                        complete = false;
                    else storage.Add(physical);
                }
        }
        complete &= rows.Distinct().Count() == rows.Count;
        return new(origin, body, entry, getter, rows.Distinct().ToArray(), captures, storage.ToImmutable(), complete);

        int Find(BirDefinitionOriginKind kind, string? role = null) =>
            image.Definitions.GetValueOrDefault(origin with { Kind = kind, GeneratedRole = role });
    }

    static bool IsEntryUse(EditDefinitionUse use, Family family) =>
        use.Definition == family.Entry && (family.Origin.Role == "lifted"
            ? use.OpCode == OpCodes.Ldftn.Value : use.OpCode == OpCodes.Newobj.Value);

    static bool IsMethodUse(EditDefinitionUse use) => Is(use.Definition, HandleKind.MethodDefinition) &&
        (use.OpCode == OpCodes.Call.Value || use.OpCode == OpCodes.Callvirt.Value ||
            use.OpCode == OpCodes.Ldftn.Value || use.OpCode == OpCodes.Ldvirtftn.Value || use.OpCode == OpCodes.Newobj.Value);

    static bool IsBoundaryUse(EditDefinitionUse use, Family family) =>
        IsEntryUse(use, family) ||
        (use.Definition == family.Getter && (use.OpCode == OpCodes.Call.Value || use.OpCode == OpCodes.Callvirt.Value)) ||
        (family.Origin.Role != "lifted" && use.Definition == family.Body && use.OpCode == OpCodes.Ldftn.Value);

    internal static bool IsLambda(EditOccurrence origin) =>
        origin is { Kind: BirDefinitionOriginKind.Declaration, Role: "lifted", GeneratedRole: null } or
            { Kind: BirDefinitionOriginKind.ClosureInvoke, Role: "body", GeneratedRole: null };

    static (string Document, string Path) Source(EditOccurrence origin) => (origin.Document, origin.Path);

    static bool Is(int token, HandleKind kind)
    {
        var handle = MetadataTokens.EntityHandle(token);
        return !handle.IsNil && handle.Kind == kind;
    }

    static bool IsMember(int token) => Is(token, HandleKind.MethodDefinition) || Is(token, HandleKind.FieldDefinition);
}
