using DotKt.Bir;
using System.Globalization;

// Only the selected private image's .links supplies reference keys. The
// portable index is loaded only when one of its operands is needed.
internal sealed class StdlibDefinitionScope(string image, Guid module)
{
    readonly string modulePrefix = module.ToString("N") + ":";
    // The scope can outlive a failed lowering. Publish the index, not a failed read.
    readonly Lazy<StdlibLinkMap.DefinitionIndex> index = new(
        () => StdlibLinkMap.LoadDefinitions(image, module), LazyThreadSafetyMode.PublicationOnly);

    internal static DefinitionOperands PublicationOperands(IReadOnlyDictionary<string, string> definitions, StdlibDefinitionScope scope) =>
        new(definitions, scope == null ? null : scope.SelectedKey);

    StdlibDefinitionKey? SelectedKey(string identity) => TryGetKey(identity, out var key) ? key : null;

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

    internal static string Resolve(DefinitionOperand operand, StdlibDefinitionScope scope) =>
        operand.StdlibKey is { } key
            ? (scope ?? throw new InvalidDataException("No private stdlib selected for a portable operand")).Resolve(key)
            : operand.Identity!;

    string Resolve(StdlibDefinitionKey key) => index.Value.Tokens.TryGetValue(key, out var token)
        ? modulePrefix + token.ToString("X8", CultureInfo.InvariantCulture)
        : throw new InvalidDataException("Selected stdlib definition is not present in the consuming reference image");
}
