using System.Globalization;
using System.Reflection.Metadata;
using System.Security.Cryptography;
using System.Text;

// A key names one compiler-selected definition, independently of either image's row allocation.
internal readonly record struct StdlibDefinitionKey(Guid First, Guid Last)
{
    internal const int Size = 32;

    internal static StdlibDefinitionKey FromBytes(ReadOnlySpan<byte> bytes) =>
        new(new Guid(bytes[..16]), new Guid(bytes[16..]));

    internal void WriteBytes(Span<byte> bytes)
    {
        First.TryWriteBytes(bytes[..16]);
        Last.TryWriteBytes(bytes[16..]);
    }

    internal string TokenText()
    {
        Span<byte> digest = stackalloc byte[Size];
        WriteBytes(digest);
        return Convert.ToHexString(digest);
    }

    internal static StdlibDefinitionKey FromCompilerKey(HandleKind kind, string key)
    {
        var bytes = new byte[1 + Encoding.UTF8.GetByteCount(key)];
        bytes[0] = (byte)kind;
        Encoding.UTF8.GetBytes(key, bytes.AsSpan(1));
        Span<byte> digest = stackalloc byte[Size];
        SHA256.HashData(bytes, digest);
        return FromBytes(digest);
    }
}

// Only the selected private image's .links supplies reference keys. Loading
// is lazy: an executable that has no such operands needs no stdlib sidecar.
internal sealed class StdlibDefinitionScope(string image, Guid module)
{
    readonly string modulePrefix = module.ToString("N") + ":";
    readonly Lazy<StdlibLinkMap.DefinitionIndex> index = new(() => StdlibLinkMap.LoadDefinitions(image, module));

    internal bool TryGetKey(string selected, out StdlibDefinitionKey key)
    {
        key = default;
        if (selected.Length != 41 || !selected.StartsWith(modulePrefix, StringComparison.OrdinalIgnoreCase))
            return false;
        if (int.TryParse(selected.AsSpan(modulePrefix.Length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var token)
            && index.Value.Keys.TryGetValue(token, out key))
            return true;
        throw new InvalidDataException($"No stdlib definition key for selected private definition '{selected}'");
    }

    internal string Resolve(StdlibDefinitionKey key) => index.Value.Tokens.TryGetValue(key, out var token)
        ? modulePrefix + token.ToString("X8", CultureInfo.InvariantCulture)
        : throw new InvalidDataException("Selected stdlib definition is not present in the consuming reference image");
}
