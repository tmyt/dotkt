using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotKt.Toolchain;

// Owns the lazy reflection resources and type cache for ONE fixed compile set.
// Returned Assembly/Type handles are borrowed until Dispose. No source graph,
// local declaration precedence, metadata binding policy or pipeline backreference
// belongs here. The caller applies changing local-owner policy before querying.
sealed partial class ReferenceMetadataUniverse : IDisposable
{
    readonly ManagedReferenceCatalog catalog;
    readonly Dictionary<string, Type> platformTypes = new(StringComparer.Ordinal);
    HashSet<string> platformAssemblies;
    readonly Dictionary<(string Name, string Assembly), Type> scopedTypes = new();
    readonly Dictionary<Module, (PEReader Image, MetadataReader Reader)> metadataImages = new();
    MetadataLoadContext referencesContext;
    IReadOnlyList<Assembly> references = Array.Empty<Assembly>();
    bool referencesInitialized;
    MetadataLoadContext physicalContext;
    Assembly physicalStdlib;
    bool physicalInitialized;
    bool disposed;

    readonly Action<BirLoweringDiagnostic> diagnostic;

    internal ReferenceMetadataUniverse(ManagedReferenceCatalog catalog, Action<BirLoweringDiagnostic> diagnostic = null)
    {
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.diagnostic = diagnostic;
    }

    internal MetadataReader ModuleMetadata(Module module)
    {
        RequireActive();
        if (metadataImages.TryGetValue(module, out var cached)) return cached.Reader;
        using var file = File.OpenRead(module.FullyQualifiedName);
        var image = new PEReader(file, PEStreamOptions.PrefetchMetadata);
        try
        {
            var reader = image.GetMetadataReader();
            metadataImages.Add(module, (image, reader));
            return reader;
        }
        catch { image.Dispose(); throw; }
    }

    internal IReadOnlyList<Assembly> Assemblies
    {
        get { EnsureReferences(); return references; }
    }

    // Whether any reference defines `name` (or its `arity spelling). A name-space question for compiler-
    // synthesized names; it selects nothing.
    internal bool AnyReferenceDefines(string name, int arity)
    {
        EnsureReferences();
        bool Defines(Assembly assembly) => TryType(assembly, name) != null
            || arity > 0 && !name.Contains('`') && TryType(assembly, name + "`" + arity) != null;
        bool CompileReferenceDefines(Assembly assembly)
        {
            try { return Defines(assembly); }
            // A foreign manifest can be present while one of its optional
            // modules/forwarding targets is not. This is a collision probe,
            // not consumption of a TypeDef selected from that manifest.
            catch (FileNotFoundException) { return false; }
        }
        return references.Any(CompileReferenceDefines) || PhysicalStdlib is { } physical && Defines(physical);
    }

    internal Type ResolveTypeIn(string name, string assemblySimpleName)
    {
        EnsureReferences();
        // The catalog owns explicit compile-set aliases as well as the selected
        // assembly. Loading that entry also retains normal CLR type forwarding.
        var key = (name, assemblySimpleName);
        if (scopedTypes.TryGetValue(key, out var cached)) return cached;
        return scopedTypes[key] = referencesContext != null && catalog.TryGet(new AssemblyName(assemblySimpleName), out var entry)
            ? TryType(referencesContext.LoadFromAssemblyPath(entry.Path), name) : null;
    }

    // Resolve this same exact scope in the shipped universe, including its
    // forwarders. Do not return a non-runtime TypeDef from a second context.
    internal Type ResolveRuntimeTypeIn(string name, string scope) =>
        PhysicalStdlib is { } physical
        && TryType(physicalContext.LoadFromAssemblyName(new AssemblyName(scope)), name) is { } selected
        && selected.Assembly == physical ? selected : null;

    // An already selected physical declaration belongs to the exact-path
    // context, not the source catalog that aliases the shipped image.
    internal bool ScopeDenotes(Type definition, string name, string assemblySimpleName) =>
        definition == (physicalStdlib != null && definition.Assembly == physicalStdlib
            ? TryType(physicalContext.LoadFromAssemblyName(new AssemblyName(assemblySimpleName)), name)
            : ResolveTypeIn(name, assemblySimpleName));

    // True when the compile reference set supplies an assembly of this simple name.
    internal bool References(string assemblySimpleName)
    {
        EnsureReferences();
        return referencesContext != null && catalog.TryGet(new AssemblyName(assemblySimpleName), out _);
    }

    internal Type CoreType(string name)
    {
        EnsureReferences();
        return referencesContext?.CoreAssembly is { } core ? TryType(core, name) : null;
    }

