using System.Reflection;
using System.Reflection.Metadata;

internal sealed partial class PublicTypeCatalog
{
    private readonly record struct AwaitReceiver(string Path, TypeDefinitionHandle Handle);
    internal sealed record ConfiguredAwaitExtension(ResolvedTypeDefinition Provider, MethodDefinitionHandle Method);
    private sealed record ConfiguredAwaitCatalog(
        IReadOnlyDictionary<AwaitReceiver, List<ConfiguredAwaitExtension>> Extensions,
        IReadOnlyDictionary<string, string[]> Dependencies);

    private readonly Lazy<ConfiguredAwaitCatalog> _configuredAwaitCatalog;

    private static AwaitReceiver? AwaitReceiverOf(ResolvedTypeDefinition? type) =>
        type is { DefinitionPath: { } path } ? new(path, type.Handle) : null;

    internal IReadOnlyList<ConfiguredAwaitExtension> ConfiguredAwaitExtensionsOf(ResolvedTypeDefinition receiver) =>
        AwaitReceiverOf(receiver) is { } key && _configuredAwaitCatalog.Value.Extensions.TryGetValue(key, out var extensions)
            ? extensions : [];

    internal IReadOnlyList<string> ConfiguredAwaitDependenciesOf(string path) =>
        _configuredAwaitCatalog.Value.Dependencies.TryGetValue(path, out var dependencies) ? dependencies : [];

    // A compiler-authored configured hop can use an extension from any
    // resolved reference. Index its actual receiver TypeDef once. The same
    // index supplies dependency edges for every projection that might use
    // it (even an ambiguous/inapplicable set can later change its answer).
    private ConfiguredAwaitCatalog DiscoverConfiguredAwaitCatalog()
    {
        var extensions = new Dictionary<AwaitReceiver, List<ConfiguredAwaitExtension>>();
        var potentialUses = new HashSet<(string DeclaringPath, AwaitReceiver Receiver)>();
        foreach (var path in _assemblyPaths.Values.Distinct(StringComparer.Ordinal))
        {
            var reader = LoadAssembly(path).Reader;
            var attributes = new MetadataAttributes(reader);
            foreach (var handle in reader.MethodDefinitions)
            {
                var method = reader.GetMethodDefinition(handle);
                if ((method.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public)
                    continue;
                var extension = (method.Attributes & MethodAttributes.Static) != 0;
                if (!reader.StringComparer.Equals(method.Name, extension ? "GetAwaiter" : "ConfigureAwait"))
                    continue;
                var owner = method.GetDeclaringType();
                if (!HasProjectedVisibility(reader, owner)) continue;
                var definition = new ResolvedTypeDefinition(reader, owner, path);
                var application = new ResolvedTypeApplication(definition);
                if (extension)
                {
                    var container = reader.GetTypeDefinition(owner);
                    if ((container.Attributes & (TypeAttributes.Abstract | TypeAttributes.Sealed)) !=
                            (TypeAttributes.Abstract | TypeAttributes.Sealed) ||
                        container.GetGenericParameters().Count != 0 ||
                        !attributes.Has(handle, "System.Runtime.CompilerServices.ExtensionAttribute", requireTrust: false) ||
                        ResolveMethodSignature(reader, handle)?.ParameterTypes.Length != 1 ||
                        AwaitReceiverOf(ResolveExactMethodParameter(application, handle, 0)?.Definition) is not { } receiver)
                        continue;
                    if (!extensions.TryGetValue(receiver, out var group))
                        extensions.Add(receiver, group = []);
                    group.Add(new(definition, handle));
                }
                else if (method.GetGenericParameters().Count == 0 &&
                    ResolveMethodSignature(reader, handle)?.ParameterTypes.Length == 1 &&
                    AwaitReceiverOf(ResolveExactMethodReturn(application, handle)?.Definition) is { } receiver)
                {
                    potentialUses.Add((path, receiver));
                }
            }
        }
        var dependencies = potentialUses.GroupBy(use => use.DeclaringPath, StringComparer.Ordinal).ToDictionary(group => group.Key,
            group => group.SelectMany(use => extensions.GetValueOrDefault(use.Receiver) ?? [])
                .Select(candidate => candidate.Provider.DefinitionPath!)
                .Where(path => path != group.Key)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        return new(extensions, dependencies);
    }
}
