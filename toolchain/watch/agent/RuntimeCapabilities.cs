using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DotKt.Watch;

internal static class RuntimeCapabilities
{
    static readonly IReadOnlySet<string> Available = Read();

    internal static string? Rejection(MetadataReader delta) => Rejection(delta, Available);

    internal static string? Rejection(MetadataReader delta, IReadOnlySet<string> available)
    {
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        Require("Baseline");
        // Check the operations the writer actually issued. Deliberately
        // conservative: a generated TypeDef may also bring fields and methods,
        // and any CustomAttribute row needs attribute support.
        foreach (var entry in delta.GetEditAndContinueLogEntries())
        {
            switch (entry.Operation)
            {
                case EditAndContinueOperation.Default:
                    if (entry.Handle.Kind == HandleKind.TypeDefinition) Require("NewTypeDefinition");
                    if (entry.Handle.Kind == HandleKind.CustomAttribute) Require("ChangeCustomAttributes");
                    break;
                case EditAndContinueOperation.AddMethod:
                case EditAndContinueOperation.AddParameter:
                case EditAndContinueOperation.AddProperty:
                    Require("AddMethodToExistingType");
                    break;
                case EditAndContinueOperation.AddField:
                    Require("AddInstanceFieldToExistingType");
                    break;
                default:
                    return $"The update uses unsupported EnC operation {entry.Operation}.";
            }
        }
        return missing.Count == 0 ? null : $"The runtime does not report required Hot Reload capabilities: {string.Join(", ", missing)}.";

        void Require(string capability)
        {
            if (!available.Contains(capability)) missing.Add(capability);
        }
    }

    static IReadOnlySet<string> Read()
    {
        try
        {
            // The .NET 10 CoreCLR capability query used by the Hot Reload host
            // is not public. Never infer capabilities from the runtime version.
            var method = typeof(MetadataUpdater).GetMethod("GetCapabilities", BindingFlags.NonPublic | BindingFlags.Static,
                binder: null, types: Type.EmptyTypes, modifiers: null);
            if (method?.ReturnType == typeof(string) && method.Invoke(null, null) is string capabilities)
                return capabilities.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception error) when (error is MemberAccessException or TargetInvocationException or AmbiguousMatchException or NotSupportedException)
        {
            // Fail closed if the runtime's fixed capability API is unavailable.
        }
        return new HashSet<string>(StringComparer.Ordinal);
    }
}
