#nullable disable
using System.Reflection;
using DotKt.Toolchain;

// The exact target metadata universe selected by the build. Compile references are the sole source of available
// types and members. Deployment choices do not change declaration identity, so runtime references neither add
// candidates nor choose between compile-time definitions.
sealed class TargetReferenceUniverse : IDisposable
{
    readonly MetadataLoadContext _context;
    readonly Assembly[] _assemblies;
    readonly HashSet<Assembly> _assemblySet;
    readonly Dictionary<string, Type> _coreTypes = new(StringComparer.Ordinal);
    readonly Dictionary<(string type, string assembly), Type> _ownedTypes = new();

    public Assembly CoreAssembly => _context.CoreAssembly;
    public IReadOnlyList<Assembly> Assemblies => _assemblies;
    public IReadOnlyList<string> ReferencePaths { get; }

    public TargetReferenceUniverse(IEnumerable<string> paths, IEnumerable<string> runtimePaths = null,
        string targetRid = null, string ridGraphPath = null)
    {
        var catalog = ManagedReferenceCatalog.Create(paths, "ilemit target");
        _ = ManagedReferenceCatalog.Create(runtimePaths, "ilemit runtime", runtimeSelection: true,
            targetRid: targetRid, ridGraphPath: ridGraphPath);
        _context = catalog.CreateMetadataLoadContext();
        ReferencePaths = catalog.Paths.ToArray();
        _assemblies = catalog.Paths.Select(LoadExact).ToArray();
        _assemblySet = new HashSet<Assembly>(_assemblies);

        // MetadataLoadContext accepts a core assembly name before any type is requested. Force the fundamental
        // identity now so a malformed/incomplete target set fails at the CLI boundary, not halfway through emit.
        _ = CoreAssembly.GetType("System.Object", throwOnError: true, ignoreCase: false)
            ?? throw new InvalidOperationException("ilemit target: core assembly does not define System.Object");
    }

    Assembly LoadExact(string path)
    {
        try { return _context.LoadFromAssemblyPath(path); }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"ilemit target: could not load compile reference '{path}' into the target metadata context: " +
                $"{ex.GetType().Name}: {ex.Message}", ex);
        }
    }

    // A type the emitter itself must name (a metadata obligation of the output format, an ECMA primitive token,
    // System.Nullable`1 for a value-nullable slot) is selected from the core assembly, never searched for across
    // the compile set. Every other external type reaches the emitter with its assembly (ResolveType(name, assembly)).
    public Type CoreType(string fullName)
    {
        if (_coreTypes.TryGetValue(fullName, out var cached)) return cached;
        var type = CoreAssembly.GetType(fullName, throwOnError: false, ignoreCase: false)
            ?? throw new InvalidOperationException(
                $"ilemit target: the core assembly '{CoreAssembly.GetName().Name}' does not define '{fullName}'");
        _coreTypes[fullName] = type;
        return type;
    }

    // Resolve a CIR-carried physical owner exactly. This is required for declarations such as NullableAttribute:
    // third-party assemblies commonly embed private compiler lookalikes with the same FQN, so a name-only search is
    // intentionally ambiguous. The producer owns the assembly decision; ilemit merely links that stated identity.
    public Type ResolveType(string fullName, string assemblyName)
    {
        if (string.IsNullOrWhiteSpace(assemblyName))
            throw new InvalidOperationException($"target type '{fullName}' carries an empty assembly owner");
        var key = (fullName, assemblyName);
        if (_ownedTypes.TryGetValue(key, out var cached)) return cached;
        var assemblies = _assemblies
            .Where(a => string.Equals(a.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (assemblies.Length != 1)
            throw new InvalidOperationException(
                $"target assembly owner '{assemblyName}' for type '{fullName}' matched {assemblies.Length} compile references");
        Type type;
        try { type = ExactReferenceTypeName.Find(assemblies[0], fullName); }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"target assembly '{assemblyName}' could not resolve owned type '{fullName}': {ex.Message}", ex);
        }
        if (type == null)
            throw new InvalidOperationException(
                $"target assembly '{assemblyName}' does not define owned type '{fullName}'");
        _ownedTypes[key] = type;
        return type;
    }

    // Guard used by the #336 migration: metadata-only target Type objects and host-runtime Type objects are not
    // interchangeable even when FullName is identical. Keep the ownership test beside the resolver rather than
    // teaching individual emitter paths how MetadataLoadContext represents composite types.
    public bool Owns(Type type)
    {
        if (type == null) return false;
        while (type.HasElementType) type = type.GetElementType()!;
        if (type.IsGenericParameter)
            type = type.DeclaringType ?? type.DeclaringMethod?.DeclaringType;
        return type != null && _assemblySet.Contains(type.Assembly);
    }

    public void AssertOwns(Type type, string context)
    {
        if (!Owns(type))
            throw new InvalidOperationException(
                $"ilemit target-universe invariant: {context} received non-target type '{type}' " +
                $"from '{type?.Assembly.GetName().Name ?? "<none>"}'");
    }

    public void Dispose() => _context.Dispose();
}
