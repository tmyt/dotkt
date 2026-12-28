using System.Collections.Immutable;

namespace DotKt.Build;

/// <summary>Source correspondence only, not permission to apply a patch.
/// Check selected definitions, operands and the complete physical diff before emission.</summary>
public sealed record EditCorrespondence(Guid PreviousModule, Guid CandidateModule,
    ImmutableDictionary<int, int> CandidateToPrevious, ImmutableHashSet<int> ChangedCandidateMethods);

public sealed partial record EditImage
{
    /// <summary>Match literal edits within one compilation plan. An unsupported edit has no partial result.</summary>
    public EditCorrespondence? Match(EditImage candidate, out string? restartReason)
    {
        var changed = new HashSet<(string Document, string Owner)>();
        var documents = Documents.ToDictionary(d => d.Path, StringComparer.Ordinal);
        restartReason = "The set of source documents changed.";
        if (documents.Count != candidate.Documents.Length) return null;
        foreach (var next in candidate.Documents)
        {
            if (!documents.Remove(next.Path, out var previous)) return null;
            if (previous.SyntaxSha256 != next.SyntaxSha256 || previous.Literals.Length != next.Literals.Length)
            {
                restartReason = $"The source structure changed in {next.Path}.";
                return null;
            }
            // Structural paths are comparable only after the compiler has proven
            // identical syntax (including token kinds and non-editable text).
            foreach (var (a, b) in previous.Literals.Zip(next.Literals))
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
        foreach (var owner in changed)
        {
            if (!BodyOwners.TryGetValue(owner, out var old) || !candidate.BodyOwners.TryGetValue(owner, out var current)
                || old != current)
            {
                restartReason = $"No unique implementation for the edited body in {owner.Document} at {owner.Owner}.";
                return null;
            }
            targets.Add(candidate.Definitions[current]);
        }
        restartReason = null;
        return new(ModuleVersionId, candidate.ModuleVersionId, rows.ToImmutable(), targets.ToImmutable());
    }
}
