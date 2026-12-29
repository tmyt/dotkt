using System.Reflection.Emit;

namespace DotKt.Build;

// A load is editable only when it was emitted from the same Kotlin occurrence
// in both builds. Neither its value nor its position can establish that fact.
internal sealed class LiteralEdits
{
    readonly HashSet<(int Method, int Before, int After)> remaining = [];

    internal static LiteralEdits Collect(EditImage previous, EditImage candidate, EditCorrespondence match)
    {
        var changes = new LiteralEdits();
        var old = previous.Documents.ToDictionary(d => d.Path);
        foreach (var doc in candidate.Documents)
        {
            var prior = old[doc.Path].Literals.ToDictionary(l => l.Path);
            foreach (var b in doc.Literals)
            {
                var a = prior.GetValueOrDefault(b.Path);
                if (a?.Value == b.Value) continue;
                if (!candidate.BodyOwners.TryGetValue((doc.Path, b.OwnerPath), out var owner))
                    throw new UnsupportedEdit("No unique owner for a changed literal.");
                int method = candidate.Definitions[owner];
                if (match.ReplacementMethods.Contains(method)) continue;
                if (a == null || !previous.LiteralLoads.TryGetValue((doc.Path, a.Path), out var before) ||
                    !candidate.LiteralLoads.TryGetValue((doc.Path, b.Path), out var after) ||
                    before.Method != previous.Definitions[owner] || after.Method != method ||
                    !changes.remaining.Add((method, before.Offset, after.Offset)))
                    throw new UnsupportedEdit("An edited literal has no unique load in the selected implementation.");
            }
        }
        return changes;
    }

    internal static bool IsConstant(short op) =>
        op == OpCodes.Ldstr.Value || op == OpCodes.Ldc_I4.Value || op == OpCodes.Ldc_I8.Value ||
        op == OpCodes.Ldc_R4.Value || op == OpCodes.Ldc_R8.Value;

    internal bool Consume(int token, short op, int oldOperand, int newOperand)
    {
        if (!IsConstant(op)) return false;
        // All five load families use one-byte opcodes, including short integer loads.
        return remaining.Remove((token, oldOperand - 1, newOperand - 1));
    }

    internal void Complete()
    {
        if (remaining.Count != 0) throw new UnsupportedEdit("A source edit is not a direct literal substitution.");
    }
}
