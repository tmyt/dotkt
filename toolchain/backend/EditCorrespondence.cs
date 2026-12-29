using System.Collections.Immutable;

namespace DotKt.Build;

/// <summary>Source correspondence only, not permission to apply a patch.
/// Check selected definitions, operands and the complete physical diff before emission.</summary>
public sealed record EditCorrespondence(Guid PreviousModule, Guid CandidateModule,
    ImmutableDictionary<int, int> CandidateToPrevious, ImmutableHashSet<int> ChangedCandidateMethods,
    ImmutableHashSet<int> ReplacementMethods)
{
    public ImmutableHashSet<int> AddedDefinitions { get; init; } = [];
    public ImmutableHashSet<int> RemovedDefinitions { get; init; } = [];
    public ImmutableDictionary<int, int> GeneratedStorage { get; init; } = ImmutableDictionary<int, int>.Empty;

    /// <summary>Candidate closure constructor to the retained candidate body that must construct it directly.</summary>
    public ImmutableDictionary<int, int> RecreatedClosures { get; init; } = ImmutableDictionary<int, int>.Empty;
    /// <summary>Candidate lifted method to the retained candidate body that must load its address directly.</summary>
    public ImmutableDictionary<int, int> RecreatedLiftedMethods { get; init; } = ImmutableDictionary<int, int>.Empty;
}

