using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotKt.Bir;

internal sealed record PublicTypeCatalogEntry(
    string AssemblyName,
    string MetadataName,
    bool IsPublic,
    bool IsInterface,
    string AssemblyPath);

internal sealed record ResolvedTypeDefinition(
    MetadataReader Reader,
    TypeDefinitionHandle Handle,
    string? DefinitionPath = null);

internal sealed record ResolvedTypeApplication(
    ResolvedTypeDefinition Definition,
    ImmutableArray<ResolvedTypeApplication?> Arguments = default);

internal readonly record struct PublicTypeSurface(
    bool IsPublic,
    bool IsInterface,
    ImmutableArray<bool> TypeArguments);

// InterfaceImpl rows may name a TypeRef, or a TypeSpec whose generic arguments name TypeRefs.
// Resolve those references against the complete MSBuild reference universe before publishing a
// Kotlin supertype: Kotlin has no surface spelling for a CLR interface edge containing an
// inaccessible classifier.
internal sealed partial class PublicTypeCatalog : IDisposable
{
    private readonly Dictionary<string, PublicTypeCatalogEntry> _entries;
    private readonly Dictionary<string, string> _assemblyPaths;
    private readonly ConcurrentDictionary<string, Lazy<LoadedAssembly>> _loaded =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(MetadataReader Reader, TypeReferenceHandle Handle), ResolvedTypeDefinition?> _exactReferences = new();
    private readonly IReadOnlyDictionary<string, string[]> _directDependencies;

