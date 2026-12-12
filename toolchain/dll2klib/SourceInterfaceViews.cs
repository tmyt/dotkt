using System.Reflection;
using System.Reflection.Metadata;
using DotKt.Bir;

// A binding declaration states a Kotlin protocol view of an existing native interface. It does not add CLR
// interfaces or methods. Keep the native declaration's own vocabulary and transport the extra source view separately.
internal sealed class SourceInterfaceViews
{
    private sealed record Binding(string Source, string Assembly, string DeclarationPath);
    private readonly Dictionary<(string Path, string Native), Binding> _views = new();

    public static SourceInterfaceViews Discover(IEnumerable<ReferenceMetadataSnapshot> references, PublicTypeCatalog types)
    {
        var declarations = new List<((string Path, string Native) Definition, Binding Binding)>();
        foreach (var input in references)
        {
            var attributes = new MetadataAttributes(input.Reader);
            string? core = null;
            var readCore = false;
            foreach (var handle in input.Reader.TypeDefinitions)
            {
                var definition = input.Reader.GetTypeDefinition(handle);
                if (!IsTopLevelProtocol(definition)) continue;
                if (attributes.Find(handle, "kotlin.clr.ClrTypeAlias") is not { StringValue: { } target } alias) continue;
                // Ref declarations retain their declared source name. A representation carrier, when present,
                // authoritatively supplies a different semantic classifier instead.
                var semantic = attributes.TypeFacts(handle)?.Representation;
                if (semantic is not null && semantic is not TypeNode.Fqn { Args: null or { Length: 0 } }) continue;
                var source = (semantic as TypeNode.Fqn)?.Name ?? Name(input.Reader, definition);
                if (source == target) continue;
                // The view names the binding declaration itself, scoped by the assembly that declares it.
                var scope = semantic is TypeNode.Fqn { ProducerRelative: not true } carrier ? carrier.DeclarationAssembly : null;
                var assembly = scope ?? attributes.ClassifierAssembly
                    ?? throw new InvalidDataException($"source view '{source}' has no declaring assembly");
                if (string.IsNullOrEmpty(alias.StringValue2) && !readCore)
                {
                    core = CoreLibrary(input, types);
                    readCore = true;
                }
                var authority = string.IsNullOrEmpty(alias.StringValue2) ? core : alias.StringValue2;
                if (authority != null
                    && types.ResolveScopedDefinition(authority, target) is { DefinitionPath: { } path } selected
                    && IsTopLevelProtocol(selected.Reader.GetTypeDefinition(selected.Handle)))
                    declarations.Add(((path, target), new Binding(source, assembly, input.Path)));
            }
        }
        var result = new SourceInterfaceViews();
        foreach (var group in declarations.GroupBy(row => row.Definition))
        {
            var bindings = group.Select(row => row.Binding).Distinct().ToArray();
            if (bindings.Length == 1) result._views[group.Key] = bindings[0];
        }
        return result;
    }

    // An omitted provider denotes the binding declaration's target core library.
    // Follow its Object reference, not a batch-wide search for a matching interface name.
    private static string? CoreLibrary(ReferenceMetadataSnapshot input, PublicTypeCatalog types)
    {
        var reader = input.Reader;
        var roots = reader.TypeReferences
            .Where(handle => {
                var reference = reader.GetTypeReference(handle);
                return reference.ResolutionScope.Kind == HandleKind.AssemblyReference
                    && reader.StringComparer.Equals(reference.Namespace, "System")
                    && reader.StringComparer.Equals(reference.Name, "Object");
            })
            .Select(handle => types.TryResolveDefinition(reader, handle, out var definition, exactAssemblyIdentity: true)
                ? definition : null)
            .OfType<ResolvedTypeDefinition>()
            .Where(root => root.Reader.IsAssembly && root.Reader.GetTypeDefinition(root.Handle).BaseType.IsNil)
            .Select(root => root.Reader.GetString(root.Reader.GetAssemblyDefinition().Name))
            .Distinct(StringComparer.Ordinal).ToArray();
        return roots.Length == 1 ? roots[0] : null;
    }

    public (string Name, string Assembly)? View(string path, string native) =>
        _views.GetValueOrDefault((path, native)) is { } binding ? (binding.Source, binding.Assembly) : null;

    public IEnumerable<string> Dependencies(string path) => _views
        .Where(view => view.Key.Path == path).Select(view => view.Value.DeclarationPath).Distinct(StringComparer.Ordinal);

    private static bool IsTopLevelProtocol(TypeDefinition definition) =>
        (definition.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public &&
        (definition.Attributes & TypeAttributes.Interface) != 0 &&
        definition.GetDeclaringType().IsNil && definition.GetGenericParameters().Count == 0;

    private static string Name(MetadataReader reader, TypeDefinition definition) =>
        string.Join('.', new[] { reader.GetString(definition.Namespace), reader.GetString(definition.Name) }
            .Where(part => part.Length != 0));
}
