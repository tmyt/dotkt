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
        foreach (var (document, a, b) in match.LiteralChanges)
        {
            int method = candidate.Definitions[candidate.BodyOwners[(document, b.OwnerPath)]];
            if (!match.CandidateToPrevious.TryGetValue(method, out var prior) ||
                !previous.LiteralLoads.TryGetValue((document, a.Path), out var before) ||
                !candidate.LiteralLoads.TryGetValue((document, b.Path), out var after) ||
                before.Method != prior || after.Method != method ||
                !changes.remaining.Add((method, before.Offset, after.Offset)))
                throw new UnsupportedEdit("An edited literal has no unique load in the selected implementation.");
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
