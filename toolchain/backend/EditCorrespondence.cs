using System.Collections.Immutable;

namespace DotKt.Build;

/// <summary>Source correspondence only, not permission to apply a patch.
/// Check selected definitions, operands and the complete physical diff before emission.</summary>
public sealed record EditCorrespondence(Guid PreviousModule, Guid CandidateModule,
    ImmutableDictionary<int, int> CandidateToPrevious, ImmutableHashSet<int> ChangedCandidateMethods,
    ImmutableHashSet<int> ReplacementMethods);

public sealed partial record EditImage
{
    /// <summary>Match complete body edits within one compilation plan. An unsupported edit has no partial result.</summary>
    public EditCorrespondence? Match(EditImage candidate, out string? restartReason)
    {
        var changed = new HashSet<(string Document, string Owner)>();
        var replacements = new HashSet<(string Document, string Owner)>();
        var documents = Documents.ToDictionary(d => d.Path, StringComparer.Ordinal);
        restartReason = "The set of source documents changed.";
        if (documents.Count != candidate.Documents.Length) return null;
        foreach (var next in candidate.Documents)
        {
            if (!documents.Remove(next.Path, out var previous)) return null;
            if (previous.SyntaxSha256 != next.SyntaxSha256 || previous.Literals.Length != next.Literals.Length)
            {
                restartReason = $"The declaration or closure structure changed in {next.Path}.";
                if (previous.SurfaceSha256 != next.SurfaceSha256 || previous.Bodies.Length != next.Bodies.Length)
                    return null;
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

        var rows = ImmutableDictionary.CreateBuilder<int, int>();
        foreach (var (occurrence, token) in candidate.Definitions)
            if (Definitions.TryGetValue(occurrence, out var old)) rows.Add(token, old);

        var targets = ImmutableHashSet.CreateBuilder<int>();
        var replace = ImmutableHashSet.CreateBuilder<int>();
        foreach (var owner in changed)
        {
            if (!BodyOwners.TryGetValue(owner, out var old) || !candidate.BodyOwners.TryGetValue(owner, out var current)
                || old != current)
            {
                restartReason = $"No unique implementation for the edited body in {owner.Document} at {owner.Owner}.";
                return null;
            }
            int token = candidate.Definitions[current];
            if (replacements.Contains(owner))
            {
                restartReason = $"No stable body and capture contract for {owner.Document} at {owner.Owner}.";
                // The owner of an inlined region is its unique consuming
                // implementation, not a method at the region's syntax path.
                var implementation = (current.Document, current.Path);
                if (current.Kind == BirDefinitionOriginKind.ClosureInvoke &&
                    (!Environments.TryGetValue(implementation, out var before) ||
                     !candidate.Environments.TryGetValue(implementation, out var after) ||
                     !before.SequenceEqual(after))) return null;
                replace.Add(token);
            }
            targets.Add(token);
        }
        // A wholesale body replacement cannot simultaneously attest a
        // literal-only edit in another region of that implementation.
        foreach (var owner in changed)
            if (!replacements.Contains(owner) && replace.Contains(candidate.Definitions[candidate.BodyOwners[owner]]))
            {
                restartReason = "A replaced body also contains a separately edited literal region.";
                return null;
            }
        restartReason = null;
        return new(ModuleVersionId, candidate.ModuleVersionId, rows.ToImmutable(), targets.ToImmutable(), replace.ToImmutable());
    }
}
