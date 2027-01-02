extern alias BirBackend;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Bir;
using Catalog = BirBackend::DotKt.Toolchain.ManagedReferenceCatalog;
using Universe = BirBackend::ReferenceMetadataUniverse;

internal sealed class ConsumerFrameworkReferences(string project) : IDisposable
{
    readonly Catalog catalog = Catalog.Create(StdlibOperationRoutes.CompileReferences(project), "published family comparison");
    Universe? universe;
    readonly Dictionary<(string Scope, string Name), Definition?> selected = new();

    internal readonly record struct Definition(MetadataReader Reader, EntityHandle Handle);

    internal Definition? Select(MetadataReader reader, EntityHandle handle)
    {
        // Only assembly-scoped TypeRefs are supplied by the consumer.
        var root = handle;
        while (root.Kind == HandleKind.TypeReference)
            root = reader.GetTypeReference((TypeReferenceHandle)root).ResolutionScope;
        if (root.Kind != HandleKind.AssemblyReference) return null;
        var leaf = NativeSignatureReader.NominalLeaf(reader, handle);
        if (selected.TryGetValue(leaf, out var cached)) return cached;
        var requested = new AssemblyName(leaf.Scope);
        var target = universe ??= new(catalog);
        if (!target.IsPlatformAssembly(requested.Name)) return selected[leaf] = null;
        // The ordinary resolver permits version substitution; this check
        // is directional. The target must supply the requested version or
        // higher as well as the exact scoped type (including forwarders).
        if (!catalog.TryGet(requested, out var entry) || requested.Version > entry.Identity.Version
            || target.ExactDefinition(leaf.Name, leaf.Scope) is not { } definition)
            throw new InvalidDataException($"{project}: target cannot supply framework TypeRef '{leaf.Name}' from '{leaf.Scope}'");
        if (!target.IsPlatformAssembly(definition.Assembly.GetName().Name)) return selected[leaf] = null;
        return selected[leaf] = new(target.ModuleMetadata(definition.Module), MetadataTokens.EntityHandle(definition.MetadataToken));
    }

    public void Dispose() => universe?.Dispose();
}
