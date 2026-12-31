using DotKt.Klib.Metadata;

internal sealed record Fragment(string PackageName, PackageFragment Message)
{
    internal AttributeViewCandidate[] AttributeViews { get; init; } = [];
}

// The manifest selects the indexed table codec; no source string spelling is a discriminator.
internal static class KlibStringTables
{
    internal const string ManifestProperty = "dotkt_string_table_codec";
    internal const string Codec = "utf16le-base64-indexed";

    internal static bool EncodeIfNeeded(IReadOnlyList<Fragment> fragments)
    {
        if (!fragments.Any(fragment => fragment.Message.Strings.String.Any(HasUnpairedSurrogate)))
            return false;
        foreach (var fragment in fragments)
            EncodeIndexedTable(fragment.Message.Strings);
        return true;
    }

    internal static void EncodeIndexedTable(StringTable table)
    {
        var strings = table.String;
        var encoded = new List<int>();
        for (int index = 0; index < strings.Count; index++)
            if (HasUnpairedSurrogate(strings[index]))
            {
                encoded.Add(index);
                strings[index] = Encode(strings[index]);
            }
        // This codec reserves the final row for explicit indexes; existing source indexes never move.
        strings.Add(string.Join(',', encoded));
    }

    internal static void RestoreIndexedTable(StringTable table)
    {
        var strings = table.String;
        var indices = strings[^1];
        strings.RemoveAt(strings.Count - 1);
        if (indices.Length == 0) return;
        foreach (var position in indices.Split(','))
        {
            int index = int.Parse(position, System.Globalization.CultureInfo.InvariantCulture);
            var bytes = Convert.FromBase64String(strings[index]);
            strings[index] = string.Create(bytes.Length / 2, bytes, (chars, source) =>
            {
                for (int i = 0; i < chars.Length; i++)
                    chars[i] = (char)(source[2 * i] | (source[2 * i + 1] << 8));
            });
        }
    }

    internal static string Encode(string text)
    {
        var bytes = new byte[checked(text.Length * 2)];
        for (int index = 0; index < text.Length; index++)
        {
            bytes[index * 2] = (byte)text[index];
            bytes[index * 2 + 1] = (byte)(text[index] >> 8);
        }
        return Convert.ToBase64String(bytes);
    }

    static bool HasUnpairedSurrogate(string text)
    {
        for (int index = 0; index < text.Length; index++)
        {
            if (!char.IsSurrogate(text[index])) continue;
            if (!char.IsSurrogatePair(text, index)) return true;
            index++;
        }
        return false;
    }
}