    private PublicTypeCatalog(
        IEnumerable<PublicTypeCatalogEntry> entries,
        IReadOnlyDictionary<string, string> assemblyPaths,
        IReadOnlyDictionary<string, string[]>? directDependencies = null)
    {
        _entries = new Dictionary<string, PublicTypeCatalogEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var key = Key(entry.AssemblyName, entry.MetadataName);
            if (_entries.TryGetValue(key, out var existing) &&
                (existing.IsPublic != entry.IsPublic || existing.IsInterface != entry.IsInterface))
                throw new InvalidOperationException(
                    $"type '{entry.MetadataName}' has conflicting shapes in assembly '{entry.AssemblyName}'");
            _entries[key] = entry;
        }
        _assemblyPaths = new Dictionary<string, string>(assemblyPaths, StringComparer.Ordinal);
        _directDependencies = directDependencies
            ?? new Dictionary<string, string[]>(StringComparer.Ordinal);
        _configuredAwaitCatalog = new(DiscoverConfiguredAwaitCatalog);
    }

    public static PublicTypeCatalog Discover(IEnumerable<ReferenceMetadataSnapshot> inputs)
    {
        var assemblies = inputs.ToArray();
        var entries = new List<PublicTypeCatalogEntry>();
        var assemblyPaths = new Dictionary<string, string>(StringComparer.Ordinal);
        var forwarders = new List<(string ForwardingAssembly, string TargetAssembly, string MetadataName)>();
        foreach (var assembly in assemblies)
        {
            var path = assembly.Path;
            var md = assembly.Reader;
            if (!md.IsAssembly) continue;
            var assemblyName = AssemblyName(md);
            assemblyPaths[assemblyName] = path;
            foreach (var handle in md.TypeDefinitions)
            {
                var definition = md.GetTypeDefinition(handle);
                entries.Add(new PublicTypeCatalogEntry(
                    assemblyName,
                    DefinitionName(md, handle),
                    HasProjectedVisibility(md, handle),
                    (definition.Attributes & TypeAttributes.Interface) != 0,
                    path));
            }
            foreach (var handle in md.ExportedTypes)
            {
                var exported = md.GetExportedType(handle);
                const TypeAttributes Forwarder = (TypeAttributes)0x00200000;
                // A type forwarder is exported by definition. Real facade rows carry tdForwarder
                // without a TypeAttributes visibility bit (for example netstandard and mscorlib),
                // so requiring Public here makes the entire forwarder graph unreachable.
                if ((exported.Attributes & Forwarder) == 0)
                    continue;
                var targetAssembly = ExportedAssemblyName(md, handle);
                if (targetAssembly is not null)
                    forwarders.Add((assemblyName, targetAssembly, ExportedName(md, handle)));
            }
        }

        var all = new PublicTypeCatalog(entries, assemblyPaths);
        // Propagate definitions through the forwarder graph once per newly reachable alias. This is the same fixed
        // point as rebuilding a complete (assembly, root) index every round, but its work is proportional to actual
        // definitions and aliases rather than definitions multiplied by the longest facade chain.
        var forwardersByTargetRoot = forwarders
            .GroupBy(forwarder => (forwarder.TargetAssembly, RootName(forwarder.MetadataName)))
            .ToDictionary(group => group.Key, group => group.ToArray());
        var pending = new Queue<PublicTypeCatalogEntry>(all._entries.Values);
        while (pending.TryDequeue(out var target))
        {
            if (!forwardersByTargetRoot.TryGetValue(
                    (target.AssemblyName, RootName(target.MetadataName)),
                    out var matchingForwarders))
                continue;
            foreach (var forwarder in matchingForwarders)
            {
                if (!StringComparer.Ordinal.Equals(target.MetadataName, forwarder.MetadataName) &&
                    !target.MetadataName.StartsWith(forwarder.MetadataName + "+", StringComparison.Ordinal))
                    continue;
                var alias = target with { AssemblyName = forwarder.ForwardingAssembly };
                var key = Key(alias.AssemblyName, alias.MetadataName);
                if (all._entries.TryGetValue(key, out var existing))
                {
                    if (existing.IsPublic != alias.IsPublic || existing.IsInterface != alias.IsInterface)
                        throw new InvalidOperationException(
                            $"type '{alias.MetadataName}' has conflicting shapes in assembly '{alias.AssemblyName}'");
                    continue;
                }
                all._entries.Add(key, alias);
                pending.Enqueue(alias);
            }
        }
        var dependencies = all.BuildDirectDependencies(assemblies);
        return new PublicTypeCatalog(
            all._entries.Values,
            all._assemblyPaths,
            dependencies);
    }

    public IReadOnlyList<string> DirectDependenciesOf(string input)
    {
        input = Path.GetFullPath(input);
        return _directDependencies.TryGetValue(input, out var dependencies)
            ? dependencies
            : Array.Empty<string>();
    }

    private IReadOnlyDictionary<string, string[]> BuildDirectDependencies(
        IEnumerable<ReferenceMetadataSnapshot> inputs)
    {
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var assemblyPaths = _assemblyPaths.Values.ToHashSet(StringComparer.Ordinal);
        foreach (var input in inputs.Where(input => assemblyPaths.Contains(input.Path)))
        {
            var path = input.Path;
            var dependencies = new HashSet<string>(StringComparer.Ordinal);
            foreach (var reference in input.TypeReferences)
            {
                var referencedAssembly = reference.AssemblyName;
                if (referencedAssembly is not null &&
                    _assemblyPaths.TryGetValue(referencedAssembly, out var referencedPath) &&
                    !StringComparer.Ordinal.Equals(referencedPath, path))
                    dependencies.Add(referencedPath);
                var definitionPath = referencedAssembly is not null &&
                    _entries.TryGetValue(Key(referencedAssembly, reference.MetadataName), out var entry)
                    ? entry.AssemblyPath
                    : null;
                if (definitionPath is not null && !StringComparer.Ordinal.Equals(definitionPath, path))
                    dependencies.Add(definitionPath);
            }
            // An ImplMap has no TypeRef to its projected platform annotation. Keep that provider in the cache
            // graph even when the import's signature and declaring class mention only core types.
            if (input.Reader.MethodDefinitions.Any(handle =>
                (input.Reader.GetMethodDefinition(handle).Attributes & MethodAttributes.PinvokeImpl) != 0))
            {
                var contract = NativePseudoAnnotation.InteropContractAssembly;
                if (_assemblyPaths.TryGetValue(contract, out var provider) && provider != path) dependencies.Add(provider);
                foreach (var name in new[] { "DllImportAttribute", "CallingConvention", "CharSet" })
                    if (_entries.TryGetValue(Key(contract, contract + "." + name), out var selected) && selected.AssemblyPath != path)
                        dependencies.Add(selected.AssemblyPath);
            }
            result[path] = dependencies
                .OrderBy(dependency => dependency, StringComparer.Ordinal)
                .ToArray();
        }
        return result;
    }

    public PublicTypeSurface Surface(
        MetadataReader reader,
        EntityHandle handle,
        ImmutableArray<bool> genericTypeArguments = default)
    {
        var provider = new SurfaceProvider(this);
        var surface = handle.Kind switch
        {
            HandleKind.TypeDefinition => provider.GetTypeFromDefinition(
                reader, (TypeDefinitionHandle)handle, 0),
            HandleKind.TypeReference => provider.GetTypeFromReference(
                reader, (TypeReferenceHandle)handle, 0),
            HandleKind.TypeSpecification => reader.GetTypeSpecification((TypeSpecificationHandle)handle)
                .DecodeSignature(provider, genericTypeArguments),
            _ => default,
        };
        return surface;
    }

    public bool IsPublicInterface(MetadataReader reader, EntityHandle handle)
    {
        var surface = Surface(reader, handle);
        return surface.IsPublic && surface.IsInterface;
    }

    public bool TryResolveDefinition(
        MetadataReader reader,
        EntityHandle handle,
        out ResolvedTypeDefinition resolved,
        string? definitionPath = null,
        bool exactAssemblyIdentity = false)
    {
        ResolvedTypeDefinition? value = handle.Kind switch
        {
            HandleKind.TypeDefinition => new(reader, (TypeDefinitionHandle)handle, definitionPath),
            HandleKind.TypeReference => exactAssemblyIdentity
                ? ResolveExactReference(reader, (TypeReferenceHandle)handle)
                : ResolveDefinition(reader, (TypeReferenceHandle)handle),
            HandleKind.TypeSpecification => reader.GetTypeSpecification((TypeSpecificationHandle)handle)
                .DecodeSignature(new DefinitionProvider(this, definitionPath, exactAssemblyIdentity), genericContext: default)?.Definition,
            _ => null,
        };
        resolved = value!;
        return value is not null;
    }

    public bool TryResolveMethodReturnDefinition(
        MetadataReader reader,
        MethodDefinitionHandle method,
        out ResolvedTypeDefinition resolved,
        string? definitionPath = null)
    {
        // Resolve the signature's scoped nominal identity, before Kotlin naming or substitution.
        var value = reader.GetMethodDefinition(method)
            .DecodeSignature(new DefinitionProvider(this, definitionPath), genericContext: default)
            .ReturnType?.Definition;
        resolved = value!;
        return value is not null;
    }

    internal ResolvedTypeApplication? ResolveExactApplication(ResolvedTypeApplication owner, EntityHandle handle)
    {
        var (reader, _, path) = owner.Definition;
        var provider = new DefinitionProvider(this, path, exactAssemblyIdentity: true);
        return handle.Kind switch
        {
            HandleKind.TypeDefinition => provider.GetTypeFromDefinition(reader, (TypeDefinitionHandle)handle, 0),
            HandleKind.TypeReference => provider.GetTypeFromReference(reader, (TypeReferenceHandle)handle, 0),
            HandleKind.TypeSpecification => reader.GetTypeSpecification((TypeSpecificationHandle)handle)
                .DecodeSignature(provider, owner.Arguments),
            _ => null,
        };
    }

    internal ResolvedTypeApplication? ResolveExactMethodReturn(ResolvedTypeApplication owner, MethodDefinitionHandle method)
    {
        var (reader, _, path) = owner.Definition;
        return reader.GetMethodDefinition(method)
            .DecodeSignature(new DefinitionProvider(this, path, exactAssemblyIdentity: true), owner.Arguments)
            .ReturnType;
    }

    internal ResolvedTypeApplication? ResolveExactMethodParameter(
        ResolvedTypeApplication owner, MethodDefinitionHandle method, int index)
    {
        var (reader, _, path) = owner.Definition;
        var parameters = reader.GetMethodDefinition(method)
            .DecodeSignature(new DefinitionProvider(this, path, exactAssemblyIdentity: true), owner.Arguments)
            .ParameterTypes;
        return index >= 0 && index < parameters.Length ? parameters[index] : null;
    }

    internal MethodSignature<TypeNode>? ResolveMethodSignature(MetadataReader reader, MethodDefinitionHandle method,
        TypeNode[]? typeArguments = null, TypeNode[]? methodArguments = null)
    {
        try
        {
            return NativeSignatureReader.ResolvedDeclaration(reader, method, ResolveSignatureDefinition, typeArguments, methodArguments);
        }
        catch (UnresolvedSignatureType) { return null; }
    }

    internal TypeNode? ResolveTypeSignature(MetadataReader reader, EntityHandle type, TypeNode[]? typeArguments,
        TypeNode[]? methodArguments = null)
    {
        try { return NativeSignatureReader.ResolvedType(reader, type, ResolveSignatureDefinition, typeArguments, methodArguments); }
        catch (UnresolvedSignatureType) { return null; }
    }

    private TypeNode.Fqn ResolveSignatureDefinition(MetadataReader source, EntityHandle handle)
    {
        var (reader, definitionHandle) = handle.Kind switch
        {
            HandleKind.TypeDefinition => (source, (TypeDefinitionHandle)handle),
            HandleKind.TypeReference when ResolveExactReference(source, (TypeReferenceHandle)handle) is { } definition =>
                (definition.Reader, definition.Handle),
            _ => throw new UnresolvedSignatureType(),
        };
        var (scope, name) = NativeSignatureReader.NominalLeaf(reader, definitionHandle);
        return new TypeNode.Fqn(name) { Assembly = scope };
    }

    private sealed class UnresolvedSignatureType : Exception;

    internal ResolvedTypeDefinition? ResolveScopedDefinition(string assemblyName, string name)
    {
        if (!_entries.TryGetValue(Key(assemblyName, name), out var entry)
            || !_assemblyPaths.TryGetValue(assemblyName, out var path)) return null;
        if (path == entry.AssemblyPath) return ResolveDefinition(entry);
        var reader = LoadAssembly(path).Reader;
        return ResolveExactForwardingPath(entry, reader, ForwardedAssembly(reader, RootName(name)), [path]);
    }

    internal ResolvedTypeDefinition? ResolveScopedIdentity(string scope, string name)
    {
        if (scope.StartsWith("module:", StringComparison.Ordinal)) return null;
        var requested = new AssemblyName(scope);
        if (requested.Name is not { } assembly || !_assemblyPaths.TryGetValue(assembly, out var path)) return null;
        var selected = LoadAssembly(path).Reader.GetAssemblyDefinition().GetAssemblyName();
        // Like an exact TypeRef, a key can use the compile set's version, but
        // cannot use a namesake with a different signing identity or culture.
        requested.Version = selected.Version;
        return StringComparer.OrdinalIgnoreCase.Equals(requested.FullName, selected.FullName)
            ? ResolveScopedDefinition(assembly, name) : null;
    }

    internal bool SameScopedDefinition(string name, string left, string right) =>
        ResolveScopedIdentity(left, name) is { } a && ResolveScopedIdentity(right, name) is { } b
        && a.Handle == b.Handle && a.Reader.GetGuid(a.Reader.GetModuleDefinition().Mvid) ==
            b.Reader.GetGuid(b.Reader.GetModuleDefinition().Mvid);

    private ResolvedTypeDefinition? CoreDefinition(MetadataReader reader, string name) => ResolveScopedDefinition(
        _coreLibraries.GetOrAdd(reader, static (key, catalog) => catalog.CoreLibraryScope(key), this), name);

    // The name denotes a role only on the actual core TypeDef. In particular,
    // a TypeRef already naming a different assembly must remain nominal.
    internal bool IsCoreType(MetadataReader reader, EntityHandle handle, string name)
    {
        if (handle.IsNil || (handle.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference
                && NativeSignatureReader.NominalLeaf(reader, handle).Name != name)
            || !TryResolveDefinition(reader, handle, out var selected, exactAssemblyIdentity: true)
            || NativeSignatureReader.NominalLeaf(selected.Reader, selected.Handle).Name != name
            || CoreDefinition(reader, name) is not { } core)
            return false;
        return selected.Handle == core.Handle
            && AssemblyName(selected.Reader) == AssemblyName(core.Reader)
            && selected.Reader.GetGuid(selected.Reader.GetModuleDefinition().Mvid)
                == core.Reader.GetGuid(core.Reader.GetModuleDefinition().Mvid);
    }

    // ECMA-335 signature atoms without a TypeRef belong to the defining core library.
    internal ResolvedTypeDefinition ResolveCoreSignatureType(MetadataReader reader, string name) =>
        CoreDefinition(reader, name) ?? throw new InvalidDataException(
            $"core type '{name}' of '{ReaderName(reader)}' has no declaration");

    // ImplMap's pseudo-attribute is also implicit, but its definition can live in the target interop contract.
    internal ResolvedTypeDefinition ResolvePlatformInteropType(MetadataReader reader, string name) =>
        CoreDefinition(reader, name) ?? ResolveScopedDefinition(NativePseudoAnnotation.InteropContractAssembly, name)
        ?? throw new InvalidDataException($"platform interop type '{name}' of '{ReaderName(reader)}' has no declaration");

    private readonly ConcurrentDictionary<MetadataReader, string> _coreLibraries = new(ReferenceEqualityComparer.Instance);

    private string CoreLibraryScope(MetadataReader reader)
    {
        var candidates = reader.AssemblyReferences
            .Select(handle => reader.GetString(reader.GetAssemblyReference(handle).Name))
            .Prepend(ReaderName(reader))
            .Where(name => name is not null)
            .Select(name => (Name: name!, Root: ResolveScopedDefinition(name!, "System.Object")))
            .Where(candidate => candidate.Root is { } root && IsHierarchyRoot(root))
            .GroupBy(candidate => candidate.Root!.DefinitionPath, StringComparer.Ordinal)
            .ToArray();
        if (candidates.Length != 1)
            throw new InvalidDataException(
                $"'{ReaderName(reader)}' must reference exactly one core library; found {candidates.Length}");
        // A facade that forwards Object need not forward any other core signature type.
        return AssemblyName(candidates[0].First().Root!.Reader);
    }

    internal static bool IsHierarchyRoot(ResolvedTypeDefinition definition)
    {
        var row = definition.Reader.GetTypeDefinition(definition.Handle);
        return row.BaseType.IsNil && (row.Attributes & TypeAttributes.Interface) == 0;
    }

    internal bool DefinesCoreLibrary(MetadataReader reader) => reader.IsAssembly
        && ResolveScopedDefinition(AssemblyName(reader), "System.Object") is { } root
        && AssemblyName(root.Reader) == AssemblyName(reader)
        && root.Reader.GetGuid(root.Reader.GetModuleDefinition().Mvid) == reader.GetGuid(reader.GetModuleDefinition().Mvid)
        && IsHierarchyRoot(root);

    private static string? ReaderName(MetadataReader reader) =>
        reader.IsAssembly ? reader.GetString(reader.GetAssemblyDefinition().Name) : null;

    public void Dispose()
    {
        _exactReferences.Clear();
        foreach (var assembly in _loaded.Values)
            if (assembly.IsValueCreated)
                assembly.Value.Dispose();
        _loaded.Clear();
    }

    private PublicTypeSurface Resolve(MetadataReader reader, TypeReferenceHandle handle)
    {
        var entry = ResolveEntry(reader, handle);
        if (entry is null)
            throw new InvalidDataException(
                $"public-type catalog cannot resolve '{ReferenceName(reader, handle)}' from assembly " +
                $"'{ReferenceAssemblyName(reader, handle) ?? "<unknown>"}'; pass the complete resolved reference set");
        return new PublicTypeSurface(entry.IsPublic, entry.IsInterface, []);
    }

    private PublicTypeCatalogEntry? ResolveEntry(MetadataReader reader, TypeReferenceHandle handle)
    {
        var assemblyName = ReferenceAssemblyName(reader, handle);
        return ResolveEntry(reader, handle, assemblyName);
    }

    private PublicTypeCatalogEntry? ResolveEntry(
        MetadataReader reader,
        TypeReferenceHandle handle,
        string? assemblyName)
    {
        return assemblyName is not null &&
            _entries.TryGetValue(Key(assemblyName, ReferenceName(reader, handle)), out var entry)
            ? entry
            : null;
    }

    private ResolvedTypeDefinition? ResolveDefinition(MetadataReader reader, TypeReferenceHandle handle) =>
        ResolveEntry(reader, handle) is { } entry ? ResolveDefinition(entry) : null;

    private ResolvedTypeDefinition? ResolveExactReference(MetadataReader reader, TypeReferenceHandle handle) =>
        _exactReferences.GetOrAdd((reader, handle), static (key, catalog) =>
            catalog.ResolveExactReferenceCore(key.Reader, key.Handle), this);

    private ResolvedTypeDefinition? ResolveExactReferenceCore(MetadataReader reader, TypeReferenceHandle handle)
    {
        if (ResolveEntry(reader, handle) is not { } entry) return null;
        var scope = reader.GetTypeReference(handle).ResolutionScope;
        while (scope.Kind == HandleKind.TypeReference)
            scope = reader.GetTypeReference((TypeReferenceHandle)scope).ResolutionScope;
        if (scope.Kind == HandleKind.ModuleDefinition)
            return ResolveDefinition(entry);
        return ResolveExactForwardingPath(entry, reader, scope, new(StringComparer.Ordinal));
    }

    private ResolvedTypeDefinition? ResolveExactForwardingPath(PublicTypeCatalogEntry entry, MetadataReader reader,
        EntityHandle scope, HashSet<string> visited)
    {
        // Normal CLR projection uses the compile set's simple-name catalog.
        // A signature proof or Kotlin type fact requires each assembly identity;
        // the selected set may replace a version, but not its signing key.
        var root = RootName(entry.MetadataName);
        while (scope.Kind == HandleKind.AssemblyReference)
        {
            var requested = reader.GetAssemblyReference((AssemblyReferenceHandle)scope).GetAssemblyName();
            if (requested.Name is not { } name || !_assemblyPaths.TryGetValue(name, out var path) || !visited.Add(path))
                return null;
            reader = LoadAssembly(path).Reader;
            var selected = reader.GetAssemblyDefinition().GetAssemblyName();
            requested.Version = selected.Version;
            if (!StringComparer.OrdinalIgnoreCase.Equals(requested.FullName, selected.FullName)) return null;
            if (path == entry.AssemblyPath) return ResolveDefinition(entry);
            scope = ForwardedAssembly(reader, root);
        }
        return null;
    }

    private static EntityHandle ForwardedAssembly(MetadataReader reader, string root) =>
        reader.ExportedTypes.Where(row =>
                (reader.GetExportedType(row).Attributes & (TypeAttributes)0x00200000) != 0 &&
                ExportedName(reader, row) == root)
            .Select(row => reader.GetExportedType(row).Implementation).Take(2).ToArray()
            is [var target] ? target : default;

    private ResolvedTypeDefinition? ResolveDefinition(PublicTypeCatalogEntry entry)
    {
        var assembly = LoadAssembly(entry.AssemblyPath);
        return assembly.Definitions.TryGetValue(entry.MetadataName, out var definition)
            ? new ResolvedTypeDefinition(assembly.Reader, definition, entry.AssemblyPath)
            : null;
    }

    private LoadedAssembly LoadAssembly(string path) => _loaded.GetOrAdd(path,
        static file => new Lazy<LoadedAssembly>(() => new LoadedAssembly(file),
            LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    private sealed class SurfaceProvider : ISignatureTypeProvider<PublicTypeSurface, ImmutableArray<bool>>
    {
        private readonly PublicTypeCatalog _catalog;

        internal SurfaceProvider(PublicTypeCatalog catalog) => _catalog = catalog;

        public PublicTypeSurface GetArrayType(PublicTypeSurface elementType, ArrayShape shape) =>
            new(elementType.IsPublic, false, []);
        public PublicTypeSurface GetByReferenceType(PublicTypeSurface elementType) => default;
        public PublicTypeSurface GetFunctionPointerType(MethodSignature<PublicTypeSurface> signature) => default;
        public PublicTypeSurface GetGenericInstantiation(
            PublicTypeSurface genericType,
            ImmutableArray<PublicTypeSurface> typeArguments) =>
            new(
                genericType.IsPublic && typeArguments.All(x => x.IsPublic),
                genericType.IsInterface,
                typeArguments.Select(argument => argument.IsPublic).ToImmutableArray());
        public PublicTypeSurface GetGenericMethodParameter(ImmutableArray<bool> genericContext, int index) =>
            new(true, false, []);
        public PublicTypeSurface GetGenericTypeParameter(ImmutableArray<bool> genericContext, int index) =>
            new(genericContext.IsDefault || index >= genericContext.Length || genericContext[index], false, []);
        public PublicTypeSurface GetModifiedType(
            PublicTypeSurface modifier,
            PublicTypeSurface unmodifiedType,
            bool isRequired) => unmodifiedType;
        public PublicTypeSurface GetPinnedType(PublicTypeSurface elementType) => elementType;
        public PublicTypeSurface GetPointerType(PublicTypeSurface elementType) => default;
        public PublicTypeSurface GetPrimitiveType(PrimitiveTypeCode typeCode) => new(true, false, []);
        public PublicTypeSurface GetSZArrayType(PublicTypeSurface elementType) =>
            new(elementType.IsPublic, false, []);
        public PublicTypeSurface GetTypeFromDefinition(
            MetadataReader reader,
            TypeDefinitionHandle handle,
            byte rawTypeKind)
        {
            var definition = reader.GetTypeDefinition(handle);
            return new PublicTypeSurface(
                HasProjectedVisibility(reader, handle),
                (definition.Attributes & TypeAttributes.Interface) != 0,
                []);
        }
        public PublicTypeSurface GetTypeFromReference(
            MetadataReader reader,
            TypeReferenceHandle handle,
            byte rawTypeKind) => _catalog.Resolve(reader, handle);
        public PublicTypeSurface GetTypeFromSpecification(
            MetadataReader reader,
            ImmutableArray<bool> genericContext,
            TypeSpecificationHandle handle,
            byte rawTypeKind) => reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    }

    private sealed class DefinitionProvider :
        ISignatureTypeProvider<ResolvedTypeApplication?, ImmutableArray<ResolvedTypeApplication?>>
    {
        private readonly PublicTypeCatalog _catalog;
        private readonly string? _definitionPath;
        private readonly bool _exactAssemblyIdentity;

        internal DefinitionProvider(PublicTypeCatalog catalog, string? definitionPath, bool exactAssemblyIdentity = false)
        {
            _catalog = catalog;
            _definitionPath = definitionPath;
            _exactAssemblyIdentity = exactAssemblyIdentity;
        }

        public ResolvedTypeApplication? GetArrayType(ResolvedTypeApplication? elementType, ArrayShape shape) => null;
        public ResolvedTypeApplication? GetByReferenceType(ResolvedTypeApplication? elementType) => null;
        public ResolvedTypeApplication? GetFunctionPointerType(MethodSignature<ResolvedTypeApplication?> signature) => null;
        public ResolvedTypeApplication? GetGenericInstantiation(
            ResolvedTypeApplication? genericType,
            ImmutableArray<ResolvedTypeApplication?> typeArguments) => genericType is null ? null :
            genericType with { Arguments = typeArguments };
        public ResolvedTypeApplication? GetGenericMethodParameter(ImmutableArray<ResolvedTypeApplication?> genericContext, int index) => null;
        public ResolvedTypeApplication? GetGenericTypeParameter(ImmutableArray<ResolvedTypeApplication?> genericContext, int index) =>
            !genericContext.IsDefault && index >= 0 && index < genericContext.Length ? genericContext[index] : null;
        public ResolvedTypeApplication? GetModifiedType(
            ResolvedTypeApplication? modifier,
            ResolvedTypeApplication? unmodifiedType,
            bool isRequired) => unmodifiedType;
        public ResolvedTypeApplication? GetPinnedType(ResolvedTypeApplication? elementType) => elementType;
        public ResolvedTypeApplication? GetPointerType(ResolvedTypeApplication? elementType) => null;
        public ResolvedTypeApplication? GetPrimitiveType(PrimitiveTypeCode typeCode) => null;
        public ResolvedTypeApplication? GetSZArrayType(ResolvedTypeApplication? elementType) => null;
        public ResolvedTypeApplication? GetTypeFromDefinition(
            MetadataReader reader,
            TypeDefinitionHandle handle,
            byte rawTypeKind) => new(new(reader, handle, _definitionPath));
        public ResolvedTypeApplication? GetTypeFromReference(
            MetadataReader reader,
            TypeReferenceHandle handle,
            byte rawTypeKind) => (_exactAssemblyIdentity
                ? _catalog.ResolveExactReference(reader, handle)
                : _catalog.ResolveDefinition(reader, handle)) is { } definition ? new(definition) : null;
        public ResolvedTypeApplication? GetTypeFromSpecification(
            MetadataReader reader,
            ImmutableArray<ResolvedTypeApplication?> genericContext,
            TypeSpecificationHandle handle,
            byte rawTypeKind) => reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    }

    private sealed class LoadedAssembly : IDisposable
    {
        private readonly FileStream _file;
        private readonly PEReader _pe;

        internal LoadedAssembly(string path)
        {
            _file = File.OpenRead(path);
            _pe = new PEReader(_file, PEStreamOptions.PrefetchMetadata);
            if (!_pe.HasMetadata)
                throw new InvalidDataException($"not a managed PE: {path}");
            Reader = _pe.GetMetadataReader();
            Definitions = Reader.TypeDefinitions.ToDictionary(
                handle => DefinitionName(Reader, handle),
                handle => handle,
                StringComparer.Ordinal);
        }

        internal MetadataReader Reader { get; }
        internal IReadOnlyDictionary<string, TypeDefinitionHandle> Definitions { get; }

        public void Dispose()
        {
            _pe.Dispose();
            _file.Dispose();
        }
    }

    internal static bool HasProjectedVisibility(MetadataReader md, TypeDefinitionHandle handle)
    {
        var definition = md.GetTypeDefinition(handle);
        var visibility = definition.Attributes & TypeAttributes.VisibilityMask;
        var parent = definition.GetDeclaringType();
        var accessible = visibility is TypeAttributes.Public or TypeAttributes.NestedPublic
            or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem
            || SignatureDecoderSeeds.Attributes(md).SourceTypeVisibility(handle) == "internal";
        return accessible && (parent.IsNil || HasProjectedVisibility(md, parent));
    }

    private static string DefinitionName(MetadataReader md, TypeDefinitionHandle handle)
    {
        var definition = md.GetTypeDefinition(handle);
        var simple = md.GetString(definition.Name);
        var parent = definition.GetDeclaringType();
        if (!parent.IsNil) return DefinitionName(md, parent) + "+" + simple;
        var ns = md.GetString(definition.Namespace);
        return string.IsNullOrEmpty(ns) ? simple : ns + "." + simple;
    }

    private static string RootName(string metadataName)
    {
        var separator = metadataName.IndexOf('+');
        return separator < 0 ? metadataName : metadataName[..separator];
    }

    private static string ReferenceName(MetadataReader md, TypeReferenceHandle handle)
    {
        var reference = md.GetTypeReference(handle);
        var simple = md.GetString(reference.Name);
        if (reference.ResolutionScope.Kind == HandleKind.TypeReference)
            return ReferenceName(md, (TypeReferenceHandle)reference.ResolutionScope) + "+" + simple;
        var ns = md.GetString(reference.Namespace);
        return string.IsNullOrEmpty(ns) ? simple : ns + "." + simple;
    }

    private static string AssemblyName(MetadataReader md) =>
        md.GetString(md.GetAssemblyDefinition().Name);

    internal static string? ReferenceAssemblyName(MetadataReader md, TypeReferenceHandle handle)
    {
        var scope = md.GetTypeReference(handle).ResolutionScope;
        return scope.Kind switch
        {
            HandleKind.AssemblyReference => AssemblyName(md, (AssemblyReferenceHandle)scope),
            HandleKind.TypeReference => ReferenceAssemblyName(md, (TypeReferenceHandle)scope),
            HandleKind.ModuleDefinition when md.IsAssembly => AssemblyName(md),
            _ => null,
        };
    }

    private static string AssemblyName(MetadataReader md, AssemblyReferenceHandle handle) =>
        md.GetString(md.GetAssemblyReference(handle).Name);

    private static string ExportedName(MetadataReader md, ExportedTypeHandle handle)
    {
        var exported = md.GetExportedType(handle);
        var simple = md.GetString(exported.Name);
        if (exported.Implementation.Kind == HandleKind.ExportedType)
            return ExportedName(md, (ExportedTypeHandle)exported.Implementation) + "+" + simple;
        var ns = md.GetString(exported.Namespace);
        return string.IsNullOrEmpty(ns) ? simple : ns + "." + simple;
    }

    private static string? ExportedAssemblyName(MetadataReader md, ExportedTypeHandle handle)
    {
        var implementation = md.GetExportedType(handle).Implementation;
        return implementation.Kind switch
        {
            HandleKind.AssemblyReference => AssemblyName(md, (AssemblyReferenceHandle)implementation),
            HandleKind.ExportedType => ExportedAssemblyName(md, (ExportedTypeHandle)implementation),
            _ => null,
        };
    }

    private static string Key(string assemblyName, string metadataName) =>
        assemblyName + "\0" + metadataName;
}