public sealed partial record EditImage
{
    /// <summary>Match complete body edits within one compilation plan. An unsupported edit has no partial result.</summary>
    public EditCorrespondence? Match(EditImage candidate, out string? restartReason)
    {
        var changed = new HashSet<(string Document, string Owner)>();
        var replacements = new HashSet<(string Document, string Owner)>();
        var regions = new List<StatementEdit>();
        var documents = Documents.ToDictionary(d => d.Path, StringComparer.Ordinal);
        restartReason = "The set of source documents changed.";
        if (documents.Count != candidate.Documents.Length) return null;
        var orderedBodies = new HashSet<(string Document, string Owner)>();
        var changedDocuments = candidate.Documents.Count(d => documents.GetValueOrDefault(d.Path)?.Sha256 != d.Sha256);
        // An indirect registration can source its keys in another document.
        // Without its binding proof, neither a literal nor a general body edit is safe.
        if (changedDocuments != 0 && (HasUnprovedOrderedUses || candidate.HasUnprovedOrderedUses))
        {
            restartReason = "An adapter ordered region has no verified registration.";
            return null;
        }
        foreach (var next in candidate.Documents)
        {
            if (!documents.Remove(next.Path, out var previous)) return null;
            if (previous.Sha256 != next.Sha256 && (previous.OrderedRegions != null || next.OrderedRegions != null))
            {
                restartReason = $"The edit does not preserve the adapter's ordered region contract in {next.Path}.";
                if (StructuralEdits != StructuralEditPolicy.Grouped || candidate.StructuralEdits != StructuralEdits ||
                    changedDocuments != 1 || !OrderedRegionEdit.Match(previous, next, out var owner))
                    return null;
                if (owner != null)
                {
                    orderedBodies.Add((next.Path, owner));
                    replacements.Add((next.Path, owner));
                    changed.Add((next.Path, owner));
                }
                continue;
            }
            if (previous.SyntaxSha256 != next.SyntaxSha256 || previous.Literals.Length != next.Literals.Length)
            {
                restartReason = $"The declaration or closure structure changed in {next.Path}.";
                if (previous.SurfaceSha256 != next.SurfaceSha256 || previous.Bodies.Length != next.Bodies.Length)
                {
                    if (StructuralEdits == StructuralEditPolicy.Unsupported || StructuralEdits != candidate.StructuralEdits)
                    {
                        restartReason = "Structural edits require a compilation profile that isolates plugin-managed state.";
                        return null;
                    }
                    if (StatementEdit.Match(previous, next, StructuralEdits) is not { } edits) return null;
                    if (StructuralEdits == StructuralEditPolicy.Grouped && edits is [{ ArgumentLambda: null } append] &&
                        !append.PreservesGroupArguments(previous, next))
                    {
                        restartReason = $"The edit cannot preserve the existing state groups in {next.Path}.";
                        return null;
                    }
                    regions.AddRange(edits);
                    foreach (var owner in edits.SelectMany(edit => edit.Callers.Append(edit.Owner)))
                    {
                        replacements.Add((next.Path, owner));
                        changed.Add((next.Path, owner));
                    }
                    foreach (var leaf in edits.SelectMany(edit => edit.Retained))
                    {
                        // Only an independently retained implementation may change alongside
                        // a structural edit. In particular, do not replace the containing
                        // method on behalf of a nested inline region.
                        var key = (next.Path, leaf.Owner);
                        if (!BodyOwners.TryGetValue(key, out var body) || body.Document != next.Path || body.Path != leaf.Owner ||
                            body is not ({ Kind: BirDefinitionOriginKind.ClosureInvoke, Role: "body" } or
                                { Kind: BirDefinitionOriginKind.Declaration, Role: "lifted" }) ||
                            !candidate.BodyOwners.TryGetValue(key, out var updated) || body != updated) return null;
                        // A literal update also needs the capture proof. Physical
                        // field types alone cannot distinguish two captured values.
                        if (!Environments.TryGetValue(key, out var before) ||
                            !candidate.Environments.TryGetValue(key, out var after) || !before.SequenceEqual(after))
                        {
                            restartReason = $"No stable capture contract for the retained callback in {next.Path} at {leaf.Owner}.";
                            return null;
                        }
                        if (leaf.Replace) replacements.Add(key);
                        changed.Add(key);
                    }
                    continue;
                }
                foreach (var (a, b) in previous.Bodies.Zip(next.Bodies))
                {
                    if (a.OwnerPath != b.OwnerPath) return null;
                    if (a.Sha256 == b.Sha256) continue;
                    replacements.Add((next.Path, b.OwnerPath));
                    changed.Add((next.Path, b.OwnerPath));
                }
            }
            // Structural paths are comparable only after the compiler has proven
            // identical syntax (including token kinds and non-editable text).
            var oldLiterals = previous.Literals.Where(l => !replacements.Contains((next.Path, l.OwnerPath))).ToArray();
            var newLiterals = next.Literals.Where(l => !replacements.Contains((next.Path, l.OwnerPath))).ToArray();
            if (oldLiterals.Length != newLiterals.Length) return null;
            foreach (var (a, b) in oldLiterals.Zip(newLiterals))
            {
                if (a.Path != b.Path || a.OwnerPath != b.OwnerPath || a.Kind != b.Kind)
                {
                    restartReason = $"Literal origin changed in {next.Path}.";
                    return null;
                }
                if (a.Value != b.Value) changed.Add((next.Path, b.OwnerPath));
            }
        }

        var additions = ImmutableHashSet.CreateBuilder<int>();
        var removed = ImmutableHashSet.CreateBuilder<int>();
        foreach (var edit in regions)
        {
            var image = edit.Insertion ? candidate : this;
            if (edit.ArgumentLambda is { } lambda &&
                (!image.BodyOwners.TryGetValue((edit.Document, lambda), out var implementation) ||
                 implementation.Document != edit.Document || implementation.Path != lambda ||
                 implementation is not ({ Kind: BirDefinitionOriginKind.ClosureInvoke, Role: "body" } or
                     { Kind: BirDefinitionOriginKind.Declaration, Role: "lifted" }))) return null;
            foreach (var (origin, token) in image.Definitions)
            {
                if (!edit.Contains(origin.Document, origin.Path)) continue;
                if (origin.Role is "classifier" or "constructor") return null;
                if (origin.Kind is not (BirDefinitionOriginKind.ClosureType or BirDefinitionOriginKind.ClosureInvoke or
                    BirDefinitionOriginKind.ClosureConstructor or BirDefinitionOriginKind.ClosureField or
                    BirDefinitionOriginKind.SharedCell or BirDefinitionOriginKind.Declaration)) return null;
                (edit.Insertion ? additions : removed).Add(token);
            }
        }
        var storage = ImmutableDictionary.CreateBuilder<int, int>();
        foreach (var (key, getter) in candidate.Definitions)
        {
            if (key.Role != "cache-getter" || !additions.Contains(getter)) continue;
            if (!candidate.Definitions.TryGetValue(key with { Role = "cache-field" }, out int field) ||
                !additions.Contains(field) ||
                !candidate.Definitions.TryGetValue(key with { Role = "lifted" }, out int body) ||
                !additions.Contains(body)) return null;
            storage.Add(getter, field);
        }
        var targets = ImmutableHashSet.CreateBuilder<int>();
        var replace = ImmutableHashSet.CreateBuilder<int>();
        var recreated = ImmutableDictionary.CreateBuilder<int, int>();
        var recreatedLifted = ImmutableDictionary.CreateBuilder<int, int>();
        var statementOwners = regions.Select(edit => (edit.Document, edit.Owner)).ToHashSet();
        foreach (var owner in changed)
        {
            if (!BodyOwners.TryGetValue(owner, out var old) || !candidate.BodyOwners.TryGetValue(owner, out var current)
                || old != current && !statementOwners.Contains(owner))
            {
                restartReason = $"No unique implementation for the edited body in {owner.Document} at {owner.Owner}.";
                return null;
            }
            int token = candidate.Definitions[current];
            if (replacements.Contains(owner))
            {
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
                // The owner of an inlined region is its unique consuming
                // implementation, not a method at the region's syntax path.
                if (old != current || current.Kind == BirDefinitionOriginKind.ClosureInvoke)
                {
                    if (!Environments.TryGetValue((old.Document, old.Path), out var before) ||
                        !candidate.Environments.TryGetValue((current.Document, current.Path), out var after)) return null;
                    if (old != current || !before.SequenceEqual(after))
                    {
                        if (!statementOwners.Contains(owner) ||
                            ClosureEdits.Recreate(this, candidate, old, current, before, after) is not { } closure ||
                            closure.Before.Any(removed.Contains) || closure.After.Any(additions.Contains) ||
                            !(closure.Lifted ? recreatedLifted : recreated).TryAdd(closure.Entry, closure.Creator)) return null;
                        // Existing delegates keep their complete original implementation.
                        // Route future construction through the retained creator's live slot.
                        additions.UnionWith(closure.After);
                        removed.UnionWith(closure.Before);
                        replace.Add(closure.Creator);
                        targets.Add(closure.Creator);
                        continue;
                    }
                }
                replace.Add(token);
            }
            targets.Add(token);
        }
        replace.UnionWith(additions);
        // A wholesale body replacement cannot simultaneously attest a
        // literal-only edit in another region of that implementation.
        foreach (var owner in changed)
            if (!replacements.Contains(owner) && replace.Contains(candidate.Definitions[candidate.BodyOwners[owner]]))
            {
                restartReason = "A replaced body also contains a separately edited literal region.";
                return null;
            }
        var rows = ImmutableDictionary.CreateBuilder<int, int>();
        foreach (var (occurrence, token) in candidate.Definitions)
            if (!additions.Contains(token) && Definitions.TryGetValue(occurrence, out var old) && !removed.Contains(old))
                rows.Add(token, old);
        if (recreated.Values.Concat(recreatedLifted.Values).Any(creator => !rows.ContainsKey(creator)))
        {
            restartReason = "The recreated closure has no retained direct creator implementation.";
            return null;
        }
        restartReason = null;
        return new(ModuleVersionId, candidate.ModuleVersionId, rows.ToImmutable(), targets.ToImmutable(), replace.ToImmutable())
        {
            AddedDefinitions = additions.ToImmutable(),
            RemovedDefinitions = removed.ToImmutable(),
            GeneratedStorage = storage.ToImmutable(),
            RecreatedClosures = recreated.ToImmutable(),
            RecreatedLiftedMethods = recreatedLifted.ToImmutable(),
        };
    }
}