    // The target platform's reference assemblies: the files of the reference set that sit beside the core
    // assembly (the targeting pack). Framework types the compiler itself names (System.Collections.Generic.List`1
    // for a collection literal, System.Linq.Expressions for an expression tree) are selected here for the first time;
    // no other compile reference can supply or shadow one.
    internal bool IsPlatformAssembly(string assemblySimpleName)
    {
        EnsureReferences();
        if (platformAssemblies == null)
        {
            platformAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var coreDirectory = referencesContext?.CoreAssembly is { Location: { Length: > 0 } location }
                ? Path.GetDirectoryName(Path.GetFullPath(location)) : null;
            if (coreDirectory != null)
                foreach (var entry in catalog.Entries)
                    if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(entry.Path)), coreDirectory, StringComparison.Ordinal))
                        platformAssemblies.Add(entry.Identity.Name!);
            if (referencesContext?.CoreAssembly is { } core) platformAssemblies.Add(core.GetName().Name!);
        }
        return assemblySimpleName != null && platformAssemblies.Contains(assemblySimpleName);
    }

    // The one platform TypeDef a compiler-authored framework spelling names. Several platform definers are an
    // error; a forwarder resolves to its one defining assembly.
    internal Type PlatformType(string metadataName)
    {
        EnsureReferences();
        if (platformTypes.TryGetValue(metadataName, out var cached)) return cached;
        if (CoreType(metadataName) is { } core) return platformTypes[metadataName] = core;
        var matches = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var assembly in references)
            if (IsPlatformAssembly(assembly.GetName().Name) && TryType(assembly, metadataName) is { } match)
                matches.TryAdd(match.Assembly.GetName().FullName ?? match.Assembly.GetName().Name!, match);
        if (matches.Count > 1)
            throw new InvalidOperationException(
                $"bir2cir: platform type '{metadataName}' is defined by several platform references: " +
                string.Join(", ", matches.Keys.OrderBy(value => value, StringComparer.Ordinal)));
        return platformTypes[metadataName] = matches.Values.SingleOrDefault();
    }

    internal bool SameDefinition(string name, string left, string right) =>
        ExactDefinition(name, left) is { } type && type == ExactDefinition(name, right);

    internal Type ExactDefinition(string name, string scope)
    {
        EnsureReferences();
        if (scope.StartsWith("module:", StringComparison.Ordinal)) return null;
        var requested = new AssemblyName(scope);
        Type selected = null;
        HashSet<Assembly> visited = null;
        while (catalog.TryGet(requested, out var entry))
        {
            // The compile set can choose the version, but not a different
            // key, culture or content type, including at intermediate hops.
            requested.Version = entry.Identity.Version;
            if (!string.Equals(requested.FullName, entry.Identity.FullName, StringComparison.OrdinalIgnoreCase)) return null;
            var assembly = referencesContext.LoadFromAssemblyPath(entry.Path);
            selected ??= TryType(assembly, name);
            if (selected == null || selected.Assembly == assembly) return selected;
            if (!(visited ??= new()).Add(assembly)) return null;
            var root = selected;
            while (root.DeclaringType != null) root = root.DeclaringType;
            var md = ModuleMetadata(assembly.ManifestModule);
            var forwarders = md.ExportedTypes.Select(md.GetExportedType).Where(row =>
                row.IsForwarder && md.StringComparer.Equals(row.Name, root.Name)
                && md.StringComparer.Equals(row.Namespace, root.Namespace ?? "")).Take(2).ToArray();
            if (forwarders is not [var forward] || forward.Implementation.Kind != HandleKind.AssemblyReference) return null;
            requested = md.GetAssemblyReference((AssemblyReferenceHandle)forward.Implementation).GetAssemblyName();
        }
        return null;
    }

    internal Assembly PhysicalStdlib
    {
        get
        {
            RequireActive();
            if (physicalInitialized) return physicalStdlib;
            var path = catalog.PhysicalStdlibPath;
            if (string.IsNullOrEmpty(path))
            {
                physicalInitialized = true;
                return null;
            }
            try
            {
                physicalContext = catalog.CreatePhysicalStdlibMetadataLoadContext();
                var image = physicalContext.LoadFromAssemblyPath(path);
                // The catalog collapses this twin before the ordinary scan.
                // Apply the same admission to marked images before exposing it.
                _ = AssemblyAbiProfile.IsDotKt(ModuleMetadata(image.ManifestModule));
                physicalStdlib = image;
                physicalInitialized = true;
            }
            catch (Exception error)
            {
                Release(physicalContext);
                physicalContext = null;
                throw new InvalidOperationException($"bir2cir: could not read the selected runtime stdlib '{path}': {error.Message}", error);
            }
            return physicalStdlib;
        }
    }

    void EnsureReferences()
    {
        RequireActive();
        if (referencesInitialized) return;
        referencesInitialized = true;
        try
        {
            referencesContext = catalog.CreateMetadataLoadContext();
            var loaded = new List<Assembly>();
            foreach (var entry in catalog.Entries)
            {
                try { loaded.Add(referencesContext.LoadFromAssemblyPath(entry.Path)); }
                catch (Exception error)
                {
                    diagnostic?.Invoke(new(BirLoweringDiagnosticKind.Warning,
                        $"bir2cir: warning: could not load reference into the metadata context: {entry.Path} — {error.GetType().Name}: {error.Message}"));
                }
            }
            references = loaded.AsReadOnly();
        }
        catch
        {
            Release(referencesContext);
            referencesContext = null;
        }
    }

    static Type TryType(Assembly assembly, string name) => ExactReferenceTypeName.Find(assembly, name);

    void RequireActive() => ObjectDisposedException.ThrowIf(disposed, this);

    static void Release(MetadataLoadContext context)
    {
        try { context?.Dispose(); }
        catch { } // Cleanup must not mask the compilation failure being unwound.
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var cached in metadataImages.Values) cached.Image.Dispose();
        metadataImages.Clear();
        platformTypes.Clear(); platformAssemblies = null; scopedTypes.Clear(); references = Array.Empty<Assembly>(); physicalStdlib = null;
        Release(physicalContext); physicalContext = null;
        Release(referencesContext); referencesContext = null;
    }
}
