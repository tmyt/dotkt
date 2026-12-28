using System.Globalization;
using System.Reflection.Emit;

namespace DotKt.Build;

// The first update kind admits only a one-to-one set of literal substitutions
// inside already-selected bodies. Not every changing compiler constant is a
// literal. A folded expression, additional generated change or missing body is
// not a partial success.
internal sealed class LiteralEdits
{
    readonly Dictionary<(int Method, bool Text, string Before, string After), int> remaining = [];

    internal static LiteralEdits Collect(EditImage previous, EditImage candidate)
    {
        var changes = new LiteralEdits();
        var old = previous.Documents.ToDictionary(d => d.Path);
        foreach (var doc in candidate.Documents)
        {
            foreach (var (a, b) in old[doc.Path].Literals.Zip(doc.Literals))
            {
                if (a.Value == b.Value) continue;
                var owner = candidate.BodyOwners[(doc.Path, b.OwnerPath)];
                int method = candidate.Definitions[owner];
                var key = (method, b.Kind == "string-part", a.Value, b.Value);
                changes.remaining[key] = changes.remaining.GetValueOrDefault(key) + 1;
            }
        }
        return changes;
    }

    internal bool Accept(int token, short operation, object before, object after)
    {
        bool text = operation == OpCodes.Ldstr.Value;
        if (!text && operation != OpCodes.Ldc_I4.Value && operation != OpCodes.Ldc_I8.Value &&
            operation != OpCodes.Ldc_R4.Value && operation != OpCodes.Ldc_R8.Value) return false;
        string Format(object value)
        {
            if (operation == OpCodes.Ldc_R4.Value)
                return BitConverter.Int32BitsToSingle((int)value).ToString("R", CultureInfo.InvariantCulture);
            if (operation == OpCodes.Ldc_R8.Value)
                return BitConverter.Int64BitsToDouble((long)value).ToString("R", CultureInfo.InvariantCulture);
            return Convert.ToString(value, CultureInfo.InvariantCulture)!;
        }

        var key = (token, text, Format(before), Format(after));
        if (!remaining.TryGetValue(key, out int count)) return false;
        if (count == 1) remaining.Remove(key);
        else remaining[key] = count - 1;
        return true;
    }

    internal void Complete()
    {
        if (remaining.Count != 0) throw new UnsupportedEdit("A source edit is not a direct literal substitution.");
    }
}
