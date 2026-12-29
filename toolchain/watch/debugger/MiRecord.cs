using System.Globalization;
using System.Text;

namespace DotKt.Debugger;

// MI tuples are named members, but lists can hold values or named results
// (stack=[frame={...},frame={...}]). Do not split them on commas or scan text
// for frame identities: display names and user output are quoted values.
internal sealed record MiValue(string? Text, IReadOnlyList<(string? Name, MiValue Value)>? Items)
{
    internal MiValue? Property(string key)
    {
        var matches = Items?.Where(item => item.Name == key).Select(item => item.Value).Take(2).ToArray();
        return matches?.Length switch { null or 0 => null, 1 => matches[0], _ => throw new FormatException($"Duplicate MI field {key}.") };
    }

    internal string String(string name) => Property(name)?.Text ?? throw new FormatException($"Missing MI string {name}.");
    internal IReadOnlyList<(string? Name, MiValue Value)> List(string name) =>
        Property(name)?.Items ?? throw new FormatException($"Missing MI list {name}.");
}

internal sealed record MiRecord(int? Token, char Kind, string Name, MiValue Fields, string Raw)
{
    internal static MiRecord? Parse(string line)
    {
        var parser = new Parser(line);
        return parser.Read();
    }

    internal static string Quote(string value)
    {
        if (value.Any(char.IsControl)) throw new ArgumentException("MI arguments cannot contain control characters.");
        return "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    sealed class Parser(string line)
    {
        int index;
        char Peek => index < line.Length ? line[index] : '\0';
        bool Eat(char c)
        {
            if (Peek != c) return false;
            ++index;
            return true;
        }

        internal MiRecord? Read()
        {
            while (char.IsAsciiDigit(Peek)) ++index;
            int? id = index == 0 ? null : int.Parse(line.AsSpan(0, index), CultureInfo.InvariantCulture);
            char kind = Peek;
            if (kind is not ('=' or '^' or '*')) return null;
            ++index;
            var name = Identifier();
            var values = new List<(string?, MiValue)>();
            while (Eat(',')) values.Add(Member(0));
            if (index != line.Length) throw Invalid();
            return new(id, kind, name, new(null, values), line);
        }

        string Identifier()
        {
            int start = index;
            while (char.IsAsciiLetterOrDigit(Peek) || Peek is '_' or '-') ++index;
            return index != start ? line[start..index] : throw Invalid();
        }

        (string?, MiValue) Member(int depth)
        {
            if (Peek is '"' or '{' or '[') return (null, Value(depth));
            var name = Identifier();
            if (!Eat('=')) throw Invalid();
            return (name, Value(depth));
        }

        MiValue Value(int depth)
        {
            if (depth > 32) throw Invalid();
            if (Eat('"')) return new(Quoted(), null);
            char closing = Eat('{') ? '}' : Eat('[') ? ']' : throw Invalid();
            var values = new List<(string?, MiValue)>();
            if (Eat(closing)) return new(null, values);
            do { values.Add(Member(depth + 1)); } while (Eat(','));
            if (!Eat(closing)) throw Invalid();
            return new(null, values);
        }

        string Quoted()
        {
            var text = new StringBuilder();
            while (index < line.Length)
            {
                char c = line[index++];
                if (c == '"') return text.ToString();
                if (c != '\\') { text.Append(c); continue; }
                if (index >= line.Length) throw Invalid();
                c = line[index++];
                text.Append(c switch
                {
                    'n' => '\n', 'r' => '\r', 't' => '\t', 'b' => '\b', 'f' => '\f', 'v' => '\v',
                    'a' => '\a', '\\' or '"' or '\'' or '?' => c,
                    >= '0' and <= '7' => Octal(c - '0'),
                    _ => throw Invalid(),
                });
            }
            throw Invalid();
        }

        char Octal(int first)
        {
            for (int i = 0; i < 2 && Peek is >= '0' and <= '7'; i++) first = first * 8 + (line[index++] - '0');
            return (char)first;
        }

        static FormatException Invalid() => new("Malformed NetCoreDbg MI output.");
    }
}
