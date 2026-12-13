global using RawSignatureTypeProvider = DotKt.Toolchain.RawSignatureTypeProvider<GenericContext>;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using DotKt.Bir;
using DotKt.Klib.Metadata;
using Google.Protobuf;
using KType = DotKt.Klib.Metadata.Type;

internal sealed record Dll2KlibProjectionState(
    int Version,
    string[] ArityClashes,
    Dll2KlibProjectionInput[] Inputs);

internal sealed record Dll2KlibProjectionInput(
    string Path,
    string Mvid,
    string[] ArityKeys,
    string[] ReferencedArityKeys,
    string[] Dependencies);

internal static class Program
{
    private const int ProjectionStateVersion = 7;

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && !args[0].StartsWith("--", StringComparison.Ordinal))
            {
                var input = Path.GetFullPath(args[0]);
                if (IsStandardLibrary(input))
                {
                    Console.Error.WriteLine(
                        $"dll2klib: warning: ignored Kotlin standard library assembly '{Path.GetFileName(input)}'; " +
                        "use the frontend standard-library KLIB instead");
                    return 0;
                }
                // A correct projection needs the complete resolved assembly universe. The old two-path form existed
                // only as the batch coordinator's child-process protocol; the in-process coordinator has no worker
                // mode and must not reconstruct that universe from one DLL.
                throw new InvalidOperationException(
                    "direct projection requires the complete resolved reference set; " +
                    "use 'dll2klib --out <directory> @<references.rsp>'");
            }
            return await ConvertBatch(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"dll2klib: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> ConvertBatch(string[] args)
    {
        string? outputDirectory = null;
        string? responseFile = null;
        var jobs = Environment.ProcessorCount;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--out" when i + 1 < args.Length:
                    outputDirectory = Path.GetFullPath(args[++i]);
                    break;
                case "--jobs" when i + 1 < args.Length &&
                    int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                    parsed >= 0:
                    jobs = parsed;
                    break;
                default:
                    if (args[i].StartsWith('@') && args[i].Length > 1 && responseFile is null)
                        responseFile = Path.GetFullPath(args[i][1..]);
                    else
                        return Usage();
                    break;
            }
        }
        if (outputDirectory is null || responseFile is null) return Usage();

        var resolvedInputs = File.ReadLines(responseFile)
            .Select(x => x.Trim())
            .Where(x => x.Length != 0)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var discovery = DiscoverBatchCatalogs(resolvedInputs);
        var inputs = discovery.Inputs;
        var work = inputs.Select(input => (
            Input: input,
            Output: Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(input) + ".klib")))
            .ToArray();
        // Kotlin classifiers cannot overload on generic arity. Compute the
        // stable source-name rule once from the complete MSBuild-resolved
        // reference set, then give every otherwise-independent worker the
        // same tiny naming catalog (Task + Task`1 -> Task / Task1; a singleton
        // List`1 remains List).
        var projectedPaths = inputs.ToHashSet(StringComparer.Ordinal);
        var inputMetadata = discovery.InputMetadata;
        var arityClashes = inputMetadata
            .Where(input => projectedPaths.Contains(input.Path))
            .SelectMany(input => input.PublicArities)
            .GroupBy(member => member.Key, StringComparer.Ordinal)
            .Where(group => group.Select(member => member.Arity).Distinct().Skip(1).Any())
            .Select(group => group.Key)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();
        var delegateCatalog = discovery.Delegates;
        var companionCatalog = discovery.Companions;
        var innerCatalog = discovery.Inners;
        var sourceViews = discovery.SourceViews;
        using var publicTypeCatalog = discovery.PublicTypes;
        var collisions = work.GroupBy(x => x.Output, StringComparer.OrdinalIgnoreCase)
            .Where(x => x.Select(y => y.Input).Distinct(StringComparer.Ordinal).Skip(1).Any())
            .ToArray();
        if (collisions.Length != 0)
            throw new InvalidOperationException(
                "different reference assemblies map to the same KLIB output: " +
                string.Join(", ", collisions.Select(x => Path.GetFileName(x.Key))));

        Directory.CreateDirectory(outputDirectory);
        var projectionCatalogPath = Path.Combine(outputDirectory, ".dll2klib-projection-catalog.json");
        // Every cross-assembly catalog fact originates in one resolved DLL. Persist only each DLL's identity and
        // direct TypeRef and trusted source-view binding edges, then compare the old and new graphs so a changed/removed root invalidates its
        // reverse dependents. Arity naming is the one whole-universe rule: when its collision set changes, the DLLs
        // that define the affected source name become additional roots.
        var projectionInputs = inputMetadata
            .Select(input => new Dll2KlibProjectionInput(
                input.Path,
                input.Mvid,
                input.PublicArities.Select(member => member.Key)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(key => key, StringComparer.Ordinal)
                    .ToArray(),
                input.ReferencedArityKeys,
                publicTypeCatalog.DirectDependenciesOf(input.Path)
                    .Concat(sourceViews.Dependencies(input.Path))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(path => path, StringComparer.Ordinal)
                    .ToArray()))
            .OrderBy(input => input.Path, StringComparer.Ordinal)
            .ToArray();
        var projectionState = new Dll2KlibProjectionState(
            ProjectionStateVersion,
            arityClashes,
            projectionInputs);
        var projectionCatalog = JsonSerializer.Serialize(projectionState);
        var incompleteMarkerPath = Path.Combine(outputDirectory, ".dll2klib-incomplete");
        var previousState = File.Exists(incompleteMarkerPath)
            ? null
            : LoadProjectionState(projectionCatalogPath);
        var currentByPath = projectionInputs.ToDictionary(input => input.Path, StringComparer.Ordinal);
        var previousByPath = previousState?.Inputs.ToDictionary(input => input.Path, StringComparer.Ordinal)
            ?? new Dictionary<string, Dll2KlibProjectionInput>(StringComparer.Ordinal);
        var changedRoots = ChangedProjectionRoots(
            previousState,
            projectionState,
            previousByPath,
            currentByPath);
        var currentClosures = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        var previousClosures = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        var inputTimes = inputMetadata.ToDictionary(
            input => input.Path,
            input => input.LastWriteTimeUtc,
            StringComparer.Ordinal);
        var tool = Path.GetFullPath(typeof(Program).Assembly.Location);
        var toolTime = File.GetLastWriteTimeUtc(tool);
        var stale = work.Where(x =>
        {
            if (previousState is null) return true;
            if (!File.Exists(x.Output)) return true;
            var outputTime = File.GetLastWriteTimeUtc(x.Output);
            var currentDependencies = ClosureOf(x.Input, currentByPath, currentClosures);
            var previousDependencies = ClosureOf(x.Input, previousByPath, previousClosures);
            return outputTime < inputTimes[x.Input] ||
                outputTime < toolTime ||
                changedRoots.Contains(x.Input) ||
                currentDependencies.Any(changedRoots.Contains) ||
                previousDependencies.Any(changedRoots.Contains) ||
                currentDependencies.Any(path =>
                    inputTimes.TryGetValue(path, out var dependencyTime) && outputTime < dependencyTime);
        }).ToArray();
        if (stale.Length == 0)
        {
            if (!File.Exists(projectionCatalogPath) ||
                !StringComparer.Ordinal.Equals(File.ReadAllText(projectionCatalogPath), projectionCatalog))
                WriteAllTextAtomically(projectionCatalogPath, projectionCatalog);
            if (File.Exists(incompleteMarkerPath)) File.Delete(incompleteMarkerPath);
            Console.WriteLine($"dll2klib: {work.Length} KLIB(s) up to date");
            return 0;
        }

        var stageDirectory = Path.Combine(
            outputDirectory,
            $".dll2klib-stage-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stageDirectory);
        try
        {
            var parallelism = jobs == 0 ? stale.Length : Math.Max(1, jobs);
            using var workers = new SemaphoreSlim(parallelism, parallelism);
            var typeCounts = inputMetadata.ToDictionary(input => input.Path, input => input.PublicArities.Length,
                StringComparer.Ordinal);
            Console.WriteLine($"dll2klib: converting {stale.Length}/{work.Length} reference(s), jobs={parallelism}");
            var failures = new List<string>();
            var failureLock = new object();
            var inheritedArityClashes = string.Join(';', arityClashes);
            await Parallel.ForEachAsync(
                stale.OrderByDescending(item => typeCounts[item.Input]),
                new ParallelOptions { MaxDegreeOfParallelism = parallelism },
                async (item, cancellation) =>
                {
                    await workers.WaitAsync(cancellation);
                    try
                    {
                        Convert(
                            item.Input,
                            Path.Combine(stageDirectory, Path.GetFileName(item.Output)),
                            inheritedArityClashes,
                            delegateCatalog,
                            companionCatalog,
                            innerCatalog,
                            publicTypeCatalog,
                            sourceViews,
                            workers);
                    }
                    catch (Exception ex)
                    {
                        lock (failureLock)
                            failures.Add($"{item.Input}: {ex.Message}");
                    }
                    finally { workers.Release(); }
                });
            if (failures.Count != 0)
                throw new InvalidOperationException(
                    "assembly conversion failed: " + string.Join(", ", failures.Order(StringComparer.Ordinal)));

            // From this marker onward a crash may leave only part of the staged generation published. The next run
            // treats that state as a cold cache and repairs every output before trusting the graph again.
            WriteAllTextAtomically(incompleteMarkerPath, projectionCatalog);
            foreach (var item in stale)
                File.Move(
                    Path.Combine(stageDirectory, Path.GetFileName(item.Output)),
                    item.Output,
                    overwrite: true);
            WriteAllTextAtomically(projectionCatalogPath, projectionCatalog);
            File.Delete(incompleteMarkerPath);
            return 0;
        }
        finally
        {
            if (Directory.Exists(stageDirectory)) Directory.Delete(stageDirectory, recursive: true);
        }
    }

    private static void WriteAllTextAtomically(string path, string contents)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, contents);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static int Usage()
    {
        Console.Error.WriteLine(
            "usage:\n" +
            "  dll2klib --out <directory> [--jobs <N>] @<references.rsp>\n" +
            "  --jobs 0 uses the stale-reference count as the worker budget");
        return 2;
    }

    private static bool IsStandardLibrary(string input)
    {
        using var file = File.OpenRead(input);
        using var pe = new PEReader(file, PEStreamOptions.PrefetchMetadata);
        if (!pe.HasMetadata || pe.PEHeaders.CorHeader is null) return false;
        return new MetadataAttributes(pe.GetMetadataReader()).IsStandardLibrary;
    }

    private static void Convert(
        string input,
        string output,
        string? inheritedArityClashes,
        DelegateReferenceCatalog delegateCatalog,
        CompanionReferenceCatalog companionCatalog,
        InnerReferenceCatalog innerCatalog,
        PublicTypeCatalog publicTypeCatalog,
        SourceInterfaceViews sourceViews,
        SemaphoreSlim workers)
    {
        using var file = File.OpenRead(input);
        // C# 14 extension grouping declarations are signature-only stubs whose non-callable ldnull/throw body is
        // part of the standard graph contract, so the scanner needs method bodies as well as metadata.
        using var pe = new PEReader(file, PEStreamOptions.PrefetchEntireImage);
        if (!pe.HasMetadata || pe.PEHeaders.CorHeader is null)
            throw new InvalidDataException($"not a managed PE: {input}");

        var md = pe.GetMetadataReader();
        var assemblyName = md.IsAssembly ? md.GetString(md.GetAssemblyDefinition().Name) : Path.GetFileNameWithoutExtension(input);
        var uniqueName = $"clr.{assemblyName}.{md.GetGuid(md.GetModuleDefinition().Mvid):N}";
        var arityNames = ArityNames.Create(md, inheritedArityClashes);
        using var scanner = new AssemblyScanner(
            input, pe, md, arityNames, inheritedArityClashes,
            delegateCatalog, companionCatalog, innerCatalog, publicTypeCatalog, sourceViews);
        var fragments = scanner.Scan(workers);
        var hasEncodedStringTables = KlibStringTables.EncodeIfNeeded(fragments);

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var temp = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                Write(zip, "default/manifest", Manifest(uniqueName, hasEncodedStringTables));
                // The manifest owns the ordinary unique name. KlibMetadataProtoBuf.Header carries Kotlin's Name
                // spelling instead, and the standard loader requires a special name (`<...>`) for a module.
                var header = new Header { ModuleName = $"<{uniqueName}>" };
                header.PackageFragmentName.Add(fragments.Select(x => x.PackageName));
                Write(zip, "default/linkdata/module", header.ToByteArray());
                foreach (var fragment in fragments)
                {
                    fragment.Message.DeclaringAssembly = assemblyName;
                    var dir = string.IsNullOrEmpty(fragment.PackageName)
                        ? "default/linkdata/root_package"
                        : "default/linkdata/package_" + fragment.PackageName;
                    var shortName = fragment.PackageName.Split('.').LastOrDefault() ?? "";
                    Write(zip, $"{dir}/0_{shortName}.knm", fragment.Message.ToByteArray());
                }
            }
            File.Move(temp, output, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        Console.WriteLine($"{Path.GetFileName(input)} -> {Path.GetFileName(output)}: {fragments.Sum(x => x.Message.Class.Count)} public class(es)");
    }

    private static byte[] Manifest(string uniqueName, bool hasEncodedStringTables) =>
        System.Text.Encoding.UTF8.GetBytes(
            "abi_version=2.4.0\n" +
            "compiler_version=2.4.21\n" +
            "ir_signature_versions=1,2\n" +
            "metadata_version=2.4.0\n" +
            $"unique_name={uniqueName}\n" +
            "dotkt_clr_projection=true\n" +
            (hasEncodedStringTables ? $"{KlibStringTables.ManifestProperty}={KlibStringTables.Codec}\n" : ""));

    private sealed record InputMetadata(
        string Path,
        string Mvid,
        (string Key, int Arity)[] PublicArities,
        string[] ReferencedArityKeys,
        DateTime LastWriteTimeUtc);

    private sealed record BatchCatalogDiscovery(
        string[] Inputs,
        InputMetadata[] InputMetadata,
        DelegateReferenceCatalog Delegates,
        CompanionReferenceCatalog Companions,
        InnerReferenceCatalog Inners,
        PublicTypeCatalog PublicTypes,
        SourceInterfaceViews SourceViews);

    private static BatchCatalogDiscovery DiscoverBatchCatalogs(string[] resolvedInputs)
    {
        using var metadata = ReferenceMetadataSet.Open(resolvedInputs);
        // Response-file mode is the MSBuild/reference-set contract. The authoritative stdlib declaration surface is
        // already supplied as the frontend KLIB, so marked CLR stdlib twins produce no projected KLIB. They remain in
        // the metadata universe: referenced delegate TypeRefs are decoded from their actual TypeDefs exactly like
        // delegates in any other resolved assembly.
        var inputs = metadata.Assemblies
            .Where(input => !new MetadataAttributes(input.Reader).IsStandardLibrary)
            .Select(input => input.Path)
            .ToArray();
        var projectedPaths = inputs.ToHashSet(StringComparer.Ordinal);
        var inputMetadata = DiscoverInputMetadata(metadata.Assemblies, projectedPaths);
        var delegates = DelegateReferenceCatalog.Discover(metadata.Assemblies);
        var companions = CompanionReferenceCatalog.Discover(metadata.Assemblies);
        var inners = InnerReferenceCatalog.Discover(metadata.Assemblies);
        var publicTypes = PublicTypeCatalog.Discover(metadata.Assemblies);
        var sourceViews = SourceInterfaceViews.Discover(metadata.Assemblies, publicTypes);
        return new BatchCatalogDiscovery(
            inputs,
            inputMetadata,
            delegates,
            companions,
            inners,
            publicTypes,
            sourceViews);
    }

    private static InputMetadata[] DiscoverInputMetadata(
        IEnumerable<ReferenceMetadataSnapshot> inputs,
        IReadOnlySet<string> projectedPaths)
    {
        var result = new List<InputMetadata>();
        foreach (var input in inputs)
        {
            var path = input.Path;
            var md = input.Reader;
            var members = new List<(string Key, int Arity)>();
            string ScopeOf(TypeDefinitionHandle handle)
            {
                var def = md.GetTypeDefinition(handle);
                var parent = def.GetDeclaringType();
                var name = md.GetString(def.Name);
                if (!parent.IsNil) return ScopeOf(parent) + "." + name;
                var ns = md.GetString(def.Namespace);
                return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
            }
            if (projectedPaths.Contains(path))
            {
                foreach (var handle in md.TypeDefinitions)
                {
                    var def = md.GetTypeDefinition(handle);
                    var attrs = def.Attributes & TypeAttributes.VisibilityMask;
                    if (def.GetDeclaringType().IsNil)
                    {
                        if (attrs != TypeAttributes.Public) continue;
                    }
                    else if (attrs is not (TypeAttributes.NestedPublic
                        or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem)) continue;
                    var metadataName = md.GetString(def.Name);
                    var tick = metadataName.IndexOf('`');
                    var simple = tick < 0 ? metadataName : metadataName[..tick];
                    var arity = tick < 0 || !int.TryParse(metadataName[(tick + 1)..], out var parsed)
                        ? 0 : parsed;
                    var scope = def.GetDeclaringType().IsNil
                        ? md.GetString(def.Namespace)
                        : ScopeOf(def.GetDeclaringType());
                    var key = string.IsNullOrEmpty(scope) ? simple : scope + "." + simple;
                    members.Add((key, arity));
                }
            }
            result.Add(new InputMetadata(
                path,
                md.GetGuid(md.GetModuleDefinition().Mvid).ToString("N"),
                members.Distinct().OrderBy(member => member.Key, StringComparer.Ordinal)
                    .ThenBy(member => member.Arity).ToArray(),
                input.TypeReferences.Select(reference => reference.ArityKey)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(key => key, StringComparer.Ordinal)
                    .ToArray(),
                input.LastWriteTimeUtc));
        }
        return result.OrderBy(input => input.Path, StringComparer.Ordinal).ToArray();
    }

    private static Dll2KlibProjectionState? LoadProjectionState(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var state = JsonSerializer.Deserialize<Dll2KlibProjectionState>(File.ReadAllText(path));
            if (state is not { Version: ProjectionStateVersion, ArityClashes: not null, Inputs: not null } ||
                state.Inputs.Any(input => input is not
                    { Path: not null, Mvid: not null, ArityKeys: not null,
                      ReferencedArityKeys: not null, Dependencies: not null }) ||
                state.Inputs.Select(input => input.Path).Distinct(StringComparer.Ordinal).Count() != state.Inputs.Length)
                return null;
            return state;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static HashSet<string> ChangedProjectionRoots(
        Dll2KlibProjectionState? previousState,
        Dll2KlibProjectionState currentState,
        IReadOnlyDictionary<string, Dll2KlibProjectionInput> previousByPath,
        IReadOnlyDictionary<string, Dll2KlibProjectionInput> currentByPath)
    {
        var changed = new HashSet<string>(StringComparer.Ordinal);
        if (previousState is null)
        {
            changed.UnionWith(currentByPath.Keys);
            return changed;
        }
        foreach (var input in currentByPath.Values)
            if (!previousByPath.TryGetValue(input.Path, out var previous) ||
                !StringComparer.Ordinal.Equals(previous.Mvid, input.Mvid) ||
                !previous.Dependencies.SequenceEqual(input.Dependencies, StringComparer.Ordinal))
                changed.Add(input.Path);
        foreach (var input in previousByPath.Values)
            if (!currentByPath.ContainsKey(input.Path))
                changed.Add(input.Path);

        var changedArityKeys = previousState.ArityClashes
            .Except(currentState.ArityClashes, StringComparer.Ordinal)
            .Concat(currentState.ArityClashes.Except(previousState.ArityClashes, StringComparer.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        if (changedArityKeys.Count != 0)
            foreach (var input in previousByPath.Values.Concat(currentByPath.Values))
                if (input.ArityKeys.Any(changedArityKeys.Contains) ||
                    input.ReferencedArityKeys.Any(changedArityKeys.Contains))
                    changed.Add(input.Path);
        return changed;
    }

    private static IReadOnlySet<string> ClosureOf(
        string input,
        IReadOnlyDictionary<string, Dll2KlibProjectionInput> graph,
        IDictionary<string, IReadOnlySet<string>> cache)
    {
        input = Path.GetFullPath(input);
        if (cache.TryGetValue(input, out var cached)) return cached;
        var result = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        if (graph.TryGetValue(input, out var root))
            foreach (var dependency in root.Dependencies) pending.Push(dependency);
        while (pending.TryPop(out var path))
        {
            if (!result.Add(path)) continue;
            if (graph.TryGetValue(path, out var entry))
                foreach (var dependency in entry.Dependencies) pending.Push(dependency);
        }
        result.Remove(input);
        cache[input] = result;
        return result;
    }

    private static void Write(ZipArchive zip, string name, byte[] bytes)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
        entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var output = entry.Open();
        output.Write(bytes);
    }
}

internal sealed record DelegateCatalogEntry(
    string AssemblyName,
    string MetadataName,
    string DefinitionPath,
    int TypeDefinitionRow,
    bool IsCanonicalFunction);

internal sealed class DelegateReferenceCatalog
{
    private readonly Dictionary<string, DelegateCatalogEntry> _entries;

    private DelegateReferenceCatalog(IEnumerable<DelegateCatalogEntry> entries)
    {
        _entries = new Dictionary<string, DelegateCatalogEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var key = Key(entry.AssemblyName, entry.MetadataName);
            if (_entries.TryGetValue(key, out var existing) &&
                (!StringComparer.Ordinal.Equals(existing.DefinitionPath, entry.DefinitionPath) ||
                 existing.TypeDefinitionRow != entry.TypeDefinitionRow))
                throw new InvalidOperationException(
                    $"delegate '{entry.MetadataName}' is defined more than once for assembly '{entry.AssemblyName}'");
            _entries[key] = entry;
        }
    }

    public static DelegateReferenceCatalog Discover(IEnumerable<ReferenceMetadataSnapshot> inputs)
    {
        var assemblies = inputs.ToArray();
        var definitions = new List<DelegateCatalogEntry>();
        foreach (var assembly in assemblies)
        {
            var path = assembly.Path;
            var md = assembly.Reader;
            var assemblyName = AssemblyName(md, path);
            var attributes = new MetadataAttributes(md);
            foreach (var handle in md.TypeDefinitions)
            {
                var def = md.GetTypeDefinition(handle);
                if (!IsMulticastDelegate(md, def.BaseType)) continue;
                var metadataName = DefinitionName(md, handle);
                definitions.Add(new DelegateCatalogEntry(
                    assemblyName,
                    metadataName,
                    path,
                    MetadataTokens.GetRowNumber(handle),
                    IsCanonicalFunctionDefinition(metadataName, attributes.IsStandardLibrary)));
            }
        }

        var result = new DelegateReferenceCatalog(definitions);
        // Preserve type-forwarder identity. A consuming signature names the
        // forwarding assembly in its TypeRef even though the delegate TypeDef
        // and Invoke signature live in the implementation assembly.
        var aliases = new List<DelegateCatalogEntry>();
        foreach (var assembly in assemblies)
        {
            var path = assembly.Path;
            var md = assembly.Reader;
            var forwardingAssembly = AssemblyName(md, path);
            foreach (var handle in md.ExportedTypes)
            {
                var exported = md.GetExportedType(handle);
                const TypeAttributes Forwarder = (TypeAttributes)0x00200000;
                if ((exported.Attributes & Forwarder) == 0) continue;
                var targetAssembly = ExportedAssemblyName(md, handle);
                if (targetAssembly is null) continue;
                var metadataName = ExportedName(md, handle);
                if (!result.TryGet(targetAssembly, metadataName, out var target)) continue;
                aliases.Add(target with
                {
                    AssemblyName = forwardingAssembly,
                    MetadataName = metadataName,
                });
            }
        }
        return aliases.Count == 0
            ? result
            : new DelegateReferenceCatalog(definitions.Concat(aliases));
    }

    public bool TryResolve(
        MetadataReader reader,
        TypeReferenceHandle handle,
        out DelegateCatalogEntry entry)
    {
        var assemblyName = ReferenceAssemblyName(reader, handle);
        if (assemblyName is not null &&
            TryGet(assemblyName, ReferenceName(reader, handle), out entry))
            return true;
        entry = null!;
        return false;
    }

    private bool TryGet(string assemblyName, string metadataName, out DelegateCatalogEntry entry) =>
        _entries.TryGetValue(Key(assemblyName, metadataName), out entry!);

    private static string Key(string assemblyName, string metadataName) =>
        assemblyName + "\0" + metadataName;

    private static string AssemblyName(MetadataReader md, string path) =>
        md.IsAssembly
            ? md.GetString(md.GetAssemblyDefinition().Name)
            : Path.GetFileNameWithoutExtension(path);

    private static bool IsMulticastDelegate(MetadataReader md, EntityHandle handle)
    {
        if (handle.Kind != HandleKind.TypeReference) return false;
        var type = md.GetTypeReference((TypeReferenceHandle)handle);
        return md.GetString(type.Namespace) == "System" &&
            md.GetString(type.Name) == "MulticastDelegate";
    }

    private static bool IsCanonicalFunctionDefinition(
        string metadataName, bool isStandardLibrary) =>
        isStandardLibrary && IsCanonicalWideFunctionDelegate(metadataName);

    internal static bool IsCanonicalWideFunctionDelegate(string name) =>
        IsArityQualifiedFamily(name, "DotKt.Runtime.CompilerServices.KAction", 17, 22) ||
        IsArityQualifiedFamily(name, "DotKt.Runtime.CompilerServices.KFunc", 18, 23);

    private static bool IsArityQualifiedFamily(string name, string family, int minimum, int maximum)
    {
        if (!name.StartsWith(family, StringComparison.Ordinal)) return false;
        var suffix = name.AsSpan(family.Length);
        if (suffix.Length > 0 && suffix[0] == '`') suffix = suffix[1..];
        return int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var arity)
            && arity >= minimum && arity <= maximum;
    }

    private static string DefinitionName(MetadataReader md, TypeDefinitionHandle handle)
    {
        var def = md.GetTypeDefinition(handle);
        var simple = md.GetString(def.Name);
        var parent = def.GetDeclaringType();
        if (!parent.IsNil) return DefinitionName(md, parent) + "+" + simple;
        var ns = md.GetString(def.Namespace);
        return string.IsNullOrEmpty(ns) ? simple : ns + "." + simple;
    }

    private static string ReferenceName(MetadataReader md, TypeReferenceHandle handle)
    {
        var type = md.GetTypeReference(handle);
        var simple = md.GetString(type.Name);
        if (type.ResolutionScope.Kind == HandleKind.TypeReference)
            return ReferenceName(md, (TypeReferenceHandle)type.ResolutionScope) + "+" + simple;
        var ns = md.GetString(type.Namespace);
        return string.IsNullOrEmpty(ns) ? simple : ns + "." + simple;
    }

    private static string? ReferenceAssemblyName(MetadataReader md, TypeReferenceHandle handle)
    {
        var scope = md.GetTypeReference(handle).ResolutionScope;
        return scope.Kind switch
        {
            HandleKind.AssemblyReference => md.GetString(
                md.GetAssemblyReference((AssemblyReferenceHandle)scope).Name),
            HandleKind.TypeReference => ReferenceAssemblyName(md, (TypeReferenceHandle)scope),
            _ => null,
        };
    }

    private static string ExportedName(MetadataReader md, ExportedTypeHandle handle)
    {
        var type = md.GetExportedType(handle);
        var simple = md.GetString(type.Name);
        if (type.Implementation.Kind == HandleKind.ExportedType)
            return ExportedName(md, (ExportedTypeHandle)type.Implementation) + "+" + simple;
        var ns = md.GetString(type.Namespace);
        return string.IsNullOrEmpty(ns) ? simple : ns + "." + simple;
    }

    private static string? ExportedAssemblyName(MetadataReader md, ExportedTypeHandle handle)
    {
        var implementation = md.GetExportedType(handle).Implementation;
        return implementation.Kind switch
        {
            HandleKind.AssemblyReference => md.GetString(
                md.GetAssemblyReference((AssemblyReferenceHandle)implementation).Name),
            HandleKind.ExportedType => ExportedAssemblyName(md, (ExportedTypeHandle)implementation),
            _ => null,
        };
    }
}

internal sealed record InnerCatalogEntry(
    string AssemblyIdentity,
    string MetadataName,
    int CapturedCount,
    int[] SemanticArgumentOrder,
    string DefinitionPath);

// A TypeRef does not carry custom attributes. Resolve the captured inner width through the defining TypeDef in the
// batch reference universe, keyed by assembly + arity-bearing metadata path. This lets assembly B re-export
// A.Outer<T>.Inner<U> in a signature without leaking the CLR capture prefix into B's projected KLIB.
internal sealed class InnerReferenceCatalog
{
    private readonly Dictionary<string, InnerCatalogEntry> _entries;

    private InnerReferenceCatalog(IEnumerable<InnerCatalogEntry> entries)
    {
        _entries = new Dictionary<string, InnerCatalogEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var key = Key(entry.AssemblyIdentity, entry.MetadataName);
            if (_entries.TryGetValue(key, out var existing) &&
                (existing.CapturedCount != entry.CapturedCount ||
                 !existing.SemanticArgumentOrder.SequenceEqual(entry.SemanticArgumentOrder) ||
                 !StringComparer.Ordinal.Equals(existing.DefinitionPath, entry.DefinitionPath)))
                throw new InvalidOperationException(
                    $"Kotlin inner type '{entry.MetadataName}' is ambiguous for assembly '{entry.AssemblyIdentity}'");
            _entries[key] = entry;
        }
    }

    public static InnerReferenceCatalog Discover(IEnumerable<ReferenceMetadataSnapshot> inputs)
    {
        var assemblies = inputs.ToArray();
        var entries = new List<InnerCatalogEntry>();
        foreach (var assembly in assemblies)
        {
            var path = assembly.Path;
            var md = assembly.Reader;
            var attrs = new MetadataAttributes(md);
            if (!attrs.IsDotKtAssembly) continue;
            var assemblyIdentity = AssemblyIdentity(md);
            foreach (var handle in md.TypeDefinitions)
            {
                if (attrs.TypeFacts(handle)?.InnerCaptured is not int captured)
                    continue;
                var parameterCount = md.GetTypeDefinition(handle).GetGenericParameters().Count;
                if (captured < 0 || captured > parameterCount)
                    throw new InvalidDataException(
                        $"Kotlin inner type '{DefinitionName(md, handle)}' carries invalid captured count {captured}");
                entries.Add(new InnerCatalogEntry(
                    assemblyIdentity, DefinitionName(md, handle), captured,
                    SemanticArgumentOrder(md, handle), path));
            }
        }
        var forwarders = new List<(string ForwardingIdentity, string TargetIdentity, string MetadataName)>();
        foreach (var assembly in assemblies)
        {
            var md = assembly.Reader;
            var forwardingIdentity = AssemblyIdentity(md);
            foreach (var handle in md.ExportedTypes)
            {
                var exported = md.GetExportedType(handle);
                const TypeAttributes Forwarder = (TypeAttributes)0x00200000;
                if ((exported.Attributes & Forwarder) == 0) continue;
                var targetIdentity = ExportedAssemblyIdentity(md, handle);
                if (targetIdentity is null) continue;
                var metadataName = ExportedName(md, handle);
                forwarders.Add((forwardingIdentity, targetIdentity, metadataName));
            }
        }

        // ECMA forwarding normally exports only the top-level Outer. A nested TypeRef is scoped through that
        // forwarded Outer TypeRef, so alias every trusted inner below the forwarded path. Resolve to a fixed point:
        // Facade2 -> Facade1 -> Definition must work regardless of input ordering, and Facade1's alias is itself the
        // source from which Facade2 is derived.
        var all = new InnerReferenceCatalog(entries);
        var changed = true;
        while (changed)
        {
            changed = false;
            var additions = new List<InnerCatalogEntry>();
            foreach (var forwarder in forwarders)
                foreach (var target in all._entries.Values.Where(entry =>
                    StringComparer.Ordinal.Equals(entry.AssemblyIdentity, forwarder.TargetIdentity) &&
                    (StringComparer.Ordinal.Equals(entry.MetadataName, forwarder.MetadataName) ||
                     entry.MetadataName.StartsWith(forwarder.MetadataName + "+", StringComparison.Ordinal))))
                {
                    var alias = target with { AssemblyIdentity = forwarder.ForwardingIdentity };
                    if (!all._entries.ContainsKey(Key(alias.AssemblyIdentity, alias.MetadataName)))
                    {
                        additions.Add(alias);
                        changed = true;
                    }
                }
            if (changed) all = new InnerReferenceCatalog(all._entries.Values.Concat(additions));
        }
        return all;
    }

    public bool TryResolve(MetadataReader reader, TypeReferenceHandle handle, out InnerCatalogEntry entry)
    {
        var assemblyIdentity = ReferenceAssemblyIdentity(reader, handle);
        if (assemblyIdentity is not null && TryGet(assemblyIdentity, ReferenceName(reader, handle), out entry))
            return true;
        entry = null!;
        return false;
    }

    private bool TryGet(string assemblyIdentity, string metadataName, out InnerCatalogEntry entry) =>
        _entries.TryGetValue(Key(assemblyIdentity, metadataName), out entry!);

    private static string Key(string assemblyIdentity, string metadataName) => assemblyIdentity + "\0" + metadataName;

    private static string DefinitionName(MetadataReader md, TypeDefinitionHandle handle)
    {
        var def = md.GetTypeDefinition(handle);
        var simple = md.GetString(def.Name);
        var parent = def.GetDeclaringType();
        if (!parent.IsNil) return DefinitionName(md, parent) + "+" + simple;
        var ns = md.GetString(def.Namespace);
        return string.IsNullOrEmpty(ns) ? simple : ns + "." + simple;
    }

    internal static int[] SemanticArgumentOrder(MetadataReader md, TypeDefinitionHandle handle)
    {
        var definition = md.GetTypeDefinition(handle);
        var total = definition.GetGenericParameters().Count;
        var parent = definition.GetDeclaringType();
        if (parent.IsNil) return Enumerable.Range(0, total).ToArray();
        var parentTotal = md.GetTypeDefinition(parent).GetGenericParameters().Count;
        if (parentTotal > total)
            throw new InvalidDataException(
                $"nested type '{DefinitionName(md, handle)}' declares fewer generic slots than its owner");
        return Enumerable.Range(parentTotal, total - parentTotal)
            .Concat(SemanticArgumentOrder(md, parent))
            .ToArray();
    }

    private static string ReferenceName(MetadataReader md, TypeReferenceHandle handle)
    {
        var type = md.GetTypeReference(handle);
        var simple = md.GetString(type.Name);
        if (type.ResolutionScope.Kind == HandleKind.TypeReference)
            return ReferenceName(md, (TypeReferenceHandle)type.ResolutionScope) + "+" + simple;
        var ns = md.GetString(type.Namespace);
        return string.IsNullOrEmpty(ns) ? simple : ns + "." + simple;
    }

    private static string AssemblyIdentity(MetadataReader md)
    {
        if (!md.IsAssembly) throw new InvalidDataException("inner catalog requires an assembly definition");
        var assembly = md.GetAssemblyDefinition();
        return AssemblyIdentity(md.GetString(assembly.Name), assembly.Version, md.GetString(assembly.Culture),
            md.GetBlobBytes(assembly.PublicKey), publicKey: true);
    }

    private static string? ReferenceAssemblyIdentity(MetadataReader md, TypeReferenceHandle handle)
    {
        var scope = md.GetTypeReference(handle).ResolutionScope;
        return scope.Kind switch
        {
            HandleKind.AssemblyReference => AssemblyIdentity(md, (AssemblyReferenceHandle)scope),
            HandleKind.TypeReference => ReferenceAssemblyIdentity(md, (TypeReferenceHandle)scope),
            _ => null,
        };
    }

    private static string AssemblyIdentity(MetadataReader md, AssemblyReferenceHandle handle)
    {
        var assembly = md.GetAssemblyReference(handle);
        return AssemblyIdentity(md.GetString(assembly.Name), assembly.Version, md.GetString(assembly.Culture),
            md.GetBlobBytes(assembly.PublicKeyOrToken),
            publicKey: (assembly.Flags & AssemblyFlags.PublicKey) != 0);
    }

    private static string AssemblyIdentity(string name, Version version, string culture, byte[] key, bool publicKey)
    {
        var assembly = new AssemblyName(name)
        {
            Version = version,
            CultureName = string.IsNullOrEmpty(culture) ? null : culture,
        };
        if (key.Length != 0)
        {
            if (publicKey) assembly.SetPublicKey(key);
            else assembly.SetPublicKeyToken(key);
        }
        return assembly.FullName
            ?? throw new InvalidDataException($"could not form assembly identity for '{name}'");
    }

    private static string ExportedName(MetadataReader md, ExportedTypeHandle handle)
    {
        var type = md.GetExportedType(handle);
        var simple = md.GetString(type.Name);
        if (type.Implementation.Kind == HandleKind.ExportedType)
            return ExportedName(md, (ExportedTypeHandle)type.Implementation) + "+" + simple;
        var ns = md.GetString(type.Namespace);
        return string.IsNullOrEmpty(ns) ? simple : ns + "." + simple;
    }

    private static string? ExportedAssemblyIdentity(MetadataReader md, ExportedTypeHandle handle)
    {
        var implementation = md.GetExportedType(handle).Implementation;
        return implementation.Kind switch
        {
            HandleKind.AssemblyReference => AssemblyIdentity(md, (AssemblyReferenceHandle)implementation),
            HandleKind.ExportedType => ExportedAssemblyIdentity(md, (ExportedTypeHandle)implementation),
            _ => null,
        };
    }
}

internal sealed record CompanionCatalogEntry(
    string AssemblyIdentity,
    string? ClassifierAssembly,
    string MetadataName,
    string SemanticPackage,
    string[] SemanticClasses,
    string DefinitionPath);

// A TypeRef carries only the CLR carrier identity. Recovering its Kotlin companion identity therefore requires the
// compiler-owned carrier on the referenced TypeDef. Build that trusted relation once from the complete resolved
// reference set and give every worker the same exact (assembly identity, metadata name) catalog. No CLR suffix or
// source-name convention participates in the lookup.
internal sealed class CompanionReferenceCatalog
{
    private readonly Dictionary<string, CompanionCatalogEntry> _entries;

    private CompanionReferenceCatalog(IEnumerable<CompanionCatalogEntry> entries)
    {
        _entries = new Dictionary<string, CompanionCatalogEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var key = Key(entry.AssemblyIdentity, entry.MetadataName);
            if (_entries.TryGetValue(key, out var existing) &&
                (!StringComparer.Ordinal.Equals(existing.SemanticPackage, entry.SemanticPackage) ||
                 !existing.SemanticClasses.SequenceEqual(entry.SemanticClasses, StringComparer.Ordinal) ||
                 !StringComparer.Ordinal.Equals(existing.DefinitionPath, entry.DefinitionPath)))
                throw new InvalidOperationException(
                    $"companion carrier '{entry.MetadataName}' is ambiguous for assembly '{entry.AssemblyIdentity}'");
            _entries[key] = entry;
        }
    }

    public static CompanionReferenceCatalog Discover(IEnumerable<ReferenceMetadataSnapshot> inputs)
    {
        var assemblies = inputs.ToArray();
        var definitions = new List<CompanionCatalogEntry>();
        foreach (var assembly in assemblies)
        {
            var path = assembly.Path;
            var md = assembly.Reader;
            foreach (var (handle, association) in SignatureDecoderSeeds.Attributes(md).CompanionAssociations)
            {
                var (owner, _, carrier) = association;
                if (carrier.Visibility is not ("public" or "protected") ||
                    !PublicTypeCatalog.HasProjectedVisibility(md, owner) || !PublicTypeCatalog.HasProjectedVisibility(md, handle))
                    continue;
                var semanticPackage = SignatureDecoderSeeds.DefinitionKotlinPackage(md, owner);
                definitions.Add(new CompanionCatalogEntry(
                    AssemblyIdentity(md),
                    SignatureDecoderSeeds.ClassifierAssembly(md),
                    DefinitionName(md, handle),
                    semanticPackage,
                    SourceClasses(carrier, semanticPackage),
                    path));
            }
        }

        var result = new CompanionReferenceCatalog(definitions);
        var aliases = new List<CompanionCatalogEntry>();
        foreach (var assembly in assemblies)
        {
            var md = assembly.Reader;
            var forwardingIdentity = AssemblyIdentity(md);
            foreach (var handle in md.ExportedTypes)
            {
                var exported = md.GetExportedType(handle);
                const TypeAttributes Forwarder = (TypeAttributes)0x00200000;
                if ((exported.Attributes & Forwarder) == 0) continue;
                var targetIdentity = ExportedAssemblyIdentity(md, handle);
                if (targetIdentity is null) continue;
                var metadataName = ExportedName(md, handle);
                if (!result.TryGet(targetIdentity, metadataName, out var target)) continue;
                aliases.Add(target with
                {
                    AssemblyIdentity = forwardingIdentity,
                    MetadataName = metadataName,
                });
            }
        }
        return aliases.Count == 0
            ? result
            : new CompanionReferenceCatalog(definitions.Concat(aliases));
    }

    public bool TryResolve(
        MetadataReader reader,
        TypeReferenceHandle handle,
        out CompanionCatalogEntry entry)
    {
        var assemblyIdentity = ReferenceAssemblyIdentity(reader, handle);
        if (assemblyIdentity is not null &&
            TryGet(assemblyIdentity, ReferenceName(reader, handle), out entry))
            return true;
        entry = null!;
        return false;
    }

    private bool TryGet(string assemblyIdentity, string metadataName, out CompanionCatalogEntry entry) =>
        _entries.TryGetValue(Key(assemblyIdentity, metadataName), out entry!);

    private static string Key(string assemblyIdentity, string metadataName) =>
        assemblyIdentity + "\0" + metadataName;

    private static string[] SourceClasses(CompanionTypeMetadata carrier, string package)
    {
        var relativeOwner = package.Length == 0
            ? carrier.Owner
            : carrier.Owner.StartsWith(package + ".", StringComparison.Ordinal)
                ? carrier.Owner[(package.Length + 1)..]
                : throw new InvalidDataException(
                    $"semantic companion owner '{carrier.Owner}' is outside Kotlin package '{package}'");
        return relativeOwner.Split('.').Append(carrier.Name).ToArray();
    }

    internal static string? DefinitionSourceName(MetadataReader md, TypeDefinitionHandle handle) =>
        SignatureDecoderSeeds.Attributes(md).CompanionAssociations.TryGetValue(handle, out var association)
            ? association.Facts.Owner + "." + association.Facts.Name : null;

    internal static TypeDefinitionHandle DefinitionSourceOwner(MetadataReader md, TypeDefinitionHandle handle) =>
        SignatureDecoderSeeds.Attributes(md).CompanionAssociations.GetValueOrDefault(handle)?.Owner ?? default;

    internal static (string Package, string[] Classes)? DefinitionSourcePath(MetadataReader md, TypeDefinitionHandle handle)
    {
        if (!SignatureDecoderSeeds.Attributes(md).CompanionAssociations.TryGetValue(handle, out var association))
            return null;
        var package = SignatureDecoderSeeds.DefinitionKotlinPackage(md, association.Owner);
        return (package, SourceClasses(association.Facts, package));
    }

    private static string DefinitionName(MetadataReader md, TypeDefinitionHandle handle)
    {
        var def = md.GetTypeDefinition(handle);
        var simple = md.GetString(def.Name);
        var parent = def.GetDeclaringType();
        if (!parent.IsNil) return DefinitionName(md, parent) + "+" + simple;
        var ns = md.GetString(def.Namespace);
        return string.IsNullOrEmpty(ns) ? simple : ns + "." + simple;
    }

    private static string ReferenceName(MetadataReader md, TypeReferenceHandle handle)
    {
        var type = md.GetTypeReference(handle);
        var simple = md.GetString(type.Name);
        if (type.ResolutionScope.Kind == HandleKind.TypeReference)
            return ReferenceName(md, (TypeReferenceHandle)type.ResolutionScope) + "+" + simple;
        var ns = md.GetString(type.Namespace);
        return string.IsNullOrEmpty(ns) ? simple : ns + "." + simple;
    }

    private static string AssemblyIdentity(MetadataReader md)
    {
        if (!md.IsAssembly) throw new InvalidDataException("companion carrier catalog requires an assembly definition");
        var assembly = md.GetAssemblyDefinition();
        return AssemblyIdentity(
            md.GetString(assembly.Name),
            assembly.Version,
            md.GetString(assembly.Culture),
            md.GetBlobBytes(assembly.PublicKey),
            publicKey: true);
    }

    private static string? ReferenceAssemblyIdentity(MetadataReader md, TypeReferenceHandle handle)
    {
        var scope = md.GetTypeReference(handle).ResolutionScope;
        if (scope.Kind == HandleKind.TypeReference)
            return ReferenceAssemblyIdentity(md, (TypeReferenceHandle)scope);
        if (scope.Kind != HandleKind.AssemblyReference) return null;
        var assembly = md.GetAssemblyReference((AssemblyReferenceHandle)scope);
        return AssemblyIdentity(
            md.GetString(assembly.Name),
            assembly.Version,
            md.GetString(assembly.Culture),
            md.GetBlobBytes(assembly.PublicKeyOrToken),
            publicKey: (assembly.Flags & AssemblyFlags.PublicKey) != 0);
    }

    private static string AssemblyIdentity(
        string name,
        Version version,
        string culture,
        byte[] key,
        bool publicKey)
    {
        var assembly = new AssemblyName(name)
        {
            Version = version,
            CultureName = string.IsNullOrEmpty(culture) ? null : culture,
        };
        if (key.Length != 0)
        {
            if (publicKey) assembly.SetPublicKey(key);
            else assembly.SetPublicKeyToken(key);
        }
        return assembly.FullName
            ?? throw new InvalidDataException($"could not form assembly identity for '{name}'");
    }

    private static string ExportedName(MetadataReader md, ExportedTypeHandle handle)
    {
        var type = md.GetExportedType(handle);
        var simple = md.GetString(type.Name);
        if (type.Implementation.Kind == HandleKind.ExportedType)
            return ExportedName(md, (ExportedTypeHandle)type.Implementation) + "+" + simple;
        var ns = md.GetString(type.Namespace);
        return string.IsNullOrEmpty(ns) ? simple : ns + "." + simple;
    }

    private static string? ExportedAssemblyIdentity(MetadataReader md, ExportedTypeHandle handle)
    {
        var implementation = md.GetExportedType(handle).Implementation;
        if (implementation.Kind == HandleKind.ExportedType)
            return ExportedAssemblyIdentity(md, (ExportedTypeHandle)implementation);
        if (implementation.Kind != HandleKind.AssemblyReference) return null;
        var assembly = md.GetAssemblyReference((AssemblyReferenceHandle)implementation);
        return AssemblyIdentity(
            md.GetString(assembly.Name),
            assembly.Version,
            md.GetString(assembly.Culture),
            md.GetBlobBytes(assembly.PublicKeyOrToken),
            publicKey: (assembly.Flags & AssemblyFlags.PublicKey) != 0);
    }
}

internal sealed record Fragment(string PackageName, PackageFragment Message);

internal sealed class ArityNames
{
    private readonly HashSet<string> _clashes;

    private ArityNames(HashSet<string> clashes) => _clashes = clashes;

    public static ArityNames Create(MetadataReader md, string? inherited)
    {
        var clashes = (inherited ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);
        string ScopeOf(TypeDefinitionHandle handle)
        {
            var definition = md.GetTypeDefinition(handle);
            var parent = definition.GetDeclaringType();
            var name = md.GetString(definition.Name);
            if (!parent.IsNil) return ScopeOf(parent) + "." + name;
            var ns = md.GetString(definition.Namespace);
            return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
        }
        var local = md.TypeDefinitions
            .Select(h => (Handle: h, Definition: md.GetTypeDefinition(h)))
            .Where(x =>
            {
                var visibility = x.Definition.Attributes & TypeAttributes.VisibilityMask;
                return x.Definition.GetDeclaringType().IsNil
                    ? visibility == TypeAttributes.Public
                    : visibility is TypeAttributes.NestedPublic
                        or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem;
            })
            .Select(x => (
                Scope: x.Definition.GetDeclaringType().IsNil
                    ? md.GetString(x.Definition.Namespace)
                    : ScopeOf(x.Definition.GetDeclaringType()),
                Name: md.GetString(x.Definition.Name)))
            .GroupBy(x => FullName(x.Scope, Strip(x.Name)), StringComparer.Ordinal);
        foreach (var family in local)
            if (family.Select(x => Arity(x.Name)).Distinct().Skip(1).Any())
                clashes.Add(family.Key);
        return new ArityNames(clashes);
    }

    public string Simple(string ns, string metadataName)
    {
        var simple = Strip(metadataName);
        var arity = Arity(metadataName);
        return arity > 0 && _clashes.Contains(FullName(ns, simple))
            ? simple + arity.ToString(CultureInfo.InvariantCulture)
            : simple;
    }

    public string Full(string ns, string metadataName) => FullName(ns, Simple(ns, metadataName));

    private static int Arity(string name)
    {
        var tick = name.IndexOf('`');
        return tick >= 0 && int.TryParse(name[(tick + 1)..], out var value) ? value : 0;
    }

    private static string Strip(string name) =>
        name.Contains('`') ? name[..name.IndexOf('`')] : name;

    private static string FullName(string ns, string name) =>
        string.IsNullOrEmpty(ns) ? name : ns + "." + name;
}

internal sealed partial class AssemblyScanner : IDisposable
{
    private sealed record ProjectedFunction(
        MethodDefinitionHandle Handle,
        Function Declaration,
        ImmutableArray<string> PhysicalParameters);

    private sealed record ProjectedConstructor(
        MethodDefinitionHandle Handle,
        Constructor Declaration,
        ImmutableArray<string> PhysicalParameters);

    private sealed record AttributeNamedArgument(string Kind, string Name, KType Type, bool? ClassLiteralArray);

    private sealed record LocalInterfaceInstance(
        ResolvedTypeDefinition Definition,
        KType Type,
        TypeNode.Fqn NativeType,
        PublicTypeSurface Surface,
        int Depth);

    private sealed record InheritedDefaultImplementation(
        ResolvedTypeDefinition Interface,
        MethodDefinitionHandle Declaration,
        string Name,
        ImmutableArray<KType> InterfaceArguments,
        SignatureDecoder Signatures,
        string? PropertyName,
        int AccessorKind,
        string? AssociationKey,
        string SlotKey,
        bool IsAbstract,
        int Depth,
        bool IsExplicit,
        TypeNode.Fqn? NativeOwner = null,
        EventDefinitionHandle EventDefinition = default)
    {
        public MetadataReader Reader => Interface.Reader;
    }

    readonly ConcurrentDictionary<TypeDefinitionHandle, IReadOnlySet<int>> _valueOwnerParameters = new();

    IReadOnlySet<int>? ValueOwnerParameters(GenericContext context)
    {
        if (context.TypeParameterIds.Count == 0) return null;
        return _valueOwnerParameters.GetOrAdd(context.Type, static (_, state) => state.Ids
            .Where(pair => (state.Reader.GetGenericParameter(pair.Key).Attributes
                & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0)
            .Select(pair => pair.Value).ToHashSet(), (Reader: _md, Ids: context.TypeParameterIds));
    }

    private readonly MetadataReader _md;
    private readonly string _definitionPath;
    private readonly MetadataAttributes _attrs;
    private readonly KotlinSourceMetadata _sourceMetadata;
    private readonly Dictionary<TypeDefinitionHandle, string> _hiddenAnnotationDependencies;
    private readonly SourceInterfaceViews _sourceViews;
    private readonly ArityNames _arityNames;
    private readonly DelegateReferenceCatalog _delegateCatalog;
    private readonly CompanionReferenceCatalog _companionCatalog;
    private readonly InnerReferenceCatalog _innerCatalog;
    private readonly PublicTypeCatalog _publicTypeCatalog;
    private readonly Dictionary<TypeDefinitionHandle, CompanionTypeMetadata> _companionCarriers = new();
    private readonly HashSet<TypeDefinitionHandle> _physicalCompanionCarriers = new();
    private readonly HashSet<TypeDefinitionHandle> _existentialCarriers = new();
    private readonly Dictionary<TypeDefinitionHandle, TypeDefinitionHandle> _genericStaticCarriers = new();
    private readonly Dictionary<TypeDefinitionHandle, TypeDefinitionHandle> _genericStaticCarrierByOwner = new();
    private readonly HashSet<TypeDefinitionHandle> _protectedStaticNested = new();
    private readonly Dictionary<TypeDefinitionHandle, TypeDefinitionHandle> _liftedCompanions = new();
    private readonly HashSet<FieldDefinitionHandle> _singletonInstanceFields = new();
    private readonly Dictionary<TypeDefinitionHandle, string> _semanticOwnerNames = new();
    private readonly CSharp14ExtensionCatalog _csharp14Extensions;
    private readonly SignatureDecoderSeeds _signatureSeeds;
    private readonly ExternalSignatureDecoderCache _externalSignatureDecoders;

    public AssemblyScanner(
        string definitionPath,
        PEReader pe,
        MetadataReader md,
        ArityNames arityNames,
        string? inheritedArityClashes,
        DelegateReferenceCatalog delegateCatalog,
        CompanionReferenceCatalog companionCatalog,
        InnerReferenceCatalog innerCatalog,
        PublicTypeCatalog publicTypeCatalog,
        SourceInterfaceViews sourceViews)
    {
        _definitionPath = Path.GetFullPath(definitionPath);
        _md = md;
        _attrs = SignatureDecoderSeeds.Attributes(md);
        _sourceMetadata = new KotlinSourceMetadata(md, _attrs);
        _sourceViews = sourceViews;
        _attrs.ValidateDeclarationIdentities();
        _attrs.ValidateSlots();
        _attrs.ValidateMembers();
        _attrs.ValidateTypeMetadata();
        _ = _attrs.RichEnums;
        ValidateKotlinExtensionReceiverCarriers();
        _arityNames = arityNames;
        _hiddenAnnotationDependencies = _sourceMetadata.HiddenAnnotationDependencies(md, KotlinDefinitionPath);
        _externalSignatureDecoders = new ExternalSignatureDecoderCache(inheritedArityClashes);
        _delegateCatalog = delegateCatalog;
        _companionCatalog = companionCatalog;
        _innerCatalog = innerCatalog;
        _publicTypeCatalog = publicTypeCatalog;
        _signatureSeeds = SignatureDecoderSeeds.Discover(md, arityNames);
        _csharp14Extensions = CSharp14ExtensionCatalog.Discover(pe, md, _attrs);
        var semanticTypeRows = md.TypeDefinitions
            .Select(handle => (
                Handle: handle,
                Name: KotlinFullName(handle),
                Arity: md.GetTypeDefinition(handle).GetGenericParameters().Count))
            .ToArray();
        var semanticTypes = semanticTypeRows
            .GroupBy(x => (x.Name, x.Arity))
            .ToDictionary(g => g.Key, g => g.Select(x => x.Handle).ToArray());
        if (_attrs.IsDotKtAssembly)
        {
            foreach (var handle in md.TypeDefinitions)
            {
                var facts = _attrs.TypeFacts(handle);
                if (facts?.ManagedReference is not null || facts?.HasFlag(KotlinTypeFlags.ConstructedDispatch) == true)
                {
                    _existentialCarriers.Add(handle);
                    continue;
                }
                if (!_attrs.Has(handle, "System.Runtime.CompilerServices.CompilerGeneratedAttribute", requireTrust: false)
                    || facts?.Representation is not TypeNode.Fqn { Args: { Length: > 0 } args } semantic
                    || !args.All(arg => arg is TypeNode.Star))
                    continue;
                var carrier = md.GetTypeDefinition(handle);
                if ((carrier.Attributes & TypeAttributes.Interface) == 0
                    || carrier.GetGenericParameters().Count != 0)
                    throw new InvalidDataException(
                        $"Kotlin existential carrier '{MetadataTypeName(handle)}' must be a non-generic interface");
                if (!semanticTypes.TryGetValue((semantic.Name, args.Length), out var owners) || owners.Length != 1)
                    throw new InvalidDataException(
                        $"Kotlin existential owner '{semantic.Name}' arity {args.Length} resolved to "
                        + $"{(owners is null ? 0 : owners.Length)} physical types");
                _existentialCarriers.Add(handle);
            }
        }
        foreach (var (handle, association) in _attrs.CompanionAssociations)
        {
            var (ownerHandle, singleton, carrier) = association;
            _singletonInstanceFields.Add(singleton);
            // The validated carrier is also the authoritative semantic identity of its public owner. Record that
            // fact even when the association itself is private/internal and therefore source-invisible: a class
            // nested below a generic owner is physically lifted with `$`, and projecting that physical spelling
            // would lose its Kotlin nested identity merely because its own companion is hidden.
            _semanticOwnerNames[ownerHandle] = carrier.Owner;
            // A trusted compiler carrier never represents an ordinary Kotlin nested class. Keep every validated
            // physical TypeDef out of ordinary projection even when its semantic association is private/internal;
            // otherwise a NestedPublic `$Secret` implementation carrier falls through as a raw KLIB declaration.
            _physicalCompanionCarriers.Add(handle);

            // Private/internal associations stay source-invisible. A protected association is visible to subclasses
            // and therefore must be projected; its lifted carrier is a public physical bridge because a subclass of
            // the OUTER is unrelated to that carrier in CLR inheritance. ProjectClass restores protected Kotlin flags.
            if (carrier.Visibility is not ("public" or "protected") ||
                !PublicTypeCatalog.HasProjectedVisibility(md, ownerHandle) || !PublicTypeCatalog.HasProjectedVisibility(md, handle))
                continue;
            _companionCarriers.Add(handle, carrier);
            _liftedCompanions.Add(ownerHandle, handle);
        }

        foreach (var handle in md.TypeDefinitions)
        {
            if (_attrs.TypeFacts(handle)?.Statics is not { } statics) continue;
            var ownerName = statics.Owner;
            var definition = md.GetTypeDefinition(handle);
            if ((definition.Attributes & TypeAttributes.VisibilityMask) is not (TypeAttributes.Public or TypeAttributes.NestedPublic))
                throw new InvalidDataException(
                    $"KotlinStaticCarrier '{MetadataTypeName(handle)}' must be public");
            var ownerMatches = md.TypeDefinitions.Where(candidate =>
                KotlinFullName(candidate) == ownerName &&
                md.GetTypeDefinition(candidate).GetGenericParameters().Count > 0).ToArray();
            if (definition.GetGenericParameters().Count != 0 || ownerMatches.Length != 1 ||
                !_attrs.Has(handle, "System.Runtime.CompilerServices.CompilerGeneratedAttribute", requireTrust: false))
                throw new InvalidDataException(
                    $"malformed KotlinStaticCarrier '{MetadataTypeName(handle)}' for '{ownerName}'");
            ValidateGenericStaticCarrierMembers(handle);
            if (!statics.ProtectedNested.IsDefault)
            {
                foreach (var name in statics.ProtectedNested)
                {
                    var matches = definition.GetNestedTypes().Where(candidate =>
                        StripArity(md.GetString(md.GetTypeDefinition(candidate).Name)) == name).Take(2).ToArray();
                    if (matches is not [var child] || !_protectedStaticNested.Add(child))
                        throw new InvalidDataException($"invalid protected static nested classifier '{name}'");
                }
            }
            if (!_genericStaticCarriers.TryAdd(handle, ownerMatches[0]) ||
                !_genericStaticCarrierByOwner.TryAdd(ownerMatches[0], handle))
                throw new InvalidDataException($"multiple KotlinStaticCarrier declarations for '{ownerName}'");
        }

        // A trusted companion-extension carrier is compiler-owned metadata, so validate it over the complete
        // TypeDef/member universe before visibility filtering or ordinary class/file-facade projection. bir2cir
        // applies the same rule while indexing references: the carrier is valid only on a static member of a
        // Kotlin file facade, including private implementation members that dll2klib would otherwise skip.
        foreach (var handle in md.TypeDefinitions)
            ValidateCompanionExtensionPhysicalMembers(handle, md.GetTypeDefinition(handle));
    }

    public IReadOnlyList<Fragment> Scan(SemaphoreSlim workers)
    {
        var visible = _md.TypeDefinitions
            .Select(h => (Handle: h, Definition: _md.GetTypeDefinition(h)))
            .Where(x => x.Definition.GetDeclaringType().IsNil &&
                (_hiddenAnnotationDependencies.ContainsKey(x.Handle) || PublicTypeCatalog.HasProjectedVisibility(_md, x.Handle)))
            .Where(x => !_physicalCompanionCarriers.Contains(x.Handle))
            .Where(x => !_existentialCarriers.Contains(x.Handle))
            .Where(x => !_genericStaticCarriers.ContainsKey(x.Handle))
            .Where(x => _md.GetString(x.Definition.Name) != "<Module>")
            .GroupBy(x => _md.GetString(x.Definition.Namespace), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

        var packages = visible.Keys.Concat(_sourceMetadata.Packages).Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var projected = new Fragment?[packages.Length];
        var failures = new Exception?[packages.Length];
        var helpers = new List<Task>(3);
        var next = -1;
        try { RunPackages(borrowWorkers: true); }
        finally { Task.WaitAll(helpers.ToArray()); }
        if (failures.FirstOrDefault(error => error is not null) is { } failure)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();

        void RunPackages(bool borrowWorkers)
        {
            for (var index = Interlocked.Increment(ref next); index < packages.Length;
                 index = Interlocked.Increment(ref next))
            {
                // The caller owns one worker. Borrow only currently spare tokens, never wait for a child token:
                // single-package assemblies keep the full assembly-level budget, and late large inputs can use it.
                if (borrowWorkers)
                    while (helpers.Count < 3 && Volatile.Read(ref next) + 1 < packages.Length && workers.Wait(0))
                    {
                        try
                        {
                            helpers.Add(Task.Run(() =>
                            {
                                try { RunPackages(borrowWorkers: false); }
                                finally { workers.Release(); }
                            }));
                        }
                        catch { workers.Release(); throw; }
                    }
                try { projected[index] = ProjectPackage(packages[index]); }
                catch (Exception error) { failures[index] = error; }
            }
        }
        var result = projected.OfType<Fragment>().ToList();
        // The KLIB reader probes root_package while resolving ordinary source,
        // even when this assembly has no root-package declarations. A packed
        // KLIB cannot represent an empty directory unless an entry is written,
        // so keep an explicit empty root fragment in every output.
        if (!result.Any(x => x.PackageName.Length == 0))
        {
            var names = new NameTable();
            var fragment = new PackageFragment
            {
                Package = new Package { PackageFqName = names.Package("") },
                IsEmpty = true,
                FqName = "",
                Strings = names.Strings,
                QualifiedNames = names.QualifiedNames,
            };
            result.Insert(0, new Fragment("", fragment));
        }
        return result;

        Fragment? ProjectPackage(string packageName)
        {
            var package = visible.GetValueOrDefault(packageName) ?? [];
            var names = new NameTable();
            var fragment = new PackageFragment
            {
                Package = new Package(),
                IsEmpty = false,
                FqName = packageName,
            };
            fragment.Package.PackageFqName = names.Package(packageName);
            var signatures = new SignatureDecoder(
                _md, names, _attrs, _arityNames, _delegateCatalog, _companionCatalog, _innerCatalog,
                _signatureSeeds,
                _externalSignatureDecoders,
                _publicTypeCatalog,
                SemanticCompanionTypeNames(names));
            var projectedBySemanticName = new Dictionary<string, Class>(StringComparer.Ordinal);

            foreach (var (handle, def) in package.OrderBy(x => _md.GetString(x.Definition.Name), StringComparer.Ordinal))
            {
                if (_attrs.TypeFacts(handle)?.Role == KotlinTypeRole.FileFacade)
                {
                    ReadFileFacade(handle, def, fragment.Package, names, signatures);
                    continue;
                }
                var semanticName = _semanticOwnerNames.GetValueOrDefault(handle);
                var klass = ReadClass(
                    handle,
                    def,
                    names,
                    signatures,
                    semanticClassName: semanticName is null ? null : SemanticClassName(handle, names, semanticName),
                    operatorPackage: fragment.Package);
                MergeGenericStaticCarrier(handle, klass, names, signatures);
                fragment.Class.Add(klass);
                fragment.ClassName.Add(klass.FqName);
                var projectedName = semanticName ?? KotlinFullName(handle);
                if (!projectedBySemanticName.TryAdd(projectedName, klass))
                    throw new InvalidDataException(
                        $"multiple visible CLR types project Kotlin class '{projectedName}'");
                AddCompanion(handle, klass, fragment, names, signatures);
                ReadNestedClasses(handle, klass, fragment, names, signatures);
                if (_genericStaticCarrierByOwner.TryGetValue(handle, out var staticCarrier))
                    ReadNestedClasses(staticCarrier, klass, fragment, names, signatures);
                if (!_hiddenAnnotationDependencies.ContainsKey(handle))
                {
                    ReadCSharpExtensions(handle, def, fragment.Package, names, signatures);
                    ReadCSharp14StaticExtensions(handle, fragment.Package, names, signatures);
                }
            }
            foreach (var (semanticName, klass) in projectedBySemanticName)
            {
                var parentSeparator = semanticName.LastIndexOf('.');
                if (parentSeparator >= 0 &&
                    projectedBySemanticName.TryGetValue(semanticName[..parentSeparator], out var semanticParent) &&
                    !ReferenceEquals(semanticParent, klass))
                {
                    var childName = semanticName[(parentSeparator + 1)..];
                    if (!semanticParent.NestedClassName.Select(names.StringValue).Contains(childName))
                        semanticParent.NestedClassName.Add(names.String(childName));
                }
            }
            RemoveShadowedComparisonViews(fragment.Package, names);
            MarkLowPriorityDelegateOverloads(fragment.Package.Function, names);
            _sourceMetadata.Project(packageName, fragment, names, NativeKotlinSiteAnnotations);
            fragment.Strings = names.Strings;
            fragment.QualifiedNames = names.QualifiedNames;
            fragment.ClassifierAuthority.Add(names.ClassifierAuthorities);
            if (fragment.Class.Count != 0 ||
                fragment.Package.Function.Count != 0 ||
                fragment.Package.Property.Count != 0 ||
                fragment.Package.TypeAlias.Count != 0)
                return new Fragment(packageName, fragment);
            return null;
        }
    }

    private Class ReadClass(
        TypeDefinitionHandle handle,
        TypeDefinition def,
        NameTable names,
        SignatureDecoder signatures,
        int? semanticClassName = null,
        int? semanticKind = null,
        Package? operatorPackage = null)
    {
        var kotlinAbi = _attrs.OwnsKotlinAbi(handle);
        signatures = signatures.ForDeclaration(handle);
        if (operatorPackage != null && !CanPublishNamespaceOperators(handle)) operatorPackage = null;
        var metadataName = _md.GetString(def.Name);
        var metadataNamespace = _md.GetString(def.Namespace);
        var kotlinName = KotlinDefinitionPath(handle).Chain[^1];
        var isClrDelegate = IsSystemType(def.BaseType, "System", "MulticastDelegate");
        List<OverrideBase>? overrideBases = null;
        var isInterface = isClrDelegate || (def.Attributes & TypeAttributes.Interface) != 0;
        var isEnum = IsSystemType(def.BaseType, "System", "Enum");
        var isFlagsEnum = isEnum && IsExactSystemFlagsEnum(handle, def);
        var richEnumCarrier = _attrs.RichEnums.GetValueOrDefault(handle);
        var basicEnum = _attrs.ReadBasicEnum(handle);
        var isKotlinRichEnum = richEnumCarrier is not null;
        if (basicEnum is not null && !isEnum)
            throw new InvalidDataException(
                $"malformed [KotlinBasicEnum] carrier on '{MetadataTypeName(handle)}': target is not an enum");
        var isAnnotation = IsAttributeType(handle);
        // Kotlin annotation applications use one primary constructor. The CLR's MarshalAs pseudo-attribute
        // defines the enum as its source-facing form; the Int16 overload is for type-library import.
        var isSystemMarshalAs = isAnnotation && metadataName == "MarshalAsAttribute" &&
            metadataNamespace == "System.Runtime.InteropServices" &&
            AssemblySimpleName(_md) is "System.Runtime.InteropServices" or "System.Private.CoreLib" or "mscorlib";
        var isClrExceptionRoot =
            metadataNamespace == "System" &&
            metadataName == "Exception";
        var typeFacts = _attrs.TypeFacts(handle);
        var isObject = typeFacts?.HasFlag(KotlinTypeFlags.Object) == true;
        var isKotlinSealed = typeFacts?.HasFlag(KotlinTypeFlags.Sealed) == true;
        var isKotlinValue = typeFacts?.HasFlag(KotlinTypeFlags.Value) == true;
        var capturedOuterTypeParameters = typeFacts?.InnerCaptured;
        var isKotlinInner = capturedOuterTypeParameters is not null;
        var kind = semanticKind ?? (isKotlinRichEnum ? 2 : isObject ? 5 : isInterface ? 1 : isEnum ? 2 : isAnnotation ? 4 : 0);
        var modality = isKotlinRichEnum ? 0
            : isKotlinSealed ? 3
            : kind == 1 || (def.Attributes & TypeAttributes.Abstract) != 0 ? 2
            : (def.Attributes & TypeAttributes.Sealed) == 0 ? 1 : 0;
        var result = new Class
        {
            FqName = semanticClassName ?? ClassName(handle, names),
            Flags = Flags.Declaration(
                modality,
                kind,
                isValue: isKotlinValue,
                isData: typeFacts?.HasFlag(KotlinTypeFlags.Data) == true,
                isFun: isClrDelegate || typeFacts?.HasFlag(KotlinTypeFlags.FunInterface) == true,
                hasEnumEntries: isEnum || isKotlinRichEnum,
                isInner: isKotlinInner),
        };
        var clrVisibility = def.Attributes & TypeAttributes.VisibilityMask;
        if (clrVisibility is TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem
            || _protectedStaticNested.Contains(handle))
            result.Flags = Flags.AsProtected(result.Flags);
        if ((_hiddenAnnotationDependencies.GetValueOrDefault(handle) ?? _attrs.SourceTypeVisibility(handle)) is { } visibility)
            result.Flags = (result.Flags & ~0xE) | KotlinSourceMetadata.Visibility(visibility);
        var binding = ScopedExternalAnnotation(names, handle);
        result.ClassAnnotation.Add(binding);
        if (isAnnotation)
            result.ClassAnnotation.Add(KotlinMarkerAnnotations(handle, names));
        if (kotlinAbi)
            ApplyNativeKotlinTypeAnnotations(handle, names, result);
        result.Flags |= 1;
        if (_sourceViews.View(_definitionPath, ExactMetadataTypeName(handle)) is { } sourceView)
        {
            // The source protocol is a declaration of the binding's own assembly; both the supertype and the view
            // marker name it by that scope.
            result.Supertype.Add(signatures.NamedType(sourceView.Name, sourceView.Assembly));
            binding.Argument.Add(SourceViewArgument(names, sourceView.Name, sourceView.Assembly));
        }

        var typeParameterIds = new Dictionary<GenericParameterHandle, int>();
        var retainedTypeParameters = new Dictionary<GenericParameterHandle, TypeParameter>();
        var nullableTypeFrame = NullableFrameMetadata.TypeFrame(_attrs, handle);
        var capturedSourceIndices = Enumerable.Range(0, capturedOuterTypeParameters.GetValueOrDefault())
            .Select(index => nullableTypeFrame is null ? (int?)index : nullableTypeFrame.SourceIndex(index))
            .Where(index => index.HasValue).Select(index => index!.Value).ToHashSet();
        foreach (var gpHandle in def.GetGenericParameters())
        {
            var gp = _md.GetGenericParameter(gpHandle);
            var sourceIndex = nullableTypeFrame?.SourceIndex(gp.Index);
            if (nullableTypeFrame is not null && sourceIndex is null) continue;
            var id = sourceIndex ?? gp.Index;
            typeParameterIds[gpHandle] = id;
            if (capturedSourceIndices.Contains(id)) continue;
            var parameter = new TypeParameter
            {
                Id = id,
                Name = names.String(_md.GetString(gp.Name)),
                Variance = (gp.Attributes & GenericParameterAttributes.VarianceMask) switch
                {
                    GenericParameterAttributes.Covariant => TypeParameter.Types.Variance.Out,
                    GenericParameterAttributes.Contravariant => TypeParameter.Types.Variance.In,
                    _ => TypeParameter.Types.Variance.Inv,
                },
            };
            result.TypeParameter.Add(parameter);
            retainedTypeParameters[gpHandle] = parameter;
        }

        var typeContext = new GenericContext(handle, default, typeParameterIds);
        void ReconcileOverride(Function function, MethodDefinitionHandle body, GenericContext methodContext)
        {
            var method = _md.GetMethodDefinition(body);
            if (kotlinAbi || (method.Attributes & MethodAttributes.Virtual) == 0 ||
                ((method.Attributes & MethodAttributes.NewSlot) != 0 && def.GetMethodImplementations().Count == 0))
                return;
            ReconcileOverrideNullability(function, body, methodContext, names, signatures,
                overrideBases ??= OverrideBases(def, typeContext, names, signatures));
        }
        var attributeNamedArguments = isAnnotation
            ? ProjectAttributeNamedArguments(handle, def, names, signatures, typeContext)
            : Array.Empty<AttributeNamedArgument>();
        foreach (var (gpHandle, parameter) in retainedTypeParameters)
        {
            var gp = _md.GetGenericParameter(gpHandle);
            foreach (var constraint in KotlinNominalConstraints(_md, gp))
            {
                parameter.UpperBound.Add(
                    signatures.DecodeEntity(constraint.Type, typeContext, platform: false));
            }
        }
        if (isKotlinValue)
            AddValueClassRepresentation(handle, def, result, names, signatures, typeContext);
        var accessorPairs = KotlinAccessorPairs(handle, def, typeParameterIds);
        var customFieldAccessors = CustomFieldAccessors(def);
        var kotlinPropertyAccessorMethods = accessorPairs
            .SelectMany(x => new[] { x.Getter, x.Setter }.Where(handle => !handle.IsNil))
            .ToHashSet();
        var customPropertyAccessorMethods = customFieldAccessors.Values
            .SelectMany(x => x.Handles)
            .ToHashSet();
        var accessorMethods = kotlinPropertyAccessorMethods
            .Concat(def.GetProperties().SelectMany(propertyHandle =>
            {
                var accessors = _md.GetPropertyDefinition(propertyHandle).GetAccessors();
                return accessors.Others.Concat(new[] { accessors.Getter, accessors.Setter }).Where(method => !method.IsNil);
            }))
            .Concat(customPropertyAccessorMethods)
            .Concat(def.GetEvents().SelectMany(eventHandle =>
            {
                var accessors = _md.GetEventDefinition(eventHandle).GetAccessors();
                return accessors.Others.Concat(new[] { accessors.Adder, accessors.Remover, accessors.Raiser })
                    .Where(method => !method.IsNil);
            }))
            .ToHashSet();
        var sourceSupertypes = _attrs.TypeFacts(handle)?.Hierarchy;
        var aliasTargets = sourceSupertypes?.InterfaceAliasTargets;
        void AddProjectedInterfaces()
        {
            foreach (var supertype in ProjectedPublicInterfaces(def, names, signatures, typeContext, aliasTargets: aliasTargets))
            {
                if (signatures.IsKotlinComparable(supertype) && supertype.Argument.Count == 0)
                    continue;
                if (signatures.IsCompilerOwnedSlotCarrier(supertype))
                    continue;
                result.Supertype.Add(supertype);
            }
        }
        if (isEnum || isKotlinRichEnum)
        {
            var enumBase = new KType { ClassName = names.Class("kotlin.Enum") };
            var self = new KType { ClassName = result.FqName };
            foreach (var tp in result.TypeParameter)
                self.Argument.Add(new KType.Types.Argument
                {
                    Projection = KType.Types.Argument.Types.Projection.Inv,
                    Type = new KType { TypeParameter = tp.Id },
                });
            enumBase.Argument.Add(new KType.Types.Argument
            {
                Projection = KType.Types.Argument.Types.Projection.Inv,
                Type = self,
            });
            result.Supertype.Add(enumBase);
            // A rich enum is physically a reference class and can implement arbitrary Kotlin interfaces. Projecting
            // its enum identity must not discard those semantic supertypes or the carrier-restored erased ones.
            if (isKotlinRichEnum)
            {
                AddProjectedInterfaces();
                RestoreErasedSupertypes(
                    sourceSupertypes,
                    result,
                    signatures,
                    capturedSourceIndices,
                    projectedBaseIndex: 0);
            }
        }
        else if (isAnnotation)
        {
            result.Supertype.Add(signatures.NamedType("kotlin.Annotation"));
        }
        else
        {
            // Kotlin's frontend only permits Throwable subtypes in throw/catch,
            // while ECMA-335 roots the physical CLR exception hierarchy at
            // System.Exception : System.Object. Give that one CLR root its
            // Kotlin vocabulary edge; every CLR exception subclass then
            // inherits Throwable transitively. bir2cir still lowers the
            // declaration itself to System.Exception, so no physical CLR
            // inheritance is invented.
            if (isClrExceptionRoot)
                result.Supertype.Add(signatures.NamedType("kotlin.Throwable"));
            else if (!isClrDelegate && !def.BaseType.IsNil &&
                !IsSystemType(def.BaseType, "System", "Object") &&
                !IsSystemType(def.BaseType, "System", "ValueType") &&
                !IsSystemType(def.BaseType, "System", "Attribute"))
                result.Supertype.Add(signatures.DecodeEntity(def.BaseType, typeContext, platform: false));
            int? projectedBaseIndex = result.Supertype.Count == 0 ? null : 0;
            AddProjectedInterfaces();
            if (result.Supertype.Count == 0 && aliasTargets is null)
            {
                result.Supertype.Add(new KType { ClassName = names.Class("kotlin.Any") });
                projectedBaseIndex = 0;
            }
            RestoreErasedSupertypes(
                sourceSupertypes,
                result,
                signatures,
                capturedSourceIndices,
                projectedBaseIndex);
        }
        if (isKotlinSealed)
        {
            foreach (var candidateHandle in _md.TypeDefinitions)
            {
                var candidate = _md.GetTypeDefinition(candidateHandle);
                if (candidate.BaseType.IsNil || !PublicTypeCatalog.HasProjectedVisibility(_md, candidateHandle)) continue;
                var candidateContext = new GenericContext(
                    candidateHandle,
                    default,
                    candidate.GetGenericParameters().ToDictionary(
                        h => h, h => _md.GetGenericParameter(h).Index));
                var baseType = signatures.DecodeEntity(candidate.BaseType, candidateContext, platform: false);
                if (IsSelfType(baseType, result.FqName))
                    result.SealedSubclassFqName.Add(ClassName(candidateHandle, names));
            }
        }

        var projectedFunctions = new List<ProjectedFunction>();
        var projectedConstructors = new List<ProjectedConstructor>();
        var hasAnnotationPrimary = false;
        List<ProjectedFunction>? comparisons = null;
        foreach (var methodHandle in def.GetMethods())
        {
            var method = _md.GetMethodDefinition(methodHandle);
            var clrMethodName = _md.GetString(method.Name);
            // A CLR delegate is one nominal callable type in Kotlin. Its runtime constructor and implementation
            // methods are physical machinery; publish only the Invoke contract as the fun interface's operator.
            if (isClrDelegate && clrMethodName != "Invoke") continue;
            if (methodHandle == richEnumCarrier?.ValuesMethod || methodHandle == richEnumCarrier?.ValueOfMethod)
                continue;
            // Compiler implementation methods (local functions, state-machine helpers, bridges) are executable CLR
            // details, not Kotlin declarations. Their MethodDefs stay in the assembly but never re-enter the source
            // API on round-trip.
            if (_attrs.IsDotKtAssembly && _attrs.Has(methodHandle,
                    "System.Runtime.CompilerServices.CompilerGeneratedAttribute", requireTrust: false))
                continue;
            if (!IsPublicOrProtected(method.Attributes)) continue;
            var declarationIdentity = KotlinDeclarationIdentityCarrier(methodHandle);
            var name = isClrDelegate ? "invoke" : declarationIdentity?.Name ?? clrMethodName;
            if (accessorMethods.Contains(methodHandle)) continue;
            var context = new GenericContext(handle, methodHandle, typeParameterIds);
            var nativeSignature = method.DecodeSignature(signatures.NativeProjectionProvider, context);
            var sig = nativeSignature.Surface();
            if (name == ".ctor")
            {
                if (isKotlinRichEnum) continue;
                var parameters = Parameters(methodHandle, method, sig.ParameterTypes, names, signatures, context)
                    .Skip(isKotlinInner ? 1 : 0).ToList();
                // MethodDefs are visited in metadata order. K2 applies annotations through their primary only.
                var primary = declarationIdentity?.ConstructorPrimary ?? (isAnnotation && !hasAnnotationPrimary &&
                    (method.Attributes & (MethodAttributes.MemberAccessMask | MethodAttributes.Static)) == MethodAttributes.Public &&
                    (!isSystemMarshalAs || parameters is [var value] && value.Type.HasClassName &&
                        names.ClassName(value.Type.ClassName) == "System.Runtime.InteropServices.UnmanagedType"));
                if (isAnnotation && primary) hasAnnotationPrimary = true;
                var namedArgumentsForConstructor = isAnnotation && primary
                    ? attributeNamedArguments : Array.Empty<AttributeNamedArgument>();
                var annotationSlots = isAnnotation && primary && declarationIdentity is null
                    ? NativeAnnotationSlots(_md, method.Signature, external: true, ignoreValueModifiers: true) : null;
                var classLiteralView = declarationIdentity is null &&
                    (annotationSlots?.Any(slot => slot.Element == NativeAnnotationValues.ClassToken) == true ||
                        namedArgumentsForConstructor.Any(argument => argument.ClassLiteralArray.HasValue));
                var constructor = new Constructor
                {
                    Flags = CallableVisibility(methodHandle, Flags.Constructor(method.Attributes, primary)),
                    ValueParameter = { parameters },
                };
                Annotation? nativeBinding = null;
                if (declarationIdentity is { } constructorIdentity)
                    constructor.ConstructorAnnotation.Add(KotlinDeclarationIdentityAnnotation(names, constructorIdentity.Id, ""));
                else
                {
                    // Even a required parameter may project only the Kotlin arguments of a physical CLR type.
                    // Carry the selected constructor rather than using that projection for overload resolution again.
                    nativeBinding = ClrExternalAnnotation(names, handle);
                    AddStringAnnotationArgument(nativeBinding, names, "constructorKey", RawSignatureTypeProvider.ConstructorKey(_md, methodHandle));
                    constructor.ConstructorAnnotation.Add(nativeBinding);
                    constructor.Flags |= 1;
                }
                // K2 applies an annotation through its primary. Ordinary construction must resolve
                // against the real CLR signatures, not the member parameters of that annotation view.
                var ordinary = constructor;
                if (namedArgumentsForConstructor.Length != 0 || classLiteralView)
                {
                    ordinary = constructor.Clone();
                    ordinary.Flags |= 1 << 4; // secondary
                    result.Constructor.Add(ordinary);
                    RenameFixedAttributeParameters(parameters, namedArgumentsForConstructor, names);
                    AddLowPriorityAnnotation(constructor.ConstructorAnnotation, names);
                }
                if (classLiteralView && nativeBinding is not null)
                {
                    if (annotationSlots is not null)
                        for (var i = 0; i < parameters.Count; i++)
                            if (annotationSlots[i].Element == NativeAnnotationValues.ClassToken)
                            {
                                var parameter = parameters[i];
                                parameter.Type = ClassLiteralAnnotationType(names, annotationSlots[i].Array);
                                if (annotationSlots[i].Array && parameter.VarargElementType is not null)
                                    parameter.VarargElementType = parameter.Type.Argument.Single().Type.Clone();
                            }
                    AddBooleanAnnotationArgument(nativeBinding, names, "annotationOnly", true);
                }
                foreach (var named in namedArgumentsForConstructor)
                {
                    var parameter = new ValueParameter
                    {
                        Name = names.String(named.Name),
                        Type = classLiteralView && named.ClassLiteralArray is bool array
                            ? ClassLiteralAnnotationType(names, array) : named.Type.Clone(),
                        // HAS_ANNOTATIONS + DECLARES_DEFAULT_VALUE. Absence at an application remains absence in IR;
                        // an explicit value is transported as a CLR named argument by the marker below.
                        Flags = (1 << 0) | (1 << 1),
                    };
                    parameter.ParameterAnnotation.Add(
                        ClrAttributeNamedArgumentAnnotation(names, named.Kind, named.Name));
                    constructor.ValueParameter.Add(parameter);
                }
                result.Constructor.Add(constructor);
                projectedConstructors.Add(new ProjectedConstructor(
                    methodHandle,
                    ordinary,
                    PhysicalParameterKeys(method, context)));
            }
            else if (!name.StartsWith('<') && ((method.Attributes & MethodAttributes.SpecialName) == 0 ||
                IsExplicitOperatorMethod(clrMethodName, method.Attributes) && HasOperatorSurface(nativeSignature)))
            {
                var modalityForMethod = isClrDelegate ? 2
                    : (method.Attributes & MethodAttributes.Abstract) != 0 ? 2
                    : (method.Attributes & MethodAttributes.Virtual) != 0 && (method.Attributes & MethodAttributes.Final) == 0 ? 1 : 0;
                var kotlinFlags = isClrDelegate ? 2
                    : _attrs.KotlinMemberFlags(methodHandle);
                if ((kotlinFlags & (int)MemberFlags.InheritedPublicDeclaration) != 0) continue;
                var suspendResult = (kotlinFlags & (int)MemberFlags.Suspend) != 0
                    ? _attrs.KotlinSuspendResult(methodHandle)
                        ?? throw new InvalidDataException(
                            $"suspend MethodDef '{_md.GetString(method.Name)}' has no trusted logical-result carrier")
                    : null;
                var sourceMethodName = _attrs.KotlinSourceMethodName(methodHandle);
                var isComparableSlot = _attrs.IsDotKtAssembly &&
                    name == "CompareTo" &&
                    sig.ParameterTypes.Length == 1 &&
                    IsSelfType(sig.ParameterTypes[0], result.FqName);
                if (isComparableSlot) kotlinFlags |= 2;
                var function = _sourceMetadata.Callable(declarationIdentity?.Id, names);
                if (function == null)
                {
                    function = new Function
                    {
                        Name = names.String(sourceMethodName ?? (isComparableSlot ? "compareTo" : name)),
                        Flags = Flags.Callable(method.Attributes, modalityForMethod,
                            kotlinFlags,
                            isInline: _attrs.Has(methodHandle, CompilerCarrierCatalog.Inline)),
                        ReturnType = suspendResult is TypeNode logicalSuspendReturn
                            ? ProjectSemanticReturn(_md, method, logicalSuspendReturn, signatures)
                            : declarationIdentity?.ReturnType is TypeNode semanticReturn
                            ? ProjectSemanticReturn(_md, method, semanticReturn, signatures)
                            : ProjectReturn(methodHandle, method, sig.ReturnType, names, signatures, context),
                        ValueParameter = { Parameters(methodHandle, method, sig.ParameterTypes, names, signatures, context,
                            declarationIdentity?.Parameters,
                            declarationIdentity?.NullableWitnessTypeParameterIndices.Count ?? 0) },
                    };
                    function.Flags = CallableVisibility(methodHandle, function.Flags);
                    ReconcileOverride(function, methodHandle, context);
                    PromoteContextParameters(method, function);
                    ApplySourceFunctionPriority(function, kotlinFlags, names);
                    // A C# extension MethodDef has two CLR meanings: it remains an ordinary callable static member of
                    // its declaring class, while ReadCSharpExtensions separately publishes the namespace-scoped Kotlin
                    // extension view. Do not turn this class member into a second extension declaration. DotKt member
                    // extensions carry a compiler-owned receiver-role marker and are still restored here.
                    PromoteReceiver(methodHandle, method, function, recognizeClrExtension: false);
                    AddMethodTypeParameters(methodHandle, method, function, names, signatures, context,
                        declarationIdentity?.SemanticReifiedTypeParameterIndices);
                    if ((method.Attributes & (MethodAttributes.Static | MethodAttributes.SpecialName)) ==
                        (MethodAttributes.Static | MethodAttributes.SpecialName) &&
                        (def.GetGenericParameters().Count != 0 || clrMethodName is "op_Equality" or "op_Inequality"))
                        ProjectStaticOwnerParameters(handle, methodHandle, function, names, signatures, context);
                }
                ApplyPInvokeProjection(method, function, names);
                AttachMethodKey(function, names, handle, methodHandle);
                if (KlibCallableIdentity(methodHandle) is { } selectedId)
                {
                    function.FunctionAnnotation.Add(
                        KotlinDeclarationIdentityAnnotation(names, selectedId, ""));
                    function.Flags |= 1;
                }
                result.Function.Add(function);
                var projected = new ProjectedFunction(methodHandle, function, PhysicalParameterKeys(method, context));
                projectedFunctions.Add(projected);
                if (operatorPackage != null && !_attrs.IsDotKtAssembly &&
                    (method.Attributes & (MethodAttributes.MemberAccessMask | MethodAttributes.Static |
                        MethodAttributes.SpecialName)) == (MethodAttributes.Public | MethodAttributes.Static |
                        MethodAttributes.SpecialName) && IsExplicitOperatorMethod(clrMethodName, method.Attributes))
                {
                    if (clrMethodName is "op_LessThan" or "op_GreaterThan" or "op_LessThanOrEqual" or "op_GreaterThanOrEqual")
                    {
                        if (function.ValueParameter.Count == 2 && IsNamed(function.ReturnType, "kotlin.Boolean", names) &&
                            !function.ReturnType.Nullable)
                            (comparisons ??= []).Add(projected);
                    }
                    else if (clrMethodName is "op_Equality" or "op_Inequality")
                        SetOperatorFact(function, names, "operatorRole", clrMethodName == "op_Equality" ? "equals" : "notEquals");
                    else AddOperatorExtension(handle, methodHandle, clrMethodName, function, operatorPackage, names,
                        signatures, context);
                }
            }
        }
        if (!kotlinAbi)
        {
            AddNrtParamsOverloadBridges(projectedConstructors, result.Constructor, names, isAnnotation);
            AddNrtParamsOverloadBridges(projectedFunctions, result.Function, names);
            AddNativeConversionViews(handle, def, result, names, signatures, typeContext);
        }
        if (comparisons != null)
            AddComparisonExtensions(handle, comparisons, operatorPackage!, names, signatures, typeContext);
        AddMemberAwaitBridges(handle, def, result, names, signatures, typeContext);
        foreach (var methodHandle in def.GetMethods())
        {
            var method = _md.GetMethodDefinition(methodHandle);
            var clrName = _md.GetString(method.Name);
            if (!OperatorNames.TryGetValue(clrName, out var operatorName) ||
                !IsPublicOrProtected(method.Attributes) ||
                (method.Attributes & (MethodAttributes.Static | MethodAttributes.SpecialName)) !=
                    (MethodAttributes.Static | MethodAttributes.SpecialName))
                continue;
            var unary = UnaryOperators.Contains(operatorName);
            var context = new GenericContext(handle, methodHandle, typeParameterIds);
            var signature = method.DecodeProjectedSignature(signatures, context);
            if (signature.ParameterTypes.Length != (unary ? 1 : 2) ||
                !IsSelfType(signature.ParameterTypes[0], result.FqName))
                continue;
            var parameters = Parameters(
                methodHandle, method, signature.ParameterTypes, names, signatures, context).ToList();
            var function = new Function
            {
                Name = names.String(operatorName),
                Flags = Flags.Callable(method.Attributes, modality: 0, kotlinFlags: 2) & ~(1 << 18),
                ReturnType = ProjectReturn(methodHandle, method, signature.ReturnType, names, signatures, context),
                ValueParameter = { parameters.Skip(1) },
            };
            AttachMethodKey(function, names, handle, methodHandle);
            ApplySourceFunctionPriority(function,
                _attrs.KotlinMemberFlags(methodHandle), names);
            result.Function.Add(function);
        }
        if (isFlagsEnum)
            AddFlagsEnumOperations(handle, result, names);

        // Suppress a public field only when a receiverless CLR Property row below projects that field's own Kotlin
        // declaration. An extension/context property may legally share the source name with an independent field-backed
        // property; accessorPairs contains precisely those receiver-bearing declarations, so folding its names into this
        // set would erase the receiverless property during DLL -> KLIB projection.
        var propertyNames = new HashSet<string>(StringComparer.Ordinal);
        var fieldNames = new HashSet<string>(StringComparer.Ordinal);
        var defaultMember = new Lazy<string?>(() => DefaultIndexedMember(new(_md, handle, _definitionPath)));
        foreach (var propertyHandle in def.GetProperties())
        {
            var property = _md.GetPropertyDefinition(propertyHandle);
            var accessors = property.GetAccessors();
            var getter = accessors.Getter.IsNil ? default(MethodDefinition?) : _md.GetMethodDefinition(accessors.Getter);
            var setter = accessors.Setter.IsNil ? default(MethodDefinition?) : _md.GetMethodDefinition(accessors.Setter);
            if (getter is not { } getMethod && setter is not { } setMethod) continue;
            // A DotKt member extension/context property is already projected below from this exact MethodSemantics
            // association. Treating its indexed CLR Property signature as a C# indexer as well invents operator
            // get/set declarations and can collide with a real Kotlin operator on the same class.
            var representativeHandle = accessors.Getter.IsNil ? accessors.Setter : accessors.Getter;
            if (kotlinPropertyAccessorMethods.Contains(representativeHandle) ||
                customPropertyAccessorMethods.Contains(representativeHandle))
                continue;
            var representative = getter ?? setter!.Value;
            var metadataPropertyName = _md.GetString(property.Name);
            var sourcePropertyName = KotlinPropertySourceName(property, accessors);
            var explicitInterfaceProperty = metadataPropertyName.Contains('.', StringComparison.Ordinal);
            // A private explicit-interface Property row describes the MethodImpl BODY, not the public Kotlin
            // declaration. Project it below from the authoritative interface Property/MethodSemantics row so NRT,
            // defaults, parameter names and generic metadata cannot drift with the private implementation signature.
            if (explicitInterfaceProperty || !IsPublicOrProtected(representative.Attributes)) continue;
            if (PluginSourceProperty(accessors.Getter, accessors.Setter, names) is { } sourceProperty)
            {
                result.Property.Add(sourceProperty);
                if (sourceProperty.ReceiverType == null && sourceProperty.ContextParameter.Count == 0)
                    propertyNames.Add(sourcePropertyName);
                continue;
            }
            var context = new GenericContext(handle, accessors.Getter.IsNil ? accessors.Setter : accessors.Getter, typeParameterIds);
            var signature = property.DecodeProjectedSignature(signatures, context);
            var name = explicitInterfaceProperty
                ? metadataPropertyName[(metadataPropertyName.LastIndexOf('.') + 1)..]
                : sourcePropertyName;
            var canWrite = setter is { } sm &&
                (IsPublicOrProtected(sm.Attributes) || explicitInterfaceProperty);
            var isStatic = (representative.Attributes & MethodAttributes.Static) != 0;
            if (signature.ParameterTypes.Length != 0)
            {
                AddIndexedProperty(result, accessors, canWrite,
                    defaultMember.Value is not { } declaredDefault || metadataPropertyName == declaredDefault,
                    names, signatures, context, ReconcileOverride);
                continue;
            }
            var propertyType = getter is not null
                ? ProjectReturn(accessors.Getter, getter.Value, signature.ReturnType, names, signatures, context)
                : ProjectType(
                    PhysicalParameters(setter!.Value).Last().Handle,
                    signature.ReturnType,
                    representative.GetDeclaringType(),
                    names,
                    signatures,
                    context);
            var projected = new Property
            {
                Name = names.String(name),
                ReturnType = propertyType,
                Flags = Flags.Property(
                    explicitInterfaceProperty ? MethodAttributes.Public : representative.Attributes,
                    canWrite,
                    isStatic),
                SetterValueParameter = canWrite
                    ? new ValueParameter { Name = names.String("value"), Type = propertyType.Clone() }
                    : null,
            };
            ApplyAccessorFlags(projected, accessors.Getter, accessors.Setter);
            var getterIdentity = KlibCallableIdentity(accessors.Getter);
            var setterIdentity = KlibCallableIdentity(accessors.Setter);
            if (getterIdentity is not null || setterIdentity is not null)
                projected.PropertyAnnotation.Add(KotlinDeclarationIdentityAnnotation(
                    names, getterIdentity ?? "", setterIdentity ?? ""));
            if (!_attrs.OwnsKotlinAbi(handle))
            {
                if (getter is { } selectedGetter && IsPublicOrProtected(selectedGetter.Attributes))
                    AttachAccessorKey(projected, names, handle, _md, accessors.Getter, setter: false);
                if (canWrite)
                    AttachAccessorKey(projected, names, handle, _md, accessors.Setter, setter: true);
            }
            result.Property.Add(projected);
            propertyNames.Add(name);
        }

        var richEntries = richEnumCarrier is null ? null : new EnumEntry[richEnumCarrier.Entries.Length];
        var richEntryIndices = richEnumCarrier?.Entries.Select((row, index) => (row.Field, index))
            .ToDictionary(row => row.Field, row => row.index);
        foreach (var fieldHandle in def.GetFields())
        {
            // Suppress the selected singleton slot, not a declaration picked
            // by spelling. Authored properties and fields named INSTANCE survive.
            if (_singletonInstanceFields.Contains(fieldHandle)
                || typeFacts?.SingletonFieldId is { } singleton
                    && _attrs.DeclarationIdentity(fieldHandle) is { PhysicalOnly: true } fieldIdentity && fieldIdentity.Id == singleton)
                continue;
            if (richEntryIndices?.TryGetValue(fieldHandle, out var entryIndex) == true)
            {
                // Intern at the physical row as before, but publish in Kotlin declaration order.
                richEntries![entryIndex] = new EnumEntry { Name = names.String(richEnumCarrier!.Entries[entryIndex].Entry.Name) };
                continue;
            }
            if (fieldHandle == richEnumCarrier?.NameField || fieldHandle == richEnumCarrier?.OrdinalField)
                continue;
            var field = _md.GetFieldDefinition(fieldHandle);
            if (!IsPublicOrProtected(field.Attributes)) continue;
            var name = _md.GetString(field.Name);
            if (name.StartsWith('<') || propertyNames.Contains(name)) continue;
            if (isEnum && (field.Attributes & FieldAttributes.Literal) != 0 &&
                (field.Attributes & FieldAttributes.Static) != 0)
            {
                if (basicEnum is null)
                    result.EnumEntry.Add(new EnumEntry { Name = names.String(name) });
                continue;
            }
            var fieldType = ProjectType(fieldHandle, field.DecodeProjectedSignature(signatures, typeContext), handle, names, signatures, typeContext);
            var hasCustomAccessors = customFieldAccessors.TryGetValue(name, out var custom);
            var canWrite = hasCustomAccessors && (custom.Access & 2) != 0 ||
                (field.Attributes & (FieldAttributes.InitOnly | FieldAttributes.Literal)) == 0 &&
                !MemberHasFlag(_attrs, fieldHandle, MemberFlags.ReadOnly);
            var projected = new Property
            {
                Name = names.String(name),
                ReturnType = fieldType,
                Flags = CallableVisibility(fieldHandle, Flags.Property(field.Attributes, canWrite)),
                SetterValueParameter = canWrite
                    ? new ValueParameter { Name = names.String("value"), Type = fieldType.Clone() }
                    : null,
            };
            // An object/companion-object const is physically a CLR static literal (Literal cannot be instance), but
            // its Kotlin declaration is still an ordinary member of that singleton carrier. Do not turn it into a
            // Kotlin 2.4 companion-block static merely because of the required CLR storage bit. The object flag is the
            // exact producer-authored singleton fact; generic-static implementation carriers are a different set.
            if (isObject)
                projected.Flags &= ~(1 << 19); // IS_STATIC
            if ((field.Attributes & FieldAttributes.Literal) != 0 &&
                CompileTimeValue(field, names) is { } constant)
            {
                projected.Flags |= (1 << 11) | (1 << 13); // IS_CONST + HAS_CONSTANT
                projected.CompileTimeValue = constant;
            }
            if (hasCustomAccessors)
                ApplyCustomAccessors(projected, names, name, custom.Handles);
            else
            {
                projected.PropertyAnnotation.Add(ClrFieldAnnotation(names));
                AttachFieldKey(projected, names, handle, _md, fieldHandle);
                ReadNativeFieldPropertyAnnotations(projected, handle, fieldHandle, names);
                projected.Flags |= 1;
            }
            result.Property.Add(projected);
            propertyNames.Add(name);
            fieldNames.Add(name);
        }

        if (richEntries is not null) result.EnumEntry.AddRange(richEntries);

        // ECMA MethodImpl rows are the physical form of explicit interface
        // implementations. Kotlin still needs the public interface member on
        // the concrete class so a subclass does not inherit a fictional
        // abstract obligation. Reconstruct accessor pairs generically from
        // their declarations; the actual private body remains a bir2cir
        // binding concern.
        var explicitImplementations = new List<InheritedDefaultImplementation>();
        ResolvedTypeDefinition? rawEnumerable = null;
        var interfaceKeys = ProjectedPublicInterfaces(
                def, names, signatures, typeContext, includePublicAncestors: true,
                publicEdge: (type, reader, entity, path) => {
                    if (IsNamed(type, "System.Collections.IEnumerable", names) &&
                        _publicTypeCatalog.TryResolveDefinition(reader, entity, out var resolved, path,
                            exactAssemblyIdentity: true) &&
                        IsCoreInterface(resolved, "System.Collections", "IEnumerable"))
                        rawEnumerable = resolved;
                })
            .Select(TypeKey)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var implementationHandle in def.GetMethodImplementations())
        {
            var implementation = _md.GetMethodImplementation(implementationHandle);
            if (implementation.MethodBody.Kind != HandleKind.MethodDefinition) continue;
            if (!IsImplementedInterfaceDeclaration(
                    implementation.MethodDeclaration,
                    interfaceKeys,
                    signatures,
                    typeContext))
                continue;
            var bodyHandle = (MethodDefinitionHandle)implementation.MethodBody;
            var body = _md.GetMethodDefinition(bodyHandle);
            // A DotKt-generated MethodImpl adapter fills a physical slot for an existing Kotlin declaration,
            // possibly inherited from a base class. Re-projecting the interface signature here would introduce
            // a second, wider source member and hide that inherited declaration. Apply the same provenance
            // rule as the ordinary MethodDef projection; foreign explicit implementations still surface below.
            if (_attrs.IsDotKtAssembly && _attrs.Has(bodyHandle,
                    "System.Runtime.CompilerServices.CompilerGeneratedAttribute",
                    requireTrust: false))
                continue;
            // An exact Kotlin accessor association says this MethodImpl body is a physical implementation of an
            // already-declared Kotlin property, not another declaration to surface. Public/protected accessor bodies
            // are projected through KotlinAccessorPairs; private compiler bridges forward to that same declaration.
            // Reconstructing either bridge here would duplicate the property and, for member extension/context
            // properties, discard its receiver/context prefix by manufacturing a receiverless declaration.
            if (_attrs.Member(bodyHandle)?.Accessor?.Association is not null) continue;
            if (TryResolvePublicInterfaceDeclaration(
                    _md,
                    implementation.MethodDeclaration,
                    signatures,
                    typeContext,
                    sourceArguments: [],
                    sourceNativeArguments: null,
                    sourceArgumentSurface: default,
                    sourceDefinitionPath: null,
                    names,
                    signatures,
                    out var declarationOwner,
                    out var declarationHandle,
                    out var declarationArguments,
                    out var nativeOwner,
                    out var declarationSignatures))
            {
                var declarationReader = declarationOwner.Reader;
                var declaration = declarationReader.GetMethodDefinition(declarationHandle);
                var declarationAttrs = declarationSignatures.Attributes;
                // A compiler-generated interface MethodDef is a physical slot (for example a suspend cold entry), not
                // another Kotlin declaration. Likewise, a private suspend MethodImpl body carrying the logical suspend
                // metadata is the exact-return bridge for an already-projected public override. The ordinary non-suspend
                // private MethodImpl path remains intact for interfaces whose hidden implementation must be surfaced as
                // a fake override (#451).
                if (declarationAttrs.IsDotKtAssembly && declarationAttrs.Has(
                        declarationHandle,
                        "System.Runtime.CompilerServices.CompilerGeneratedAttribute",
                        requireTrust: false))
                    continue;
                var bodyKotlinFlags = _attrs.KotlinMemberFlags(bodyHandle);
                if (!IsPublicOrProtected(body.Attributes) && (bodyKotlinFlags & 4) != 0)
                    continue;
                var accessor = InheritedAccessor(declarationReader, declarationHandle);
                // Ordinary instance operators, like ordinary interface methods, can
                // be fulfilled by a private MethodImpl body.
                if (accessor is { Kind: 0 } || accessor is null && (declaration.Attributes & MethodAttributes.SpecialName) != 0 &&
                    !IsInheritedOperator(declarationReader, declarationHandle, declarationSignatures))
                    continue;
                var associationKey = accessor is null
                    ? null
                    : AssemblySimpleName(declarationReader) + ":" +
                        accessor.Value.Association.Kind + ":" +
                        MetadataTokens.GetRowNumber(accessor.Value.Association) + ":" +
                        (accessor.Value.Association.Kind == HandleKind.EventDefinition
                            ? TypeNode.ToJson(nativeOwner) : string.Join(",", declarationArguments.Select(TypeKey)));
                var sourceName = accessor is null
                    ? _attrs.KotlinSourceMethodName(bodyHandle) ??
                        SimpleMethodName(declarationReader.GetString(declaration.Name))
                    : SimpleMethodName(declarationReader.GetString(declaration.Name));
                explicitImplementations.Add(new InheritedDefaultImplementation(
                    declarationOwner,
                    declarationHandle,
                    sourceName,
                    declarationArguments,
                    declarationSignatures,
                    accessor?.Name,
                    accessor?.Kind ?? 0,
                    associationKey,
                    AssemblySimpleName(declarationReader) + ":" +
                        MetadataTokens.GetRowNumber(declarationHandle) + ":" +
                        TypeNode.ToJson(nativeOwner),
                    IsAbstract: (body.Attributes & MethodAttributes.Abstract) != 0,
                    Depth: 0,
                    IsExplicit: !isInterface,
                    NativeOwner: nativeOwner,
                    EventDefinition: accessor?.Association.Kind == HandleKind.EventDefinition
                        ? (EventDefinitionHandle)accessor.Value.Association : default));
                continue;
            }
            var declarationName = implementation.MethodDeclaration.Kind switch
            {
                HandleKind.MemberReference => _md.GetString(
                    _md.GetMemberReference((MemberReferenceHandle)implementation.MethodDeclaration).Name),
                HandleKind.MethodDefinition => _md.GetString(
                    _md.GetMethodDefinition((MethodDefinitionHandle)implementation.MethodDeclaration).Name),
                _ => "",
            };
            declarationName = SimpleMethodName(declarationName);
            // The complete reference universe is required by worker mode. A direct public interface MethodImpl whose
            // declaration cannot be resolved has no trustworthy Kotlin signature to surface; do not reconstruct it
            // from the private body.
            throw new InvalidDataException(
                $"cannot resolve public interface declaration '{declarationName}' implemented by " +
                $"'{MetadataTypeName(handle)}' from the dll2klib reference catalog");
        }
        var functionKeys = result.Function.Select(f => FunctionKey(f, names))
            .ToHashSet(StringComparer.Ordinal);
        var inheritedDefaults = InheritedHiddenInterfaceDefaults(def, names, signatures, typeContext).ToArray();
        // A class-level MethodImpl is the authoritative implementation of its exact interface slot. If the same slot
        // is also reachable through an omitted non-public default provider, retain the class MethodImpl rather than
        // whichever hierarchy walk happened to be enumerated first.
        var surfacedImplementations = explicitImplementations.Concat(inheritedDefaults)
            .GroupBy(item => item.SlotKey, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        var explicitEventShapes = new HashSet<string>(StringComparer.Ordinal);
        var inheritedAccessorGroups = surfacedImplementations
            .Where(item => item.AccessorKind is 1 or 2)
            .GroupBy(item => item.AssociationKey!, StringComparer.Ordinal);
        foreach (var accessorGroup in inheritedAccessorGroups)
        {
            var propertyName = accessorGroup.First().PropertyName!;
            var groupIsExplicit = accessorGroup.Any(item => item.IsExplicit);
            var pair = (
                Getter: accessorGroup.FirstOrDefault(item => item.AccessorKind == 1),
                Setter: accessorGroup.FirstOrDefault(item => item.AccessorKind == 2));
            var getterParameterCount = pair.Getter is null
                ? 0
                : pair.Getter.Reader.GetMethodDefinition(pair.Getter.Declaration)
                    .DecodeProjectedSignature(
                        pair.Getter.Signatures,
                        InheritedContext(
                            pair.Getter.Reader,
                            pair.Getter.Declaration,
                            pair.Getter.Reader.GetMethodDefinition(pair.Getter.Declaration)))
                    .ParameterTypes.Length;
            var setterParameterCount = pair.Setter is null
                ? 0
                : pair.Setter.Reader.GetMethodDefinition(pair.Setter.Declaration)
                    .DecodeProjectedSignature(
                        pair.Setter.Signatures,
                        InheritedContext(
                            pair.Setter.Reader,
                            pair.Setter.Declaration,
                            pair.Setter.Reader.GetMethodDefinition(pair.Setter.Declaration)))
                    .ParameterTypes.Length;
            if (getterParameterCount > 0 || setterParameterCount > 1)
            {
                var defaultName = DefaultIndexedMember((pair.Getter ?? pair.Setter)!.Interface);
                var isOperator = defaultName is null || propertyName == defaultName;
                if (pair.Getter is { } indexerGetter)
                {
                    var function = InheritedFunction(indexerGetter, isOperator ? "get" : indexerGetter.Name,
                        kotlinFlags: isOperator ? 2 : 0, names: names, valueOwnerParameters: ValueOwnerParameters(typeContext));
                    AttachInheritedMethodKey(function, names, handle, indexerGetter);
                    if (indexerGetter.IsExplicit)
                    {
                        var shape = FunctionShapeKey(function, names);
                        foreach (var declared in result.Function.Where(candidate =>
                            !Flags.IsStaticFunction(candidate.Flags) && FunctionShapeKey(candidate, names) == shape))
                            declared.Flags = Flags.AsOpen(declared.Flags);
                        result.Function.Add(function);
                    }
                    else if (functionKeys.Add(FunctionKey(function, names)))
                        result.Function.Add(function);
                }
                if (pair.Setter is { } indexerSetter)
                {
                    var function = InheritedFunction(indexerSetter, isOperator ? "set" : indexerSetter.Name,
                        kotlinFlags: isOperator ? 2 : 0, names: names, valueOwnerParameters: ValueOwnerParameters(typeContext));
                    AttachInheritedMethodKey(function, names, handle, indexerSetter);
                    if (indexerSetter.IsExplicit)
                    {
                        var shape = FunctionShapeKey(function, names);
                        foreach (var declared in result.Function.Where(candidate =>
                            !Flags.IsStaticFunction(candidate.Flags) && FunctionShapeKey(candidate, names) == shape))
                            declared.Flags = Flags.AsOpen(declared.Flags);
                        result.Function.Add(function);
                    }
                    else if (functionKeys.Add(FunctionKey(function, names)))
                        result.Function.Add(function);
                }
                continue;
            }
            KType propertyType;
            if (pair.Getter is { } getter)
            {
                var method = getter.Reader.GetMethodDefinition(getter.Declaration);
                var context = InheritedContext(getter.Reader, getter.Declaration, method);
                var signature = method.DecodeProjectedSignature(getter.Signatures, context);
                propertyType = ProjectInheritedReturn(
                    getter.Reader,
                    getter.Declaration,
                    method,
                    SubstituteTypeParameters(signature.ReturnType, getter.InterfaceArguments),
                    getter.Signatures, ownerArguments: getter.InterfaceArguments);
            }
            else
            {
                var setter = pair.Setter!;
                var method = setter.Reader.GetMethodDefinition(setter.Declaration);
                var context = InheritedContext(setter.Reader, setter.Declaration, method);
                var signature = method.DecodeProjectedSignature(setter.Signatures, context);
                propertyType = ProjectInheritedType(
                    setter.Reader,
                    method.GetParameters().FirstOrDefault(handle =>
                        setter.Reader.GetParameter(handle).SequenceNumber == signature.ParameterTypes.Length),
                    SubstituteTypeParameters(signature.ParameterTypes[^1], setter.InterfaceArguments),
                    setter.Declaration,
                    setter.Signatures, ownerArguments: setter.InterfaceArguments);
            }
            var inheritedVisibleMember = !propertyNames.Contains(propertyName)
                ? InheritedVisibleClassMember(def, propertyName, names, signatures, typeContext)
                : null;
            var hasField = fieldNames.Contains(propertyName) || inheritedVisibleMember?.PropertyAnnotation
                .Any(annotation => annotation.Id == names.Class("kotlin.clr.ClrField")) == true;
            // Storage does not implement a property slot, even when a default interface body supplies that slot.
            // A field collision therefore needs the same hidden completion as an explicit class MethodImpl.
            var hiddenCompletion = groupIsExplicit || hasField;
            if (!hiddenCompletion && propertyNames.Contains(propertyName)) continue;
            if (hiddenCompletion)
            {
                // A hidden explicit slot must not hide a separately inherited class property or field.
                // Retain that declaration's constructed signature alongside the slot-completion fact,
                // just as when the visible property is declared directly on this class.
                if (inheritedVisibleMember is { } inheritedProperty)
                {
                    result.Property.Add(inheritedProperty);
                    propertyNames.Add(propertyName);
                    if (hasField) fieldNames.Add(propertyName);
                }
                // Kotlin has no explicit-interface-implementation declaration syntax. When a CLR class owns both a
                // final public member and a private MethodImpl for the same source signature, the ordinary member must
                // participate in frontend override resolution so `class D : C(), I` can name I's reimplementation.
                // This is only source-level openness: bir2cir reads the referenced MethodDef and keeps a non-virtual
                // CLR base member as a new slot rather than inventing a physical override.
                foreach (var declared in result.Property.Where(property =>
                    names.StringValue(property.Name) == propertyName &&
                    SameProjectedType(property.ReturnType, propertyType) &&
                    (property.SetterValueParameter is not null) == (pair.Setter is not null)))
                    declared.Flags = Flags.AsOpen(declared.Flags);
            }
            var propertyIsAbstract = pair.Getter?.IsAbstract == true || pair.Setter?.IsAbstract == true;
            var propertyIsExplicit = hiddenCompletion;
            var projectedProperty = new Property
            {
                Name = names.String(propertyName),
                ReturnType = propertyType,
                Flags = Flags.Property(
                    MethodAttributes.Public |
                        (propertyIsAbstract ? MethodAttributes.Abstract : 0) |
                        (propertyIsExplicit && !propertyIsAbstract ? MethodAttributes.Virtual : 0),
                    pair.Setter is not null,
                    isStatic: false,
                    memberKind: propertyIsExplicit ? Flags.FakeOverride : Flags.DeclarationMember),
                SetterValueParameter = pair.Setter is null
                    ? null
                    : new ValueParameter { Name = names.String("value"), Type = propertyType.Clone() },
            };
            if (propertyIsExplicit)
            {
                projectedProperty.PropertyAnnotation.Add(ExplicitSlotAnnotations(names));
                projectedProperty.Flags |= 1;
            }
            if (propertyIsAbstract)
            {
                if (pair.Getter is { } inheritedGetter)
                    projectedProperty.GetterFlags = Flags.Accessor(
                        MethodAttributes.Public | (inheritedGetter.IsAbstract ? MethodAttributes.Abstract : 0));
                if (pair.Setter is { } inheritedSetter)
                    projectedProperty.SetterFlags = Flags.Accessor(
                        MethodAttributes.Public | (inheritedSetter.IsAbstract ? MethodAttributes.Abstract : 0));
            }
            // As for inherited methods, the view carries the identity of each inherited accessor: a Kotlin declaration
            // on a Kotlin-ABI owner by its declaration identity, every other accessor by its MethodDef.
            var getterIdentity = _attrs.IsDotKtAssembly && pair.Getter is { } kotlinGetter ? InheritedKotlinIdentity(kotlinGetter) : null;
            var setterIdentity = _attrs.IsDotKtAssembly && pair.Setter is { } kotlinSetter ? InheritedKotlinIdentity(kotlinSetter) : null;
            if (getterIdentity is not null || setterIdentity is not null)
            {
                if ((pair.Getter is not null && getterIdentity is null) || (pair.Setter is not null && setterIdentity is null))
                    throw new InvalidDataException(
                        $"inherited property '{propertyName}' of '{MetadataTypeName(handle)}' mixes Kotlin and CLR accessors");
                projectedProperty.PropertyAnnotation.Add(KotlinDeclarationIdentityAnnotation(
                    names, getterIdentity ?? "", setterIdentity ?? ""));
                projectedProperty.Flags |= 1;
            }
            else
            {
                if (pair.Getter is { } selectedGetter)
                    AttachAccessorKey(projectedProperty, names, handle, selectedGetter.Reader, selectedGetter.Declaration,
                        setter: false, selectedGetter.NativeOwner);
                if (pair.Setter is { } selectedSetter)
                    AttachAccessorKey(projectedProperty, names, handle, selectedSetter.Reader, selectedSetter.Declaration,
                        setter: true, selectedSetter.NativeOwner);
            }
            result.Property.Add(projectedProperty);
            propertyNames.Add(propertyName);
        }

        // A class can expose a public event and separately implement a same-named interface event explicitly. The
        // public Event row is the class receiver's source-visible member; the explicit slot remains reachable through
        // an interface cast. Do not manufacture a second same-named class property for that slot.
        var declaredEvents = def.GetEvents()
            .Select(eventHandle =>
            {
                var @event = _md.GetEventDefinition(eventHandle);
                var accessors = @event.GetAccessors();
                var accessorHandle = !accessors.Adder.IsNil ? accessors.Adder : accessors.Remover;
                return (Event: @event, AccessorHandle: accessorHandle);
            })
            .Where(item => !item.AccessorHandle.IsNil &&
                IsPublicOrProtected(_md.GetMethodDefinition(item.AccessorHandle).Attributes))
            .ToArray();
        var declaredEventNames = declaredEvents
            .Select(item => _md.GetString(item.Event.Name))
            .ToHashSet(StringComparer.Ordinal);
        var declaredInstanceEventShapes = declaredEvents
            .Where(item => (_md.GetMethodDefinition(item.AccessorHandle).Attributes & MethodAttributes.Static) == 0)
            .Select(item => _md.GetString(item.Event.Name) + ":" +
                TypeKey(signatures.DecodeEntity(item.Event.Type, typeContext, platform: false)))
            .ToHashSet(StringComparer.Ordinal);
        var inheritedEvents = surfacedImplementations
            .Where(item => item.AccessorKind is 3 or 4)
            .GroupBy(item => item.AssociationKey!, StringComparer.Ordinal);
        foreach (var eventGroup in inheritedEvents)
        {
            var inherited = eventGroup.First();
            var eventName = inherited.PropertyName!;
            var groupIsExplicit = eventGroup.Any(item => item.IsExplicit);
            var reader = inherited.Reader;
            var declaration = reader.GetMethodDefinition(inherited.Declaration);
            var context = InheritedContext(reader, inherited.Declaration, declaration);
            var signature = declaration.DecodeProjectedSignature(inherited.Signatures, context);
            if (signature.ParameterTypes.Length != 1) continue;
            var parameterHandle = declaration.GetParameters().FirstOrDefault(handle =>
                reader.GetParameter(handle).SequenceNumber == 1);
            var physicalHandler = SubstituteTypeParameters(
                signature.ParameterTypes[0], inherited.InterfaceArguments);
            // Accessor parameters can have a platform outer type; the Event
            // row's handler has a rigid outer type.
            var handlerType = inherited.Signatures.AsNonNull(physicalHandler);
            var shape = eventName + ":" + TypeKey(handlerType);
            var inheritedVisibleMember = !propertyNames.Contains(eventName) && !declaredEventNames.Contains(eventName)
                ? InheritedVisibleClassMember(def, eventName, names, signatures, typeContext, handlerType)
                : null;
            var inheritedField = inheritedVisibleMember?.PropertyAnnotation
                .Any(annotation => annotation.Id == names.Class("kotlin.clr.ClrField")) == true;
            var hiddenCompletion = groupIsExplicit || fieldNames.Contains(eventName) || inheritedField;
            if (!hiddenCompletion && (propertyNames.Contains(eventName) || declaredEventNames.Contains(eventName)))
                continue;
            if (inheritedField)
            {
                result.Property.Add(inheritedVisibleMember!);
                propertyNames.Add(eventName);
                fieldNames.Add(eventName);
            }
            if (hiddenCompletion)
            {
                // A matching visible event already supplies the Kotlin slot shape.
                // Publishing a second fake property can let its copied carrier
                // replace the selected class declaration during FIR-to-IR.
                explicitEventShapes.Add(shape);
                if (declaredInstanceEventShapes.Contains(shape)) continue;
                if (inheritedVisibleMember is { } visible &&
                    visible.PropertyAnnotation.Any(annotation => annotation.Id == names.Class("kotlin.clr.ClrEventDeclaration")))
                {
                    visible.Flags = Flags.AsOpen(visible.Flags);
                    result.Property.Add(visible);
                    propertyNames.Add(eventName);
                    declaredInstanceEventShapes.Add(shape);
                    continue;
                }
            }
            var handler = ProjectInheritedType(
                reader,
                parameterHandle,
                physicalHandler,
                inherited.Declaration,
                inherited.Signatures, ownerArguments: inherited.InterfaceArguments);
            var eventType = inherited.Signatures.NamedType("kotlin.clr.ClrEvent");
            eventType.Argument.Add(new KType.Types.Argument
            {
                Projection = KType.Types.Argument.Types.Projection.Inv,
                Type = handler,
            });
            var projectedEvent = new Property
            {
                Name = names.String(eventName),
                ReturnType = eventType,
                Flags = Flags.Property(
                    MethodAttributes.Public |
                        (eventGroup.Any(item => item.IsAbstract) ? MethodAttributes.Abstract : 0) |
                        (hiddenCompletion && !eventGroup.Any(item => item.IsAbstract)
                            ? MethodAttributes.Virtual
                            : 0),
                    canWrite: false,
                    isStatic: false,
                    memberKind: hiddenCompletion
                        ? Flags.FakeOverride
                        : Flags.DeclarationMember),
            };
            var accessors = reader.GetEventDefinition(inherited.EventDefinition).GetAccessors();
            projectedEvent.PropertyAnnotation.Add(EventDeclarationAnnotation(names, reader, accessors, inherited.NativeOwner));
            if (hiddenCompletion)
            {
                projectedEvent.PropertyAnnotation.Add(ExplicitSlotAnnotations(names));
                projectedEvent.Flags |= 1;
            }
            result.Property.Add(projectedEvent);
            propertyNames.Add(eventName);
        }

        foreach (var inherited in surfacedImplementations.Where(item => item.AccessorKind == 0))
        {
            var function = InheritedFunction(inherited, inherited.Name, kotlinFlags: 0, names: names, valueOwnerParameters: ValueOwnerParameters(typeContext));
            AttachInheritedMethodKey(function, names, handle, inherited);
            if (inherited.IsExplicit)
            {
                var shape = FunctionShapeKey(function, names);
                foreach (var declared in result.Function.Where(candidate =>
                    !Flags.IsStaticFunction(candidate.Flags) && FunctionShapeKey(candidate, names) == shape))
                    declared.Flags = Flags.AsOpen(declared.Flags);
                result.Function.Add(function);
            }
            else if (functionKeys.Add(FunctionKey(function, names)))
                result.Function.Add(function);
        }

        if (basicEnum is { } sourceEnum)
            foreach (var entry in sourceEnum.Entries)
                result.EnumEntry.Add(new EnumEntry { Name = names.String(entry.Name) });

        var propertyEventAdders = accessorPairs.Where(pair => !pair.Getter.IsNil)
            .Select(pair => KotlinPropertyAccessorCarrier(pair.Getter)?.EventAdderId)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (ev, accessorHandle) in declaredEvents)
        {
            var eventAccessors = ev.GetAccessors();
            // One Kotlin declaration can own both the event and a separate getter slot.
            if (PublishedEventAdderId(eventAccessors.Adder) is { } adderId && propertyEventAdders.Contains(adderId)) continue;
            var accessor = _md.GetMethodDefinition(accessorHandle);
            var eventAttributes = accessor.Attributes;
            if ((!eventAccessors.Adder.IsNil &&
                    (_md.GetMethodDefinition(eventAccessors.Adder).Attributes & MethodAttributes.Abstract) != 0) ||
                (!eventAccessors.Remover.IsNil &&
                    (_md.GetMethodDefinition(eventAccessors.Remover).Attributes & MethodAttributes.Abstract) != 0))
                eventAttributes |= MethodAttributes.Abstract;
            var physicalHandler = signatures.DecodeEntity(ev.Type, typeContext, platform: false);
            var handler = physicalHandler;
            if (_attrs.IsDotKtAssembly)
            {
                // The Event row owns the native delegate identity; the accessor parameter carries Kotlin's H.
                var parameter = accessor.GetParameters().FirstOrDefault(parameterHandle =>
                    _md.GetParameter(parameterHandle).SequenceNumber == 1);
                handler = ProjectType(parameter, physicalHandler, accessorHandle, names, signatures, typeContext);
            }
            var eventType = signatures.NamedType("kotlin.clr.ClrEvent");
            eventType.Argument.Add(new KType.Types.Argument
            {
                Projection = KType.Types.Argument.Types.Projection.Inv,
                Type = handler,
            });
            var projectedEvent = new Property
            {
                Name = names.String(_md.GetString(ev.Name)),
                ReturnType = eventType,
                Flags = CallableVisibility(accessorHandle, Flags.Property(
                    (accessor.Attributes & MethodAttributes.Static) == 0 &&
                    explicitEventShapes.Contains(_md.GetString(ev.Name) + ":" + TypeKey(physicalHandler))
                        ? eventAttributes | MethodAttributes.Virtual
                        : eventAttributes,
                    canWrite: false,
                    (accessor.Attributes & MethodAttributes.Static) != 0)),
            };
            projectedEvent.PropertyAnnotation.Add(EventDeclarationAnnotation(names, _md, eventAccessors,
                allowRaise: _attrs.IsDotKtAssembly));
            result.Property.Add(projectedEvent);
            propertyNames.Add(_md.GetString(ev.Name));
        }
        foreach (var pair in accessorPairs)
        {
            // This MethodDef only fills an inherited event's ordinary CLR property slot. When a base class supplies the
            // event, publish its inherited event view, still selected at its native owner, and name the getter this
            // class allocated for that slot, so a downstream implementation of the slot binds it by identity. An event
            // reached only through interfaces stays with the interface views the frontend already sees; publishing a
            // class-level view of it would redeclare an interface member.
            if (!pair.Getter.IsNil && KotlinPropertyAccessorCarrier(pair.Getter)?.Inherited == true)
            {
                if (!propertyNames.Contains(pair.Name)
                    && InheritedEventGetterView(def, pair.Name, pair.Getter, names, signatures, typeContext) is { } view)
                {
                    result.Property.Add(view);
                    propertyNames.Add(pair.Name);
                }
                continue;
            }
            var representative = pair.Getter.IsNil ? pair.Setter : pair.Getter;
            result.Property.Add(KotlinAccessorProperty(handle, pair.Declaration, pair.Name,
                pair.Getter, pair.Setter, names, signatures, typeParameterIds,
                isStatic: (_md.GetMethodDefinition(representative).Attributes & MethodAttributes.Static) != 0));
        }
        // Kotlin-authored types already contribute their source members and supertypes.
        // Project their native ancestors at those declarations, not again from the
        // CLR enumeration bridges emitted for the Kotlin type itself.
        if (!kotlinAbi) AddEnumerableIterator(handle, def, result, names, signatures, rawEnumerable);
        AddNativeComparableViews(handle, def, result, names, signatures, typeContext);
        MarkLowPriorityDelegateOverloads(result.Constructor, names);
        MarkLowPriorityDelegateOverloads(result.Function, names);
        if (_companionCarriers.TryGetValue(handle, out var projectedCompanion) &&
            projectedCompanion.Visibility == "protected")
        {
            result.Flags = Flags.AsProtected(result.Flags);
            foreach (var constructor in result.Constructor) constructor.Flags = Flags.AsProtected(constructor.Flags);
            foreach (var function in result.Function) function.Flags = Flags.AsProtected(function.Flags);
            foreach (var property in result.Property)
            {
                property.Flags = Flags.AsProtected(property.Flags);
                if (property.HasGetterFlags) property.GetterFlags = Flags.AsProtected(property.GetterFlags);
                if (property.HasSetterFlags) property.SetterFlags = Flags.AsProtected(property.SetterFlags);
            }
        }
        return result;
    }

    private static string SimpleMethodName(string metadataName)
    {
        var marker = metadataName.LastIndexOf('.');
        return marker < 0 ? metadataName : metadataName[(marker + 1)..];
    }

    private static string TypeKey(KType type) =>
        Convert.ToBase64String(type.ToByteArray());

    // Optional protobuf scalar presence is not Kotlin type identity (for example, absent nullable == false).
    // Classifier presence does matter: class index zero and type-parameter index zero are distinct types.
    private static bool SameProjectedType(KType? left, KType? right)
    {
        if (left is null || right is null) return left is null && right is null;
        return left.Flags == right.Flags && left.Nullable == right.Nullable &&
            left.HasClassName == right.HasClassName && left.ClassName == right.ClassName &&
            left.HasTypeParameter == right.HasTypeParameter && left.TypeParameter == right.TypeParameter &&
            left.HasFlexibleTypeCapabilitiesId == right.HasFlexibleTypeCapabilitiesId &&
            left.FlexibleTypeCapabilitiesId == right.FlexibleTypeCapabilitiesId &&
            SameProjectedType(left.FlexibleUpperBound, right.FlexibleUpperBound) &&
            left.TypeAnnotation.SequenceEqual(right.TypeAnnotation) &&
            left.Argument.Count == right.Argument.Count &&
            left.Argument.Zip(right.Argument).All(pair => pair.First.Projection == pair.Second.Projection &&
                SameProjectedType(pair.First.Type, pair.Second.Type));
    }

    private static string FunctionKey(Function function, NameTable names) =>
        names.StringValue(function.Name) + "`" + function.TypeParameter.Count + "(" +
        string.Join(",", function.ValueParameter.Select(p => TypeKey(p.Type))) + ")";

    private static string FunctionShapeKey(Function function, NameTable names, bool ignoreParameterNames = false) =>
        FunctionKey(function, names) + ":" + TypeKey(function.ReturnType) + "<" +
        string.Join(",", function.TypeParameter.Select(parameter => {
            if (ignoreParameterNames) { parameter = parameter.Clone(); parameter.Name = parameter.Id; }
            return Convert.ToBase64String(parameter.ToByteArray());
        })) + ">";

    private bool IsImplementedInterfaceDeclaration(
        EntityHandle declaration,
        HashSet<string> interfaceKeys,
        SignatureDecoder signatures,
        GenericContext context)
    {
        var owner = declaration.Kind switch
        {
            HandleKind.MemberReference => _md.GetMemberReference((MemberReferenceHandle)declaration).Parent,
            HandleKind.MethodDefinition => _md.GetMethodDefinition((MethodDefinitionHandle)declaration).GetDeclaringType(),
            _ => default,
        };
        if (owner.IsNil ||
            owner.Kind is not (HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification))
            return false;
        return interfaceKeys.Contains(TypeKey(signatures.DecodeEntity(owner, context, platform: false)));
    }

    // A metadata producer need not repeat the transitive InterfaceImpl closure on a class. If an inaccessible direct
    // edge is omitted from Kotlin, walk through it and retain every reachable public interface with its constructed
    // arguments substituted. Otherwise `C : hidden H`, `H : public I` loses the valid CLR `C <: I` relation merely
    // because C# happens to emit a redundant C -> I row while another producer does not.
    private IEnumerable<KType> ProjectedPublicInterfaces(
        TypeDefinition definition,
        NameTable names,
        SignatureDecoder signatures,
        GenericContext context,
        bool includePublicAncestors = false, IReadOnlyDictionary<string, string>? aliasTargets = null,
        Action<KType, MetadataReader, EntityHandle, string>? publicEdge = null)
    {
        var projected = new Dictionary<string, KType>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        HashSet<(string CoreLibrary, string Contract)>? genericCollectionFaces = null;
        Dictionary<string, (string CoreLibrary, string Contract)>? legacyCollectionFaces = null;
        if (!includePublicAncestors && (definition.Attributes & TypeAttributes.Interface) != 0)
            RecordCoreCollectionFace(null, new(_md, context.Type, _definitionPath));
        foreach (var implementationHandle in definition.GetInterfaceImplementations())
        {
            var entity = _md.GetInterfaceImplementation(implementationHandle).Interface;
            if (IsCurrentExistentialCarrier(_md, entity) || Replaced(_md, entity, aliasTargets)) continue;
            Visit(
                _md,
                entity,
                signatures.DecodeEntity(entity, context, platform: false),
                _publicTypeCatalog.Surface(_md, entity),
                definitionPath: null);
        }
        return legacyCollectionFaces is null || genericCollectionFaces is null ? projected.Values : projected
            .Where(pair => !legacyCollectionFaces.TryGetValue(pair.Key, out var face) || !genericCollectionFaces.Contains(face))
            .Select(pair => pair.Value);

        void RecordCoreCollectionFace(string? projectedKey, ResolvedTypeDefinition selected)
        {
            var reader = selected.Reader;
            var row = reader.GetTypeDefinition(selected.Handle);
            var ns = reader.GetString(row.Namespace);
            var name = reader.GetString(row.Name);
            // Only the core collection protocol has these paired compatibility
            // faces. The exact TypeDefs must belong to the same core image.
            var generic = ns == "System.Collections.Generic";
            var contract = (ns, name) switch
            {
                ("System.Collections", "ICollection" or "IComparer" or "IDictionary" or "IEnumerable"
                    or "IEnumerator" or "IEqualityComparer" or "IList") => name,
                ("System.Collections.Generic", "ICollection`1" or "IComparer`1" or "IDictionary`2" or "IEnumerable`1"
                    or "IEnumerator`1" or "IEqualityComparer`1" or "IList`1") => name[..^2],
                _ => null,
            };
            if (contract is null || selected.DefinitionPath is not { } path || !IsCoreLibraryDefinition(selected))
                return;
            if (generic) (genericCollectionFaces ??= []).Add((path, contract));
            else if (projectedKey is not null)
                (legacyCollectionFaces ??= new(StringComparer.Ordinal)).Add(projectedKey, (path, contract));
        }

        static bool Replaced(MetadataReader reader, EntityHandle row, IReadOnlyDictionary<string, string>? bindings) =>
            bindings is not null && NativeSignatureReader.Type(reader, row) is TypeNode.Fqn face && bindings.Values.Contains(face.Name, StringComparer.Ordinal);

        void Visit(
            MetadataReader reader,
            EntityHandle entity,
            KType type,
            PublicTypeSurface surface,
            string? definitionPath)
        {
            if (!surface.IsInterface) return;
            // A compiler-owned operational carrier and its physical parents are not Kotlin supertypes,
            // regardless of the carrier's CLR visibility.
            if (signatures.IsCompilerOwnedSlotCarrier(type)) return;
            var typeKey = TypeKey(type);
            if (surface.IsPublic)
            {
                if (projected.TryAdd(typeKey, type) && !includePublicAncestors && type.HasClassName &&
                    names.ClassName(type.ClassName)?.StartsWith("System.Collections.", StringComparison.Ordinal) == true &&
                    _publicTypeCatalog.TryResolveDefinition(reader, entity, out var selected,
                        definitionPath ?? _definitionPath, exactAssemblyIdentity: true))
                    RecordCoreCollectionFace(typeKey, selected);
                // Ordinary public interfaces continue through the walk so metadata that
                // omits redundant public ancestor rows still contributes the complete accessible CLR relation and
                // MethodImpl declaration-key set.
                // A public interface's own KLIB carries its public parent graph. Flattening that physical CLR closure
                // onto every implementer can invent extra Kotlin obligations (for example the non-generic
                // System.Collections.IEnumerable ancestor of Iterable<T>). Only MethodImpl declaration matching needs
                // to inspect beyond the first public edge.
                if (!includePublicAncestors) return;
            }
            if (!_publicTypeCatalog.TryResolveDefinition(
                    reader, entity, out var resolved, definitionPath)) return;
            var visitKey = AssemblySimpleName(resolved.Reader) + ":" +
                MetadataTokens.GetRowNumber(resolved.Handle) + ":" + typeKey;
            if (!visited.Add(visitKey)) return;

            if (surface.IsPublic) publicEdge?.Invoke(type, reader, entity, definitionPath ?? _definitionPath);
            var inheritedDefinition = resolved.Reader.GetTypeDefinition(resolved.Handle);
            var typeParameters = inheritedDefinition.GetGenericParameters()
                .ToDictionary(handle => handle, handle => resolved.Reader.GetGenericParameter(handle).Index);
            var inheritedContext = new GenericContext(resolved.Handle, default, typeParameters);
            var arguments = type.Argument
                .Where(argument => argument.Type is not null)
                .Select(argument => argument.Type!.Clone())
                .ToImmutableArray();
            var inheritedSignatures = DecoderFor(
                resolved.Reader, names, signatures, resolved.DefinitionPath).ForDeclaration(resolved.Handle);
            // Flatten a hidden interface's accessible parents using its own Kotlin declaration.
            // A replacement on the child must never suppress a different application inherited
            // through that parent. MethodImpl matching still sees the physical CLR interfaces.
            var parentFacts = includePublicAncestors ? null
                : (IsCurrentAssembly(resolved.Reader) ? _attrs : SignatureDecoderSeeds.Attributes(resolved.Reader))
                    .TypeFacts(resolved.Handle)?.Hierarchy;
            var parentAliases = parentFacts?.InterfaceAliasTargets;
            if (parentAliases is not null && !parentFacts!.Interfaces.IsDefaultOrEmpty)
                foreach (var edge in parentFacts.Interfaces)
                    if (edge is TypeNode.Fqn source && parentAliases.ContainsKey(source.Name))
                    {
                        var inherited = SubstituteTypeParameters(inheritedSignatures.FromTypeNode(source), arguments);
                        projected.TryAdd(TypeKey(inherited), inherited);
                    }
            foreach (var parentHandle in inheritedDefinition.GetInterfaceImplementations())
            {
                var parent = resolved.Reader.GetInterfaceImplementation(parentHandle).Interface;
                if (IsCurrentExistentialCarrier(resolved.Reader, parent) || Replaced(resolved.Reader, parent, parentAliases)) continue;
                var parentType = SubstituteTypeParameters(
                    inheritedSignatures.DecodeEntity(parent, inheritedContext, platform: false),
                    arguments);
                Visit(
                    resolved.Reader,
                    parent,
                    parentType,
                    _publicTypeCatalog.Surface(resolved.Reader, parent, surface.TypeArguments),
                    resolved.DefinitionPath);
            }
        }
    }

    private bool IsCurrentExistentialCarrier(MetadataReader reader, EntityHandle entity)
    {
        if (IsCurrentAssembly(reader) && entity.Kind == HandleKind.TypeDefinition &&
            _existentialCarriers.Contains((TypeDefinitionHandle)entity)) return true;
        if (!_publicTypeCatalog.TryResolveDefinition(reader, entity, out var resolved)) return false;
        var attributes = IsCurrentAssembly(resolved.Reader)
            ? _attrs : SignatureDecoderSeeds.Attributes(resolved.Reader);
        var facts = attributes.TypeFacts(resolved.Handle);
        if (facts?.ManagedReference is not null || facts?.HasFlag(KotlinTypeFlags.ConstructedDispatch) == true) return true;
        // Referenced existential views carry the same explicit source-type
        // metadata as local views; their physical parents are not source edges.
        var definition = resolved.Reader.GetTypeDefinition(resolved.Handle);
        return (definition.Attributes & TypeAttributes.Interface) != 0
            && definition.GetGenericParameters().Count == 0
            && attributes.Has(resolved.Handle, "System.Runtime.CompilerServices.CompilerGeneratedAttribute", requireTrust: false)
            && facts?.Representation is TypeNode.Fqn { Args: { Length: > 0 } args }
            && args.All(argument => argument is TypeNode.Star);
    }

    // A CLR class can inherit the implementation of a public interface slot from a
    // non-public derived interface. Once that hidden edge is omitted from the Kotlin
    // surface, the public slot still needs a concrete declaration on the class;
    // otherwise every Kotlin subclass acquires a fictional abstract obligation.
    // C# emits the MethodImpl on J rather than C. Track the constructed interface
    // instances so J<T> : I<T> supplies the correctly substituted public I<T> slot.
    private IEnumerable<InheritedDefaultImplementation> InheritedHiddenInterfaceDefaults(
        TypeDefinition classDefinition,
        NameTable names,
        SignatureDecoder signatures,
        GenericContext classContext)
    {
        var instances = new List<LocalInterfaceInstance>();
        var visited = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var interfaceHandle in classDefinition.GetInterfaceImplementations())
        {
            var entity = _md.GetInterfaceImplementation(interfaceHandle).Interface;
            var surface = _publicTypeCatalog.Surface(_md, entity);
            if (surface.IsPublic && surface.IsInterface ||
                !_publicTypeCatalog.TryResolveDefinition(_md, entity, out var definition))
                continue;
            Visit(new LocalInterfaceInstance(
                definition,
                signatures.DecodeEntity(entity, classContext, platform: false),
                SelectedMetadataTypeApplication(_md, entity, definition, null),
                surface,
                0));
        }

        var candidates = new List<InheritedDefaultImplementation>();
        foreach (var instance in instances.Where(instance => !instance.Surface.IsPublic))
        {
            var reader = instance.Definition.Reader;
            var definition = reader.GetTypeDefinition(instance.Definition.Handle);
            var instanceSignatures = DecoderFor(
                reader, names, signatures, instance.Definition.DefinitionPath).ForDeclaration(instance.Definition.Handle);
            var typeParameters = definition.GetGenericParameters()
                .ToDictionary(h => h, h => reader.GetGenericParameter(h).Index);
            var hiddenContext = new GenericContext(instance.Definition.Handle, default, typeParameters);
            var hiddenArguments = instance.Type.Argument
                .Where(argument => argument.Type is not null)
                .Select(argument => argument.Type!.Clone())
                .ToImmutableArray();
            foreach (var implementationHandle in definition.GetMethodImplementations())
            {
                var implementation = reader.GetMethodImplementation(implementationHandle);
                if (implementation.MethodBody.Kind != HandleKind.MethodDefinition)
                    continue;
                var bodyHandle = (MethodDefinitionHandle)implementation.MethodBody;
                if (!TryResolvePublicInterfaceDeclaration(
                        reader,
                        implementation.MethodDeclaration,
                        instanceSignatures,
                        hiddenContext,
                        hiddenArguments,
                        instance.NativeType.Args,
                        instance.Surface.TypeArguments,
                        instance.Definition.DefinitionPath,
                        names,
                        signatures,
                        out var declarationOwner,
                        out var declarationHandle,
                        out var declarationArguments,
                        out var nativeOwner,
                        out var declarationSignatures))
                    continue;
                var declarationReader = declarationOwner.Reader;
                var declaration = declarationReader.GetMethodDefinition(declarationHandle);
                var body = reader.GetMethodDefinition(bodyHandle);
                if ((body.Attributes & MethodAttributes.Static) != 0 ||
                    (declaration.Attributes & MethodAttributes.Static) != 0)
                    continue;
                var accessor = InheritedAccessor(declarationReader, declarationHandle);
                if (accessor is { Kind: 0 } || accessor is null && (declaration.Attributes & MethodAttributes.SpecialName) != 0 &&
                    !IsInheritedOperator(declarationReader, declarationHandle, declarationSignatures))
                    continue;
                var slotKey = AssemblySimpleName(declarationReader) + ":" +
                    MetadataTokens.GetRowNumber(declarationHandle) + ":" +
                    TypeNode.ToJson(nativeOwner);
                candidates.Add(new InheritedDefaultImplementation(
                    declarationOwner,
                    declarationHandle,
                    SimpleMethodName(declarationReader.GetString(declaration.Name)),
                    declarationArguments,
                    declarationSignatures,
                    accessor?.Name,
                    accessor?.Kind ?? 0,
                    accessor is null
                        ? null
                        : AssemblySimpleName(declarationReader) + ":" +
                            accessor.Value.Association.Kind + ":" +
                            MetadataTokens.GetRowNumber(accessor.Value.Association) + ":" +
                            (accessor.Value.Association.Kind == HandleKind.EventDefinition
                                ? TypeNode.ToJson(nativeOwner) : string.Join(",", declarationArguments.Select(TypeKey))),
                    slotKey,
                    (body.Attributes & MethodAttributes.Abstract) != 0,
                    instance.Depth,
                    IsExplicit: false,
                    NativeOwner: nativeOwner,
                    EventDefinition: accessor?.Association.Kind == HandleKind.EventDefinition
                        ? (EventDefinitionHandle)accessor.Value.Association : default));
            }
        }

        foreach (var group in candidates.GroupBy(candidate => candidate.SlotKey, StringComparer.Ordinal))
        {
            var depth = group.Min(candidate => candidate.Depth);
            var closest = group.Where(candidate => candidate.Depth == depth).ToArray();
            // An abstract reimplementation is a new abstract declaration for the same
            // CLR slot and suppresses every less-derived default body.
            if (closest.Any(candidate => candidate.IsAbstract)) continue;
            yield return closest[0];
        }

        void Visit(LocalInterfaceInstance instance)
        {
            var reader = instance.Definition.Reader;
            var handle = instance.Definition.Handle;
            var key = AssemblySimpleName(reader) + ":" + MetadataTokens.GetRowNumber(handle) + ":" +
                TypeNode.ToJson(instance.NativeType);
            if (visited.TryGetValue(key, out var previousDepth) && previousDepth <= instance.Depth) return;
            visited[key] = instance.Depth;
            instances.Add(instance);
            var definition = reader.GetTypeDefinition(handle);
            var typeParameters = definition.GetGenericParameters()
                .ToDictionary(h => h, h => reader.GetGenericParameter(h).Index);
            var context = new GenericContext(handle, default, typeParameters);
            var arguments = instance.Type.Argument
                .Where(argument => argument.Type is not null)
                .Select(argument => argument.Type!.Clone())
                .ToImmutableArray();
            foreach (var parentHandle in definition.GetInterfaceImplementations())
            {
                var parentEntity = reader.GetInterfaceImplementation(parentHandle).Interface;
                if (!_publicTypeCatalog.TryResolveDefinition(
                        reader,
                        parentEntity,
                        out var parentDefinition,
                        instance.Definition.DefinitionPath)) continue;
                var parentType = DecoderFor(
                        reader, names, signatures, instance.Definition.DefinitionPath)
                    .DecodeEntity(parentEntity, context, platform: false);
                Visit(new LocalInterfaceInstance(
                    parentDefinition,
                    SubstituteTypeParameters(parentType, arguments),
                    SelectedMetadataTypeApplication(reader, parentEntity, parentDefinition, instance.NativeType.Args),
                    _publicTypeCatalog.Surface(reader, parentEntity, instance.Surface.TypeArguments),
                    instance.Depth + 1));
            }
        }

    }

    private static TypeNode.Fqn SelectedMetadataTypeApplication(MetadataReader reader, EntityHandle entity,
        ResolvedTypeDefinition definition, TypeNode[]? arguments)
    {
        static TypeNode.Fqn Nominal(string scope, string name) => new(name) { Assembly = new AssemblyName(scope).Name };
        var application = (TypeNode.Fqn)NativeSignatureReader.Type(reader, entity, arguments, Nominal);
        var (scope, name) = NativeSignatureReader.NominalLeaf(definition.Reader, definition.Handle);
        return Nominal(scope, name) with { Args = application.Args };
    }

    private bool TryResolvePublicInterfaceDeclaration(
        MetadataReader reader,
        EntityHandle declarationEntity,
        SignatureDecoder sourceSignatures,
        GenericContext sourceContext,
        ImmutableArray<KType> sourceArguments,
        TypeNode[]? sourceNativeArguments,
        ImmutableArray<bool> sourceArgumentSurface,
        string? sourceDefinitionPath,
        NameTable names,
        SignatureDecoder currentSignatures,
        out ResolvedTypeDefinition declarationOwner,
        out MethodDefinitionHandle declarationHandle,
        out ImmutableArray<KType> declarationArguments,
        out TypeNode.Fqn nativeOwner,
        out SignatureDecoder declarationSignatures)
    {
        declarationOwner = null!;
        declarationHandle = default;
        declarationArguments = [];
        nativeOwner = null!;
        declarationSignatures = null!;

        EntityHandle owner;
        string methodName;
        if (declarationEntity.Kind == HandleKind.MethodDefinition)
        {
            var method = reader.GetMethodDefinition((MethodDefinitionHandle)declarationEntity);
            owner = method.GetDeclaringType();
            methodName = reader.GetString(method.Name);
        }
        else if (declarationEntity.Kind == HandleKind.MemberReference)
        {
            var member = reader.GetMemberReference((MemberReferenceHandle)declarationEntity);
            if (member.GetKind() != MemberReferenceKind.Method) return false;
            owner = member.Parent;
            methodName = reader.GetString(member.Name);
        }
        else
        {
            return false;
        }

        if (owner.IsNil ||
            owner.Kind is not (HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification) ||
            !_publicTypeCatalog.TryResolveDefinition(
                reader, owner, out var resolvedOwner, sourceDefinitionPath))
            return false;

        var ownerSurface = _publicTypeCatalog.Surface(reader, owner, sourceArgumentSurface);
        if (!ownerSurface.IsPublic || !ownerSurface.IsInterface) return false;

        var ownerType = SubstituteTypeParameters(
            sourceSignatures.DecodeEntity(owner, sourceContext, platform: false),
            sourceArguments);
        declarationArguments = ownerType.Argument
            .Where(argument => argument.Type is not null)
            .Select(argument => argument.Type!.Clone())
            .ToImmutableArray();
        declarationOwner = resolvedOwner;
        nativeOwner = SelectedMetadataTypeApplication(reader, owner, resolvedOwner, sourceNativeArguments);
        var declarationReader = resolvedOwner.Reader;
        declarationSignatures = DecoderFor(
            declarationReader, names, currentSignatures, resolvedOwner.DefinitionPath).ForDeclaration(resolvedOwner.Handle);

        if (declarationEntity.Kind == HandleKind.MethodDefinition &&
            reader.GetGuid(reader.GetModuleDefinition().Mvid) ==
                declarationReader.GetGuid(declarationReader.GetModuleDefinition().Mvid))
        {
            declarationHandle = (MethodDefinitionHandle)declarationEntity;
            return true;
        }

        var candidates = new List<MethodDefinitionHandle>();
        var identitySignatures = new RawSignatureTypeProvider((metadata, entity) =>
        {
            var path = ReferenceEquals(metadata, reader) ? sourceDefinitionPath : resolvedOwner.DefinitionPath;
            if (_publicTypeCatalog.TryResolveDefinition(metadata, entity, out var definition, path))
                return definition.Reader.GetGuid(definition.Reader.GetModuleDefinition().Mvid) + ":" +
                    MetadataTokens.GetRowNumber(definition.Handle);
            // An external TypeRef is already a scoped nominal identity, even when the projection
            // set does not contain its definition. Compare that exact symbolic identity; do not
            // require loading unrelated assemblies just to compare two identical signatures.
            if (entity.Kind == HandleKind.TypeReference)
                return RawSignatureTypeProvider.ScopedReferenceIdentity(metadata, (TypeReferenceHandle)entity);
            throw new InvalidDataException("Cannot resolve a MethodImpl signature type from the reference catalog");
        });
        MethodSignature<string>? referenceIdentity = declarationEntity.Kind == HandleKind.MemberReference
            ? reader.GetMemberReference((MemberReferenceHandle)declarationEntity)
                .DecodeProjectedMethodSignature(identitySignatures, sourceContext)
            : null;
        foreach (var candidateHandle in declarationReader.GetTypeDefinition(resolvedOwner.Handle).GetMethods())
        {
            var candidate = declarationReader.GetMethodDefinition(candidateHandle);
            if (!StringComparer.Ordinal.Equals(declarationReader.GetString(candidate.Name), methodName))
                continue;
            if (referenceIdentity is { } reference &&
                candidate.GetGenericParameters().Count != reference.GenericParameterCount)
                continue;
            var candidateContext = InheritedContext(declarationReader, candidateHandle, candidate);
            if (referenceIdentity is { } expectedIdentity)
            {
                var actualIdentity = candidate.DecodeProjectedSignature(identitySignatures, candidateContext);
                if (actualIdentity.Header != expectedIdentity.Header
                    || actualIdentity.RequiredParameterCount != expectedIdentity.RequiredParameterCount
                    || actualIdentity.ReturnType != expectedIdentity.ReturnType
                    || !actualIdentity.ParameterTypes.SequenceEqual(expectedIdentity.ParameterTypes))
                    continue;
            }
            // MethodImpl selects a CLR declaration, before its Kotlin projection.
            // A MemberRef has no declaration method frame: comparing projected
            // KTypes would mistake physical companion slots for source variables.
            // The exact raw signature above retains generic positions and modifiers.
            candidates.Add(candidateHandle);
        }
        if (candidates.Count != 1) return false;
        declarationHandle = candidates[0];
        return true;
    }

    private Property? InheritedVisibleClassMember(
        TypeDefinition definition,
        string name,
        NameTable names,
        SignatureDecoder signatures,
        GenericContext context,
        KType? eventHandler = null,
        bool sourceEvent = false)
    {
        var surfaceOwner = context.Type;
        var reader = _md;
        var decoder = signatures;
        var projectionOwner = context.Type;
        TypeNode[]? nativeArguments = null;
        string? definitionPath = _definitionPath;
        ImmutableArray<KType> arguments = [];
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (!definition.BaseType.IsNil)
        {
            var baseEntity = definition.BaseType;
            if (!_publicTypeCatalog.TryResolveDefinition(reader, baseEntity, out var resolved, definitionPath))
                return null;
            var constructed = SubstituteTypeParameters(
                decoder.DecodeEntity(baseEntity, context, platform: false), arguments);
            var nativeOwner = SelectedMetadataTypeApplication(reader, baseEntity, resolved, nativeArguments);
            nativeArguments = nativeOwner.Args;
            var key = AssemblySimpleName(resolved.Reader) + ":" + MetadataTokens.GetRowNumber(resolved.Handle);
            if (!visited.Add(key)) return null;
            reader = resolved.Reader;
            definitionPath = resolved.DefinitionPath;
            decoder = DecoderFor(reader, names, signatures, definitionPath).ForDeclaration(resolved.Handle);
            arguments = decoder.DeclarationArguments(resolved.Handle, constructed);
            definition = reader.GetTypeDefinition(resolved.Handle);
            context = new GenericContext(resolved.Handle, default,
                definition.GetGenericParameters().ToDictionary(handle => handle,
                    handle => reader.GetGenericParameter(handle).Index));
            foreach (var propertyHandle in definition.GetProperties())
            {
                var property = reader.GetPropertyDefinition(propertyHandle);
                var accessors = property.GetAccessors();
                if (KotlinPropertySourceName(reader, decoder.Attributes, property, accessors) != name) continue;
                var representativeHandle = accessors.Getter.IsNil ? accessors.Setter : accessors.Getter;
                if (representativeHandle.IsNil) continue;
                var representative = reader.GetMethodDefinition(representativeHandle);
                if (!IsPublicOrProtected(representative.Attributes) ||
                    (representative.Attributes & MethodAttributes.Static) != 0) continue;
                var signature = property.DecodeProjectedSignature(decoder, context with { Method = representativeHandle });
                if (signature.ParameterTypes.Length != 0) continue;
                var propertyType = !accessors.Getter.IsNil
                    ? ProjectInheritedReturn(reader, representativeHandle, representative, signature.ReturnType, decoder)
                    : ProjectInheritedType(reader,
                        representative.GetParameters().FirstOrDefault(parameter =>
                            reader.GetParameter(parameter).SequenceNumber == 1),
                        signature.ReturnType, representativeHandle, decoder);
                // Carriers and NRT describe the declaration's type tree, before owner arguments expand it.
                propertyType = SubstituteTypeParameters(propertyType, arguments);
                var canWrite = !accessors.Setter.IsNil &&
                    IsPublicOrProtected(reader.GetMethodDefinition(accessors.Setter).Attributes);
                var projected = new Property
                {
                    Name = names.String(name),
                    ReturnType = propertyType,
                    Flags = CallableVisibility(decoder.Attributes, representativeHandle,
                        Flags.Property(representative.Attributes, canWrite, isStatic: false)),
                    SetterValueParameter = canWrite
                        ? new ValueParameter { Name = names.String("value"), Type = propertyType.Clone() }
                        : null,
                };
                if (!accessors.Getter.IsNil)
                    projected.GetterFlags = CallableVisibility(decoder.Attributes, accessors.Getter,
                        Flags.Accessor(reader.GetMethodDefinition(accessors.Getter).Attributes));
                if (canWrite)
                    projected.SetterFlags = CallableVisibility(decoder.Attributes, accessors.Setter,
                        Flags.Accessor(reader.GetMethodDefinition(accessors.Setter).Attributes));
                // This is a new CLR view on the derived class, not a new Kotlin
                // declaration. Its accessor is the MethodDef already selected above,
                // whether the base assembly was built by DotKt or another compiler.
                if (!accessors.Getter.IsNil)
                    AttachAccessorKey(projected, names, projectionOwner, reader, accessors.Getter, setter: false, nativeOwner);
                if (canWrite)
                    AttachAccessorKey(projected, names, projectionOwner, reader, accessors.Setter, setter: true, nativeOwner);
                return projected;
            }
            // Fields occupy the same source member namespace as properties, but do not fulfill interface slots.
            // Keep the nearest field's own declaration alongside the hidden slot-completion property. Decode its
            // carriers/NRT in the declaring frame before applying the constructed base arguments.
            foreach (var fieldHandle in definition.GetFields())
            {
                var field = reader.GetFieldDefinition(fieldHandle);
                if (reader.GetString(field.Name) != name || !IsPublicOrProtected(field.Attributes)) continue;
                if ((field.Attributes & FieldAttributes.Static) != 0) return null;
                var fieldType = ProjectInheritedType(reader, fieldHandle,
                    field.DecodeProjectedSignature(decoder, context), resolved.Handle, decoder);
                fieldType = SubstituteTypeParameters(fieldType, arguments);
                var canWrite = (field.Attributes & (FieldAttributes.InitOnly | FieldAttributes.Literal)) == 0 &&
                    !MemberHasFlag(decoder.Attributes, fieldHandle, MemberFlags.ReadOnly);
                var projected = new Property
                {
                    Name = names.String(name),
                    ReturnType = fieldType,
                    Flags = CallableVisibility(decoder.Attributes, fieldHandle,
                        Flags.Property(field.Attributes, canWrite) | 1),
                    SetterValueParameter = canWrite
                        ? new ValueParameter { Name = names.String("value"), Type = fieldType.Clone() }
                        : null,
                };
                projected.PropertyAnnotation.Add(ClrFieldAnnotation(names));
                AttachFieldKey(projected, names, surfaceOwner, reader, fieldHandle);
                return projected;
            }
            // A Kotlin property is named by its source name alone (properties do not overload), so an inherited
            // Kotlin event view selects the nearest same-named event without comparing handler spellings.
            if (eventHandler is null && !sourceEvent) continue;
            foreach (var eventHandle in definition.GetEvents())
            {
                var declaration = reader.GetEventDefinition(eventHandle);
                if (reader.GetString(declaration.Name) != name) continue;
                var accessors = declaration.GetAccessors();
                var accessor = accessors.Adder.IsNil ? accessors.Remover : accessors.Adder;
                if (accessor.IsNil) continue;
                var method = reader.GetMethodDefinition(accessor);
                if (!IsPublicOrProtected(method.Attributes) || (method.Attributes & MethodAttributes.Static) != 0) continue;
                var handler = decoder.DecodeEntity(declaration.Type, context, platform: false);
                if (eventHandler is not null && TypeKey(SubstituteTypeParameters(handler, arguments)) != TypeKey(eventHandler)) continue;
                if (decoder.Attributes.IsDotKtAssembly)
                    handler = ProjectInheritedType(reader, method.GetParameters().FirstOrDefault(handle =>
                        reader.GetParameter(handle).SequenceNumber == 1), handler, accessor, decoder);
                var eventType = decoder.NamedType("kotlin.clr.ClrEvent");
                eventType.Argument.Add(new KType.Types.Argument {
                    Projection = KType.Types.Argument.Types.Projection.Inv,
                    Type = SubstituteTypeParameters(handler, arguments),
                });
                var projected = new Property {
                    Name = names.String(name), ReturnType = eventType,
                    Flags = CallableVisibility(decoder.Attributes, accessor,
                        Flags.Property(method.Attributes, canWrite: false, isStatic: false)),
                };
                projected.PropertyAnnotation.Add(EventDeclarationAnnotation(names, reader, accessors, nativeOwner,
                    allowRaise: decoder.Attributes.IsDotKtAssembly));
                return projected;
            }
        }
        return null;
    }

    private Property? InheritedEventGetterView(TypeDefinition definition, string name, MethodDefinitionHandle getter,
        NameTable names, SignatureDecoder signatures, GenericContext context)
    {
        var owner = _md.GetString(definition.Name);
        var identity = KlibCallableIdentity(getter)
            ?? throw new InvalidDataException($"inherited event getter '{owner}.{name}' has no declaration identity");
        var view = InheritedVisibleClassMember(definition, name, names, signatures, context, sourceEvent: true);
        if (view is null) return null;
        if (!view.PropertyAnnotation.Any(annotation => annotation.Id == names.Class("kotlin.clr.ClrEventDeclaration")))
            throw new InvalidDataException($"inherited event getter '{owner}.{name}' reaches a base property, not an event");
        view.Flags = Flags.AsOpen(view.Flags);
        view.PropertyAnnotation.Add(KotlinDeclarationIdentityAnnotation(names, identity, ""));
        return view;
    }

    private SignatureDecoder DecoderFor(
        MetadataReader reader,
        NameTable names,
        SignatureDecoder currentSignatures,
        string? definitionPath)
    {
        if (IsCurrentAssembly(reader)) return currentSignatures;
        if (definitionPath is null)
            throw new InvalidOperationException(
                "external signature decoding requires the resolved definition path");
        var source = _externalSignatureDecoders.Get(definitionPath, reader);
        return new SignatureDecoder(
            source.Reader,
            names,
            source.Attributes,
            source.ArityNames,
            _delegateCatalog,
            _companionCatalog,
            _innerCatalog,
            source.Seeds,
            _externalSignatureDecoders,
            _publicTypeCatalog);
    }

    public void Dispose() => _externalSignatureDecoders.Dispose();

    private static GenericContext InheritedContext(
        MetadataReader reader,
        MethodDefinitionHandle methodHandle,
        MethodDefinition method)
    {
        var owner = method.GetDeclaringType();
        return new GenericContext(
            owner,
            methodHandle,
            reader.GetTypeDefinition(owner).GetGenericParameters()
                .ToDictionary(handle => handle, handle => reader.GetGenericParameter(handle).Index));
    }

    private static (string Name, int Kind, EntityHandle Association)? InheritedAccessor(
        MetadataReader reader,
        MethodDefinitionHandle methodHandle)
    {
        var owner = reader.GetMethodDefinition(methodHandle).GetDeclaringType();
        foreach (var propertyHandle in reader.GetTypeDefinition(owner).GetProperties())
        {
            var property = reader.GetPropertyDefinition(propertyHandle);
            var accessors = property.GetAccessors();
            if (accessors.Getter == methodHandle)
                return (SimpleMethodName(reader.GetString(property.Name)), 1, propertyHandle);
            if (accessors.Setter == methodHandle)
                return (SimpleMethodName(reader.GetString(property.Name)), 2, propertyHandle);
            if (accessors.Others.Contains(methodHandle)) return ("", 0, propertyHandle);
        }
        foreach (var eventHandle in reader.GetTypeDefinition(owner).GetEvents())
        {
            var @event = reader.GetEventDefinition(eventHandle);
            var accessors = @event.GetAccessors();
            if (accessors.Adder == methodHandle)
                return (SimpleMethodName(reader.GetString(@event.Name)), 3, eventHandle);
            if (accessors.Remover == methodHandle)
                return (SimpleMethodName(reader.GetString(@event.Name)), 4, eventHandle);
            if (accessors.Raiser == methodHandle || accessors.Others.Contains(methodHandle)) return ("", 0, eventHandle);
        }
        return null;
    }

    private KType ProjectInheritedReturn(
        MetadataReader reader,
        MethodDefinitionHandle methodHandle,
        MethodDefinition method,
        KType physical,
        SignatureDecoder signatures, IReadOnlySet<int>? valueOwnerParameters = null,
        ImmutableArray<KType> ownerArguments = default)
    {
        var returnHandle = method.GetParameters()
            .FirstOrDefault(handle => reader.GetParameter(handle).SequenceNumber == 0);
        if (signatures.ByRefElement(physical) is { } element) physical = element;
        return ProjectInheritedType(
            reader,
            returnHandle,
            physical,
            methodHandle,
            signatures,
            flowContract: true, valueOwnerParameters: valueOwnerParameters, ownerArguments: ownerArguments);
    }

    private IEnumerable<ValueParameter> InheritedParameters(
        MetadataReader reader,
        MethodDefinitionHandle methodHandle,
        MethodDefinition method,
        ImmutableArray<KType> types,
        NameTable names,
        SignatureDecoder signatures,
        ImmutableArray<KType> substitutedDeclarationTypes = default,
        ImmutableArray<SignatureDecoder> argumentSignatures = default, IReadOnlySet<int>? valueOwnerParameters = null,
        ImmutableArray<KType> ownerArguments = default)
    {
        var rows = method.GetParameters()
            .Select(handle => (Handle: handle, Row: reader.GetParameter(handle)))
            .Where(parameter => parameter.Row.SequenceNumber > 0)
            .ToDictionary(parameter => parameter.Row.SequenceNumber);
        for (var i = 0; i < types.Length; i++)
        {
            // A declaration's single T slot contributes only outer NRT after
            // substitution; it does not annotate the inserted argument tree.
            var outerNullabilityOnly = !substitutedDeclarationTypes.IsDefault &&
                substitutedDeclarationTypes[i].HasTypeParameter &&
                substitutedDeclarationTypes[i].TypeParameter >= 0 &&
                !argumentSignatures.IsDefault && substitutedDeclarationTypes[i].TypeParameter < argumentSignatures.Length;
            var argumentDecoder = outerNullabilityOnly
                ? argumentSignatures[substitutedDeclarationTypes[i].TypeParameter] : null;
            if (!rows.TryGetValue(i + 1, out var entry))
            {
                yield return new ValueParameter
                {
                    Name = names.String($"arg{i}"),
                    Type = ProjectInheritedType(
                        reader, default, types[i], methodHandle, signatures,
                        outerNullabilityOnly: outerNullabilityOnly, argumentSignatures: argumentDecoder, valueOwnerParameters: valueOwnerParameters),
                };
                continue;
            }
            var attrs = signatures.Attributes;
            var name = entry.Row.Name.IsNil ? $"arg{i}" : reader.GetString(entry.Row.Name);
            var type = ProjectInheritedType(
                reader, entry.Handle, types[i], methodHandle, signatures,
                outerNullabilityOnly: outerNullabilityOnly, argumentSignatures: argumentDecoder,
                valueOwnerParameters: valueOwnerParameters, ownerArguments: ownerArguments);
            var value = new ValueParameter
            {
                Name = names.String(string.IsNullOrEmpty(name) ? $"arg{i}" : name),
                Type = type,
                Flags = (entry.Row.Attributes & (ParameterAttributes.Optional | ParameterAttributes.HasDefault)) != 0 ||
                    attrs.Has(entry.Handle, CompilerCarrierCatalog.Default)
                        ? 1 << 1
                        : 0,
            };
            if (attrs.Has(entry.Handle, "System.ParamArrayAttribute", requireTrust: false) &&
                signatures.ArrayElement(type) is { } element)
                value.VarargElementType = element;
            yield return value;
        }
    }

    private Function InheritedFunction(
        InheritedDefaultImplementation inherited,
        string name,
        int kotlinFlags,
        NameTable names,
        ImmutableArray<SignatureDecoder> argumentSignatures = default, IReadOnlySet<int>? valueOwnerParameters = null)
    {
        var reader = inherited.Reader;
        var declarationHandle = inherited.Declaration;
        var declaration = reader.GetMethodDefinition(declarationHandle);
        var context = InheritedContext(reader, declarationHandle, declaration);
        var signature = declaration.DecodeProjectedSignature(inherited.Signatures, context);
        var returnType = SubstituteTypeParameters(signature.ReturnType, inherited.InterfaceArguments);
        var attrs = inherited.Signatures.Attributes;
        kotlinFlags |= attrs.KotlinMemberFlags(declarationHandle);
        var logicalSuspendReturn = (kotlinFlags & (int)MemberFlags.Suspend) != 0
            ? attrs.KotlinSuspendResult(declarationHandle)
                ?? throw new InvalidDataException(
                    $"suspend MethodDef '{reader.GetString(declaration.Name)}' has no trusted logical-result carrier")
            : null;
        var parameterTypes = signature.ParameterTypes
            .Select(type => SubstituteTypeParameters(type, inherited.InterfaceArguments))
            .ToImmutableArray();
        var function = new Function
        {
            Name = names.String(name),
            Flags = Flags.Callable(
                MethodAttributes.Public,
                modality: inherited.IsAbstract ? 2 : inherited.IsExplicit ? 1 : 0,
                kotlinFlags,
                memberKind: inherited.IsExplicit ? Flags.FakeOverride : Flags.DeclarationMember),
            ReturnType = logicalSuspendReturn is TypeNode suspendReturn
                ? SubstituteTypeParameters(
                    ProjectSemanticReturn(reader, declaration, suspendReturn, inherited.Signatures), inherited.InterfaceArguments)
                : ProjectInheritedReturn(
                    reader, declarationHandle, declaration, returnType, inherited.Signatures, valueOwnerParameters,
                    inherited.InterfaceArguments),
            ValueParameter = {
                InheritedParameters(
                    reader,
                    declarationHandle,
                    declaration,
                    parameterTypes,
                    names,
                    inherited.Signatures,
                    !argumentSignatures.IsDefault ? signature.ParameterTypes : default,
                    argumentSignatures, valueOwnerParameters, inherited.InterfaceArguments)
            },
        };
        AddInheritedMethodTypeParameters(
            reader,
            declarationHandle,
            declaration,
            function,
            names,
            inherited.Signatures,
            context,
            inherited.InterfaceArguments);
        ApplySourceFunctionPriority(function, kotlinFlags, names);
        if (inherited.IsExplicit)
        {
            function.FunctionAnnotation.Add(ExplicitSlotAnnotations(names));
            function.Flags |= 1;
        }
        return function;
    }

    private KType ProjectInheritedType(
        MetadataReader reader,
        EntityHandle slot,
        KType physical,
        EntityHandle contextOwner,
        SignatureDecoder signatures,
        bool flowContract = false,
        bool outerNullabilityOnly = false,
        SignatureDecoder? argumentSignatures = null,
        bool preserveDecodedNullable = false, IReadOnlySet<int>? valueOwnerParameters = null,
        ImmutableArray<KType> ownerArguments = default)
    {
        var attrs = signatures.Attributes;
        return ProjectSlot(attrs, slot, physical, NullableContext(reader, attrs, contextOwner), signatures,
            flowContract, outerNullabilityOnly, argumentSignatures, preserveDecodedNullable, valueOwnerParameters,
            ownerArguments);
    }

    private void AddInheritedMethodTypeParameters(
        MetadataReader reader,
        MethodDefinitionHandle methodHandle,
        MethodDefinition method,
        Function function,
        NameTable names,
        SignatureDecoder signatures,
        GenericContext context,
        ImmutableArray<KType> interfaceArguments)
    {
        var nullableFrame = NullableFrameMetadata.MethodFrame(signatures.Attributes, methodHandle);
        foreach (var parameterHandle in method.GetGenericParameters())
        {
            var parameter = reader.GetGenericParameter(parameterHandle);
            if (nullableFrame is not null && parameter.Index >= nullableFrame.SourceArity) continue;
            var projected = new TypeParameter
            {
                Id = 10000 + parameter.Index,
                Name = names.String(reader.GetString(parameter.Name)),
                Variance = TypeParameter.Types.Variance.Inv,
            };
            foreach (var constraint in KotlinNominalConstraints(reader, parameter))
            {
                projected.UpperBound.Add(SubstituteTypeParameters(
                    signatures.DecodeEntity(constraint.Type, context, platform: false),
                    interfaceArguments));
            }
            function.TypeParameter.Add(projected);
        }
        RestoreErasedMethodBounds(
            methodHandle,
            function.TypeParameter,
            signatures,
            interfaceArguments,
            signatures.Attributes);
    }

    private bool IsCurrentAssembly(MetadataReader reader) =>
        reader.GetGuid(reader.GetModuleDefinition().Mvid) == _md.GetGuid(_md.GetModuleDefinition().Mvid);

    private static string AssemblySimpleName(MetadataReader reader) => reader.IsAssembly
        ? reader.GetString(reader.GetAssemblyDefinition().Name)
        : reader.GetGuid(reader.GetModuleDefinition().Mvid).ToString("N");

    private static byte NullableContext(
        MetadataReader reader,
        MetadataAttributes attrs,
        EntityHandle owner)
    {
        var current = owner;
        while (!current.IsNil)
        {
            if (attrs.Byte(current, MetadataAttributes.NullableContext, requireTrust: false) is byte value)
                return value;
            current = current.Kind switch
            {
                HandleKind.MethodDefinition => reader.GetMethodDefinition(
                    (MethodDefinitionHandle)current).GetDeclaringType(),
                HandleKind.TypeDefinition => reader.GetTypeDefinition(
                    (TypeDefinitionHandle)current).GetDeclaringType(),
                _ => default,
            };
        }
        return 0;
    }

    private static KType SubstituteTypeParameters(KType source, ImmutableArray<KType> arguments,
        Func<KType, int, bool>? preserveArgumentShape = null)
    {
        if (source.HasTypeParameter && source.TypeParameter >= 0 && source.TypeParameter < arguments.Length)
        {
            var replacement = arguments[source.TypeParameter].Clone();
            if (preserveArgumentShape?.Invoke(source, source.TypeParameter) == true) return replacement;
            // Substitution replaces the classifier, not the use-site nullability. `T?` instantiated with a non-null
            // owner argument remains nullable; returning the argument verbatim weakened restored method bounds such
            // as `E : T?` to `E : String` on inherited interface declarations.
            if (source.Nullable)
            {
                // T? closes over the nullable upper bound of a platform argument, not another flexible type.
                if (replacement.FlexibleUpperBound is { } upperBound) replacement = upperBound.Clone();
                replacement.Nullable = true;
            }
            if (source.FlexibleUpperBound is { } sourceUpper)
            {
                replacement.Nullable = source.Nullable || replacement.Nullable;
                replacement.FlexibleTypeCapabilitiesId = source.FlexibleTypeCapabilitiesId;
                replacement.FlexibleUpperBound = SubstituteTypeParameters(sourceUpper, arguments, preserveArgumentShape);
                replacement.FlexibleUpperBound.ClearFlexibleTypeCapabilitiesId();
                replacement.FlexibleUpperBound.FlexibleUpperBound = null;
            }
            return replacement;
        }
        var copy = source.Clone();
        for (var i = 0; i < copy.Argument.Count; i++)
            if (source.Argument[i].Type is { } argument)
                copy.Argument[i].Type = SubstituteTypeParameters(argument, arguments, preserveArgumentShape);
        if (source.FlexibleUpperBound is { } upper)
            copy.FlexibleUpperBound = SubstituteTypeParameters(upper, arguments, preserveArgumentShape);
        return copy;
    }


    private void AddMethodTypeParameters(
        MethodDefinitionHandle methodHandle,
        MethodDefinition method,
        Function function,
        NameTable names,
        SignatureDecoder signatures,
        GenericContext context,
        IReadOnlyCollection<int>? semanticReified)
    {
        foreach (var gpHandle in SourceMethodParameters(methodHandle))
        {
            var gp = _md.GetGenericParameter(gpHandle);
            var parameter = new TypeParameter
            {
                Id = 10000 + gp.Index,
                Name = names.String(_md.GetString(gp.Name)),
                Variance = TypeParameter.Types.Variance.Inv,
                Reified = semanticReified?.Contains(gp.Index) == true,
            };
            foreach (var constraint in KotlinNominalConstraints(_md, gp))
            {
                parameter.UpperBound.Add(signatures.DecodeEntity(constraint.Type, context, platform: false));
            }
            function.TypeParameter.Add(parameter);
        }
        RestoreErasedMethodBounds(methodHandle, function.TypeParameter, signatures);
    }

    private void RestoreErasedMethodBounds(
        MethodDefinitionHandle methodHandle,
        Google.Protobuf.Collections.RepeatedField<TypeParameter> parameters,
        SignatureDecoder signatures,
        ImmutableArray<KType> ownerArguments = default,
        MetadataAttributes? attributes = null)
    {
        attributes ??= _attrs;
        if (attributes.Member(methodHandle)?.Bounds is not { } bounds) return;
        foreach (var (index, types) in bounds)
        {
            var parameter = parameters.FirstOrDefault(candidate => candidate.Id == 10000 + index)
                ?? throw new InvalidDataException(
                    "[KotlinMemberMetadata] bound index exceeds Kotlin method generic arity");
            var restored = types.Select(node =>
            {
                var bound = signatures.FromTypeNode(node);
                return ownerArguments.IsDefaultOrEmpty
                    ? bound
                    : SubstituteTypeParameters(bound, ownerArguments);
            }).ToArray();
            // An empty source list explicitly restores an unbounded Kotlin parameter whose CLR
            // declaration may carry an implementation-only nullable companion constraint.
            parameter.UpperBound.Clear();
            parameter.UpperBound.Add(restored);
        }
    }

    private void AddValueClassRepresentation(
        TypeDefinitionHandle ownerHandle,
        TypeDefinition owner,
        Class declaration,
        NameTable names,
        SignatureDecoder signatures,
        GenericContext context)
    {
        // The trusted Value flag identifies the source value-class declaration. Its one
        // declared instance field is the underlying value; static fields are unrelated
        // implementation details. Preserve the Kotlin property name independently of
        // constructor visibility/order so FIR need not reconstruct it from a projected
        // primary constructor.
        var instanceFields = owner.GetFields()
            .Select(handle => (Handle: handle, Field: _md.GetFieldDefinition(handle)))
            .Where(x => (x.Field.Attributes & FieldAttributes.Static) == 0)
            .ToArray();
        if (instanceFields.Length != 1) return;

        var (fieldHandle, field) = instanceFields[0];
        var fieldName = _md.GetString(field.Name);
        var propertyName = owner.GetProperties()
            .Select(handle => _md.GetString(_md.GetPropertyDefinition(handle).Name))
            .FirstOrDefault(name =>
                fieldName == name ||
                fieldName == "<" + name + ">k__BackingField")
            ?? fieldName;

        declaration.InlineClassUnderlyingPropertyName = names.String(propertyName);
        declaration.InlineClassUnderlyingType = ProjectType(
            fieldHandle,
            field.DecodeProjectedSignature(signatures, context),
            ownerHandle,
            names,
            signatures,
            context);
    }

    // The awaitable pattern is selected here, once, for every published `await` bridge: the GetAwaiter provider,
    // the awaiter's IsCompleted/OnCompleted/GetResult and, for the capture-control overload, ConfigureAwait(bool)
    // with the configured awaitable's own chain. Each member must be the single applicable declaration at its site.
    // Two applicable declarations are ambiguous and the bridge is not published, so the frontend rejects the await
    // rather than a later pass choosing one. The bridge carries the selection as exact scoped MethodDef keys
    // (@ClrAwaitBridge.protocol); bir2cir binds those declarations and searches nothing.
    private readonly record struct AwaitChainSelection(AwaitChain Chain, KType? Result, TypeNode? Completion);

    private void AddMemberAwaitBridges(
        TypeDefinitionHandle ownerHandle,
        TypeDefinition owner,
        Class declaration,
        NameTable names,
        SignatureDecoder signatures,
        GenericContext ownerContext)
    {
        // A member GetAwaiter is the awaitable's own declaration. An inherited one reaches Kotlin as the base
        // declaration's bridge, whose protocol names that base declaration.
        if (owner.GetMethods().Where(handle => IsAwaitProtocolMember(_md, handle, "GetAwaiter", 0)).ToArray()
            is not [var methodHandle])
            return;
        var signature = _md.GetMethodDefinition(methodHandle)
            .DecodeProjectedSignature(signatures, ownerContext with { Method = methodHandle });
        var awaitable = new ResolvedTypeDefinition(_md, ownerHandle, _definitionPath);
        if (!TrySelectAwaitChain(new(awaitable), methodHandle, signature.ReturnType, names, signatures, out var direct))
            return;
        AddAwaitBridges(declaration.Function, receiver: null, typeParameters: null, direct, awaitable, names, signatures);
    }

    private void AddAwaitBridges(
        Google.Protobuf.Collections.RepeatedField<Function> declarations,
        KType? receiver,
        IEnumerable<TypeParameter>? typeParameters,
        AwaitChainSelection direct,
        ResolvedTypeDefinition? awaitable,
        NameTable names,
        SignatureDecoder signatures,
        TypeNode[]? awaitableArguments = null,
        MethodDefinitionHandle sourceMethod = default)
    {
        var result = direct.Result ?? throw new InvalidOperationException("an await bridge has no projected result");
        AddAwaitBridge(declarations, receiver, result, typeParameters, captureContext: false,
            new AwaitProtocol(direct.Chain, null, null), names, signatures);
        // This assembly owns the awaitable's ConfigureAwait declaration; the configured awaitable it returns and that
        // type's GetAwaiter provider are resolved exactly through the reference catalog. Without a complete configured
        // chain there is no capture-control overload, so the frontend rejects `await(captureContext = …)`.
        if (awaitable is not null && direct.Completion is { } directCompletion &&
            TrySelectConfiguredChain(awaitable, awaitableArguments, sourceMethod, directCompletion, names, signatures,
                out var configureAwait, out var configured))
            AddAwaitBridge(declarations, receiver, result, typeParameters, captureContext: true,
                new AwaitProtocol(direct.Chain, configureAwait, configured), names, signatures);
    }

    // `owner` declares `getAwaiter` (the awaitable for a member, the static class for an extension). Its exact return
    // type is the awaiter whose protocol members complete the chain. `awaiterType` is the projected return, used only
    // to express the result in the bridge's frame; both chains retain their physical completion type.
    private bool TrySelectAwaitChain(
        ResolvedTypeApplication owner,
        MethodDefinitionHandle getAwaiter,
        KType? awaiterType,
        NameTable names,
        SignatureDecoder signatures,
        out AwaitChainSelection selection,
        TypeNode[]? ownerArguments = null,
        TypeNode[]? methodArguments = null)
    {
        selection = default;
        if (_publicTypeCatalog.ResolveExactMethodReturn(owner, getAwaiter)?.Definition is not { } awaiter)
            return false;
        var (reader, handle, path) = awaiter;
        var definition = reader.GetTypeDefinition(handle);
        var awaiterSignatures = DecoderFor(reader, names, signatures, path);
        var context = new GenericContext(handle, default, definition.GetGenericParameters()
            .ToDictionary(h => h, h => reader.GetGenericParameter(h).Index));

        var completed = definition.GetProperties()
            .Select(propertyHandle => reader.GetPropertyDefinition(propertyHandle))
            .Where(property => reader.GetString(property.Name) == "IsCompleted")
            .Select(property => property.GetAccessors().Getter)
            .Where(getter => !getter.IsNil && IsAwaitProtocolMember(reader, getter, null, 0) &&
                IsNamed(reader.GetMethodDefinition(getter).DecodeProjectedSignature(
                    awaiterSignatures, context with { Method = getter }).ReturnType, "kotlin.Boolean", names))
            .ToArray();
        var onCompleted = SelectAwaitCompletionSlot(awaiter);
        var results = definition.GetMethods()
            .Where(methodHandle => IsAwaitProtocolMember(reader, methodHandle, "GetResult", 0))
            .ToArray();
        if (completed is not [var isCompleted] || onCompleted is null || results is not [var getResult])
            return false;

        KType? result = null;
        if (awaiterType is not null)
        {
            var method = reader.GetMethodDefinition(getResult);
            var methodContext = context with { Method = getResult };
            var projected = ProjectReturn(
                getResult,
                method,
                method.DecodeProjectedSignature(awaiterSignatures, methodContext).ReturnType,
                names,
                awaiterSignatures,
                methodContext,
                reader);
            result = SubstituteTypeParameters(
                projected, awaiterType.Argument.Select(argument => argument.Type).ToImmutableArray());
        }
        var completion = _publicTypeCatalog.ResolveMethodSignature(owner.Definition.Reader, getAwaiter, ownerArguments, methodArguments)
            ?.ReturnType is TypeNode.Fqn awaiterApplication
            ? _publicTypeCatalog.ResolveMethodSignature(reader, getResult, awaiterApplication.Args)?.ReturnType
            : null;
        selection = new(new AwaitChain(
            AwaitSlotOf(owner.Definition.Reader, getAwaiter),
            AwaitSlotOf(reader, isCompleted),
            onCompleted,
            AwaitSlotOf(reader, getResult)), result, completion);
        return true;
    }

    // Select the CLR interface declaration, not a public method with the
    // same shape on the awaiter. The interface slot selects explicit
    // implementations and preserves the actual receiver's virtual dispatch.
    private AwaitSlot? SelectAwaitCompletionSlot(ResolvedTypeDefinition awaiter)
    {
        var pending = new Queue<ResolvedTypeApplication>();
        var visited = new HashSet<(MetadataReader, TypeDefinitionHandle)>();
        pending.Enqueue(new(awaiter));
        while (pending.TryDequeue(out var current))
        {
            var (reader, handle, _) = current.Definition;
            if (!visited.Add((reader, handle))) continue;
            var row = reader.GetTypeDefinition(handle);
            if (IsCoreInterface(current.Definition, "System.Runtime.CompilerServices", "INotifyCompletion"))
            {
                var declaration = row.GetMethods()
                    .Single(method => IsAwaitProtocolMember(reader, method, "OnCompleted", 1));
                return AwaitSlotOf(reader, declaration);
            }
            foreach (var edge in row.GetInterfaceImplementations())
                Enqueue(reader.GetInterfaceImplementation(edge).Interface);
            Enqueue(row.BaseType);

            void Enqueue(EntityHandle edge)
            {
                if (!edge.IsNil && _publicTypeCatalog.ResolveExactApplication(current, edge) is { } reached)
                    pending.Enqueue(reached);
            }
        }
        return null;
    }

    private bool TrySelectConfiguredChain(
        ResolvedTypeDefinition awaitable,
        TypeNode[]? awaitableArguments,
        MethodDefinitionHandle sourceMethod,
        TypeNode completion,
        NameTable names,
        SignatureDecoder signatures,
        out AwaitSlot configureAwait,
        out AwaitChain configured)
    {
        configureAwait = null!;
        configured = null!;
        var (reader, handle, path) = awaitable;
        var definition = reader.GetTypeDefinition(handle);
        var awaitableSignatures = DecoderFor(reader, names, signatures, path);
        var context = new GenericContext(handle, default, definition.GetGenericParameters()
            .ToDictionary(h => h, h => reader.GetGenericParameter(h).Index));
        if (definition.GetMethods()
                .Where(methodHandle => IsAwaitProtocolMember(reader, methodHandle, "ConfigureAwait", 1) &&
                    IsNamed(reader.GetMethodDefinition(methodHandle).DecodeProjectedSignature(
                        awaitableSignatures, context with { Method = methodHandle }).ParameterTypes[0],
                        "kotlin.Boolean", names))
                .ToArray() is not [var configureHandle] ||
            _publicTypeCatalog.ResolveExactMethodReturn(new(awaitable), configureHandle) is not { } configuredType ||
            _publicTypeCatalog.ResolveMethodSignature(reader, configureHandle, awaitableArguments)?.ReturnType is not TypeNode.Fqn configuredReturn ||
            !TrySelectConfiguredGetAwaiter(configuredType, configuredReturn, awaitable, sourceMethod, names, signatures,
                out var provider, out var getAwaiter, out var ownerArguments, out var methodArguments) ||
            !TrySelectAwaitChain(provider, getAwaiter, null, names, signatures, out var chain, ownerArguments, methodArguments) ||
            chain.Completion != completion)
            return false;
        configureAwait = AwaitSlotOf(reader, configureHandle);
        configured = chain.Chain with {
            GetAwaiter = chain.Chain.GetAwaiter with { Owner = chain.Chain.GetAwaiter.Owner with { Args = ownerArguments } },
        };
        return true;
    }

    // The configured awaitable is an awaitable like any other: its nearest declared member GetAwaiter (a declaration
    // hides every inherited one), otherwise an [Extension] GetAwaiter whose receiver is that exact definition. The
    // extension is looked for only where the compiler can name a provider for this compiler-authored hop: the assembly
    // publishing the bridge and the one declaring the configured type. More than one candidate is ambiguous.
    private bool TrySelectConfiguredGetAwaiter(
        ResolvedTypeApplication configured,
        TypeNode.Fqn configuredReturn,
        ResolvedTypeDefinition awaitable,
        MethodDefinitionHandle sourceMethod,
        NameTable names,
        SignatureDecoder signatures,
        out ResolvedTypeApplication provider,
        out MethodDefinitionHandle getAwaiter,
        out TypeNode[]? ownerArguments,
        out TypeNode[]? methodArguments)
    {
        provider = null!;
        getAwaiter = default;
        ownerArguments = methodArguments = null;
        if ((configured.Definition.Reader.GetTypeDefinition(configured.Definition.Handle).Attributes & TypeAttributes.Interface) != 0)
        {
            // The interface expression names a constructed receiver. Find
            // visible declarations on its exact interface applications,
            // eliminating occurrences hidden by a more derived application.
            var candidates = ConfiguredInterfaceApplications(configured, configuredReturn)
                .SelectMany(item => item.Application.Definition.Reader.GetTypeDefinition(item.Application.Definition.Handle).GetMethods()
                    .Where(method => IsAwaitProtocolMember(item.Application.Definition.Reader, method, "GetAwaiter", 0))
                    .Select(method => (item.Application, item.Owner, Method: method)))
                .ToArray();
            if (candidates.Length != 0)
            {
                var visible = candidates.Where(candidate => !candidates.Any(other => other.Owner != candidate.Owner &&
                    ConfiguredInterfaceApplications(other.Application, other.Owner).Skip(1)
                        .Any(parent => parent.Owner == candidate.Owner))).ToArray();
                if (visible is not [var selected]) return false;
                (provider, getAwaiter, ownerArguments) = (selected.Application, selected.Method, selected.Owner.Args);
                return true;
            }
        }
        var visited = new HashSet<(string?, TypeDefinitionHandle)>();
        TypeNode.Fqn? levelApplication = configuredReturn;
        for (ResolvedTypeApplication? level = configured; level is not null;)
        {
            var (reader, handle, path) = level.Definition;
            if (!visited.Add((path, handle))) return false;
            var definition = reader.GetTypeDefinition(handle);
            var members = definition.GetMethods()
                .Where(methodHandle => IsAwaitProtocolMember(reader, methodHandle, "GetAwaiter", 0))
                .ToArray();
            if (members.Length > 1) return false;
            if (members is [var member])
            {
                if (levelApplication == null) return false;
                (provider, getAwaiter) = (level, member);
                ownerArguments = levelApplication.Args;
                return true;
            }
            levelApplication = levelApplication == null || definition.BaseType.IsNil ? null :
                _publicTypeCatalog.ResolveTypeSignature(reader, definition.BaseType, levelApplication.Args) as TypeNode.Fqn;
            level = definition.BaseType.IsNil ? null : _publicTypeCatalog.ResolveExactApplication(level, definition.BaseType);
        }

        var target = configured.Definition;
        var scopes = new List<(MetadataReader Reader, string? Path)> { (_md, _definitionPath) };
        if (!SameDefinitionPath(target.DefinitionPath, _definitionPath))
            scopes.Add((target.Reader, target.DefinitionPath));
        var extensions = new List<(ResolvedTypeApplication Owner, MethodDefinitionHandle Method, TypeNode[] Arguments)>();
        foreach (var (reader, scopePath) in scopes)
        {
            var attributes = DecoderFor(reader, names, signatures, scopePath).Attributes;
            foreach (var typeHandle in reader.TypeDefinitions)
            {
                var type = reader.GetTypeDefinition(typeHandle);
                if ((type.Attributes & (TypeAttributes.Abstract | TypeAttributes.Sealed)) !=
                        (TypeAttributes.Abstract | TypeAttributes.Sealed) ||
                    type.GetGenericParameters().Count != 0 ||
                    !PublicTypeCatalog.HasProjectedVisibility(reader, typeHandle))
                    continue;
                var owner = new ResolvedTypeApplication(new(reader, typeHandle, scopePath));
                foreach (var methodHandle in type.GetMethods())
                {
                    var method = reader.GetMethodDefinition(methodHandle);
                    if (reader.GetString(method.Name) != "GetAwaiter" ||
                        (method.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public ||
                        (method.Attributes & MethodAttributes.Static) == 0 ||
                        ParameterCount(reader, methodHandle) != 1 ||
                        !attributes.Has(methodHandle, "System.Runtime.CompilerServices.ExtensionAttribute",
                            requireTrust: false) ||
                        _publicTypeCatalog.ResolveMethodSignature(reader, methodHandle) is not { } signature ||
                        !MatchesConfiguredReceiver(configuredReturn, signature, out var arguments) ||
                        !_publicTypeCatalog.ProvesMethodApplication(reader, methodHandle, arguments, awaitable, sourceMethod))
                        continue;
                    extensions.Add((owner, methodHandle, arguments));
                }
            }
        }
        if (extensions is not [var (extensionOwner, extension, extensionArguments)]) return false;
        (provider, getAwaiter, methodArguments) = (extensionOwner, extension, extensionArguments);
        return true;
    }

    private IEnumerable<(ResolvedTypeApplication Application, TypeNode.Fqn Owner)> ConfiguredInterfaceApplications(
        ResolvedTypeApplication root, TypeNode.Fqn application)
    {
        var pending = new Queue<(ResolvedTypeApplication Application, TypeNode.Fqn Owner)>();
        var seen = new HashSet<TypeNode.Fqn>();
        pending.Enqueue((root, application));
        while (pending.TryDequeue(out var current))
        {
            if (!seen.Add(current.Owner)) continue;
            yield return current;
            var (reader, handle, _) = current.Application.Definition;
            foreach (var row in reader.GetTypeDefinition(handle).GetInterfaceImplementations())
            {
                var edge = reader.GetInterfaceImplementation(row).Interface;
                if (_publicTypeCatalog.ResolveExactApplication(current.Application, edge) is { } reached &&
                    _publicTypeCatalog.ResolveTypeSignature(reader, edge, current.Owner.Args) is TypeNode.Fqn owner)
                    pending.Enqueue((reached, owner));
            }
        }
    }

    static bool MatchesConfiguredReceiver(TypeNode.Fqn configured, MethodSignature<TypeNode> declaration, out TypeNode[] arguments)
    {
        arguments = [];
        if (declaration.ParameterTypes[0] is not TypeNode.Fqn expected ||
            (expected with { Args = null }) != (configured with { Args = null })) return false;
        var pattern = expected.Args ?? [];
        var actual = configured.Args ?? [];
        if (pattern.Length != actual.Length) return false;
        // Lowering closes the extension's parameters from direct receiver slots. A fixed or repeated
        // occurrence must agree with that application before this MethodDef is an eligible candidate.
        var inferred = new TypeNode?[declaration.GenericParameterCount];
        for (var i = 0; i < pattern.Length; i++)
            if (pattern[i] is TypeNode.Tv { Scope: "method" } variable)
            {
                if (inferred[variable.I] is { } known && known != actual[i]) return false;
                inferred[variable.I] = actual[i];
            }
        if (inferred.Any(type => type is null) || !pattern.Select((type, i) => Matches(type, actual[i])).All(value => value))
            return false;
        arguments = inferred.Select(type => type!).ToArray();
        return true;

        bool Matches(TypeNode template, TypeNode application) => (template, application) switch
        {
            (TypeNode.Tv { Scope: "method" } parameter, _) => inferred[parameter.I] == application,
            (TypeNode.Fqn left, TypeNode.Fqn right) when left.Args is { } args && right.Args is { } values =>
                (left with { Args = null }) == (right with { Args = null }) && args.Length == values.Length &&
                args.Select((arg, i) => Matches(arg, values[i])).All(value => value),
            (TypeNode.Array left, TypeNode.Array right) =>
                left.Rank == right.Rank && left.SzArray == right.SzArray && Matches(left.Elem, right.Elem),
            _ => template == application,
        };
    }

    private static bool SameDefinitionPath(string? left, string? right) =>
        left is not null && right is not null && string.Equals(left, right, StringComparison.Ordinal);

    // The projected await bridge is public; its generated state machine cannot call a protected member.
    private static bool IsAwaitProtocolMember(
        MetadataReader reader, MethodDefinitionHandle handle, string? name, int parameters)
    {
        var method = reader.GetMethodDefinition(handle);
        return (name is null || reader.GetString(method.Name) == name) &&
            (method.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public &&
            (method.Attributes & MethodAttributes.Static) == 0 &&
            method.GetGenericParameters().Count == 0 &&
            ParameterCount(reader, handle) == parameters;
    }

    private static int ParameterCount(MetadataReader reader, MethodDefinitionHandle handle)
    {
        var blob = reader.GetBlobReader(reader.GetMethodDefinition(handle).Signature);
        if (blob.ReadSignatureHeader().IsGeneric) blob.ReadCompressedInteger();
        return blob.ReadCompressedInteger();
    }

    private static AwaitSlot AwaitSlotOf(MetadataReader reader, MethodDefinitionHandle method)
    {
        // A TypeNode scope is the defining assembly's simple name, as every other scoped owner in BIR carries it.
        var (scope, name) = NativeSignatureReader.NominalLeaf(reader, reader.GetMethodDefinition(method).GetDeclaringType());
        return new AwaitSlot(new TypeNode.Fqn(name) { Assembly = new System.Reflection.AssemblyName(scope).Name },
            RawSignatureTypeProvider.MethodKey(reader, method));
    }

    private static KType SubstituteTypeParameters(
        KType source,
        Google.Protobuf.Collections.RepeatedField<KType.Types.Argument> arguments)
    {
        if (source.HasTypeParameter &&
            source.TypeParameter >= 0 &&
            source.TypeParameter < arguments.Count &&
            arguments[source.TypeParameter].Type is { } replacement)
            return replacement.Clone();
        var result = source.Clone();
        for (var i = 0; i < result.Argument.Count; i++)
            if (result.Argument[i].Type is { } argument)
                result.Argument[i].Type = SubstituteTypeParameters(argument, arguments);
        if (result.FlexibleUpperBound is { } upper)
            result.FlexibleUpperBound = SubstituteTypeParameters(upper, arguments);
        return result;
    }

    private static bool IsNamed(KType type, string name, NameTable names) =>
        type.HasClassName && names.ClassName(type.ClassName) == name;

    private static void AddAwaitBridge(
        Google.Protobuf.Collections.RepeatedField<Function> declarations,
        KType? receiver,
        KType resultType,
        IEnumerable<TypeParameter>? typeParameters,
        bool captureContext,
        AwaitProtocol protocol,
        NameTable names,
        SignatureDecoder signatures)
    {
        var function = new Function
        {
            Name = names.String("await"),
            Flags = Flags.Callable(
                MethodAttributes.Public,
                modality: 0,
                kotlinFlags: 4),
            ReturnType = resultType.Clone(),
            ReceiverType = receiver is null ? null : signatures.AsNonNull(receiver),
        };
        if (typeParameters is not null)
            function.TypeParameter.Add(typeParameters.Select(x => x.Clone()));
        if (captureContext)
            function.ValueParameter.Add(new ValueParameter
            {
                Name = names.String("captureContext"),
                Type = signatures.NamedType("kotlin.Boolean"),
            });
        var bridge = new Annotation { Id = names.Class("kotlin.clr.ClrAwaitBridge") };
        AddStringAnnotationArgument(bridge, names, "protocol", protocol.Encode());
        function.FunctionAnnotation.Add(bridge);
        function.Flags |= 1;
        declarations.Add(function);
    }

    // Selecting members for the Kotlin iteration view is part of import.
    // The executable lowerer consumes those declarations without selecting
    // a different CLR enumeration protocol from the receiver's type.
    private void AddEnumerableIterator(
        TypeDefinitionHandle handle,
        TypeDefinition def,
        Class result,
        NameTable names,
        SignatureDecoder signatures,
        ResolvedTypeDefinition? rawEnumerable)
    {
        if (result.Function.Any(f => names.StringValue(f.Name) == "iterator" &&
                f.ValueParameter.Count == 0 && f.TypeParameter.Count == 0 && f.ReceiverType == null))
            return;
        var self = new KType { ClassName = ClassName(handle, names) };
        foreach (var parameter in def.GetGenericParameters())
            self.Argument.Add(new KType.Types.Argument
            {
                Projection = KType.Types.Argument.Types.Projection.Inv,
                Type = new KType
                {
                    TypeParameter = _md.GetGenericParameter(parameter).Index,
                },
            });
        var application = new ResolvedTypeApplication(new(_md, handle, _definitionPath));
        var openArguments = def.GetGenericParameters()
            .Select(h => (TypeNode)new TypeNode.Tv("type", _md.GetGenericParameter(h).Index)).ToArray();
        var nativeOwner = IteratorOwner(application.Definition, openArguments);
        if (!TryEnumerableElement(
                self,
                application,
                nativeOwner,
                names,
                signatures,
                [],
                out var element, out var selection, scanExternal: false,
                allowRawCore: IsCoreInterface(application.Definition, "System.Collections", "IEnumerable")) &&
            (rawEnumerable == null || !IsInOwnerCoreLibrary(handle, rawEnumerable) ||
             !(TryInheritedEnumerableElement() || TryEnumerableElement(signatures.NamedType("System.Collections.IEnumerable"),
                new(rawEnumerable), IteratorOwner(rawEnumerable, null), names, signatures, [],
                out element, out selection, scanExternal: true, allowRawCore: true))))
            return;

        bool TryInheritedEnumerableElement()
        {
            if (def.BaseType.IsNil || _publicTypeCatalog.ResolveExactApplication(application, def.BaseType) is not { } parent)
                return false;
            var context = new GenericContext(handle, default, def.GetGenericParameters().ToDictionary(h => h, h => _md.GetGenericParameter(h).Index));
            var baseType = signatures.DecodeEntity(def.BaseType, context, platform: false);
            return TryEnumerableElement(baseType, parent,
                IteratorEdge(_md, def.BaseType, parent.Definition, nativeOwner), names, signatures, [],
                out element, out selection, scanExternal: true);
        }

        var iterator = signatures.NamedType("kotlin.collections.Iterator");
        iterator.Argument.Add(new KType.Types.Argument
        {
            Projection = KType.Types.Argument.Types.Projection.Inv,
            Type = element,
        });
        var function = new Function
        {
            Name = names.String("iterator"),
            Flags = Flags.Callable(
                MethodAttributes.Public |
                    ((def.Attributes & TypeAttributes.Interface) != 0
                        ? MethodAttributes.Abstract
                        : 0),
                modality: (def.Attributes & TypeAttributes.Interface) != 0
                    ? 2
                    : (def.Attributes & TypeAttributes.Sealed) == 0 ? 1 : 0,
                kotlinFlags: 2),
            ReturnType = iterator,
        };
        if (selection is not null)
        {
            var binding = ExternalMethodBinding(function, names, handle);
            AddStringAnnotationArgument(binding, names, "memberOwner", TypeNode.ToJson(selection.Factory.Owner));
            AddStringAnnotationArgument(binding, names, "memberName", selection.Factory.Member);
            AddStringAnnotationArgument(binding, names, "iteratorProtocol", selection.Encode());
        }
        result.Function.Add(function);
    }

    private static TypeNode.Fqn IteratorNominal(string scope, string name) => new(name) { Assembly = scope };

    private static TypeNode IteratorSignatureValue(TypeNode type)
    {
        while (type is TypeNode.Mod modifier) type = modifier.Of;
        return type;
    }

    private static TypeNode.Fqn IteratorOwner(ResolvedTypeDefinition definition, TypeNode[]? arguments)
    {
        var (scope, name) = NativeSignatureReader.NominalLeaf(definition.Reader, definition.Handle);
        return IteratorNominal(scope, name) with { Args = arguments is { Length: > 0 } ? arguments : null };
    }

    private static TypeNode.Fqn IteratorEdge(MetadataReader reader, EntityHandle edge,
        ResolvedTypeDefinition target, TypeNode.Fqn owner) =>
        IteratorOwner(target, ((TypeNode.Fqn)NativeSignatureReader.Type(reader, edge, owner.Args, IteratorNominal)).Args);

    private static NativeIteratorSlot IteratorSlot(MetadataReader reader, TypeNode.Fqn owner, MethodDefinitionHandle handle) =>
        new(owner, reader.GetString(reader.GetMethodDefinition(handle).Name), RawSignatureTypeProvider.MethodKey(reader, handle));

    private bool IsCoreLibraryDefinition(ResolvedTypeDefinition selected) =>
        selected.DefinitionPath is { } path &&
        _publicTypeCatalog.ResolveScopedDefinition(AssemblySimpleName(selected.Reader), "System.Object") is { } core &&
        core.DefinitionPath == path && PublicTypeCatalog.IsHierarchyRoot(core);

    // A pseudo-custom attribute projected from ImplMap metadata names well-known platform declarations.
    private int WellKnownClass(NameTable names, string name)
    {
        var definition = _publicTypeCatalog.ResolvePlatformInteropType(_md, name);
        var (package, nested) = SignatureDecoderSeeds.DefinitionKotlinPath(definition.Reader, _arityNames, definition.Handle);
        return names.Class(package, nested, SignatureDecoderSeeds.ClassifierAssembly(definition.Reader));
    }

    private bool IsCoreInterface(ResolvedTypeDefinition selected, string ns, string name)
    {
        var row = selected.Reader.GetTypeDefinition(selected.Handle);
        return (row.Attributes & TypeAttributes.Interface) != 0 &&
            selected.Reader.GetString(row.Namespace) == ns &&
            selected.Reader.GetString(row.Name) == name &&
            IsCoreLibraryDefinition(selected);
    }

    private bool TryEnumerableElement(
        KType enumerableType,
        ResolvedTypeApplication protocol,
        TypeNode.Fqn nativeOwner,
        NameTable names,
        SignatureDecoder signatures,
        HashSet<(MetadataReader, TypeDefinitionHandle)> visited,
        out KType elementType,
        out NativeIteratorProtocol? selection,
        bool scanExternal,
        bool allowRawCore = false)
    {
        elementType = null!;
        selection = null;
        // The core interfaces, including a face reached through another
        // assembly, also choose actual factory and cursor declarations.
        // Do not publish a bare iterator member that a later pass must
        // interpret using the receiver's CLR interfaces.
        var genericFace = IsCoreInterface(protocol.Definition, "System.Collections.Generic", "IEnumerable`1");
        var rawFace = IsCoreInterface(protocol.Definition, "System.Collections", "IEnumerable");
        // The raw core face is either the type being projected or the last
        // fallback, never a competing inherited candidate. InterfaceImpl order
        // must not hide a typed or structural iterator behind it.
        if (rawFace && !allowRawCore) return false;
        var coreFace = genericFace || rawFace;
        var (reader, handle, path) = protocol.Definition;
        if ((!scanExternal && !coreFace && path != _definitionPath) || !visited.Add((reader, handle)))
            return false;
        if (!ReferenceEquals(reader, _md)) signatures = DecoderFor(reader, names, signatures, path);
        var definition = reader.GetTypeDefinition(handle);
        var ids = definition.GetGenericParameters()
            .ToDictionary(h => h, h => reader.GetGenericParameter(h).Index);
        var context = new GenericContext(handle, default, ids);

        foreach (var methodHandle in definition.GetMethods())
        {
            var method = reader.GetMethodDefinition(methodHandle);
            if (reader.GetString(method.Name) != "GetEnumerator" ||
                (method.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public ||
                (method.Attributes & MethodAttributes.Static) != 0 ||
                method.GetGenericParameters().Count != 0)
                continue;
            var signature = method.DecodeProjectedSignature(
                signatures, context with { Method = methodHandle });
            if (signature.ParameterTypes.Length != 0) continue;
            var concreteEnumerator = SubstituteTypeParameters(
                signature.ReturnType, enumerableType.Argument);
            if (_publicTypeCatalog.ResolveExactMethodReturn(protocol, methodHandle) is not { } resolved)
                continue;
            var nativeReturn = NativeSignatureReader.Declaration(reader, methodHandle, nativeOwner.Args, IteratorNominal).ReturnType;
            if (IteratorSignatureValue(nativeReturn) is not TypeNode.Fqn cursor) continue;
            var nativeCursor = IteratorOwner(resolved.Definition, cursor.Args);
            if (!TryEnumeratorElement(concreteEnumerator, resolved, nativeCursor, names, signatures,
                out elementType, out var move, out var current, scanExternal || coreFace))
                continue;
            if (genericFace && enumerableType.Argument is [{ Type: { } protocolElement }])
                elementType = protocolElement.Clone();
            selection = new NativeIteratorProtocol(IteratorSlot(reader, nativeOwner, methodHandle), move, current);
            return true;
        }

        IEnumerable<EntityHandle> supers = definition.GetInterfaceImplementations()
            .Select(h => reader.GetInterfaceImplementation(h).Interface);
        if (!definition.BaseType.IsNil)
            supers = scanExternal ? supers.Prepend(definition.BaseType) : supers.Append(definition.BaseType);
        foreach (var superHandle in supers)
        {
            var super = signatures.DecodeEntity(superHandle, context, platform: false);
            super = SubstituteTypeParameters(super, enumerableType.Argument);
            if (_publicTypeCatalog.ResolveExactApplication(protocol, superHandle) is { } resolved &&
                TryEnumerableElement(super, resolved, IteratorEdge(reader, superHandle, resolved.Definition, nativeOwner),
                    names, signatures, visited, out elementType, out selection, scanExternal))
                return true;
        }
        visited.Remove((reader, handle));
        return false;
    }

    private bool TryEnumeratorElement(
        KType enumeratorType,
        ResolvedTypeApplication protocol,
        TypeNode.Fqn nativeOwner,
        NameTable names,
        SignatureDecoder signatures,
        out KType elementType,
        out NativeIteratorSlot move,
        out NativeIteratorSlot current,
        bool scanExternal)
    {
        elementType = null!;
        move = null!;
        current = null!;
        var genericInterface =
            IsCoreInterface(protocol.Definition, "System.Collections.Generic", "IEnumerator`1");
        var (reader, handle, path) = protocol.Definition;
        if (!scanExternal && path != _definitionPath && !genericInterface) return false;
        if (!ReferenceEquals(reader, _md)) signatures = DecoderFor(reader, names, signatures, path);
        var definition = reader.GetTypeDefinition(handle);
        var ids = definition.GetGenericParameters()
            .ToDictionary(h => h, h => reader.GetGenericParameter(h).Index);
        var context = new GenericContext(handle, default, ids);
        var moveReader = reader;
        var moveOwner = nativeOwner;
        var moveApplication = protocol;
        var moves = definition.GetMethods();
        if (genericInterface)
        {
            // IEnumerator<T> declares Current, while IEnumerator declares MoveNext.
            // Preserve the actual inherited interface slot.
            var baseEnumerator = definition.GetInterfaceImplementations()
                .Select(row => reader.GetInterfaceImplementation(row).Interface)
                .Select(edge => _publicTypeCatalog.ResolveExactApplication(protocol, edge))
                .SingleOrDefault(target => target != null &&
                    IsCoreInterface(target.Definition, "System.Collections", "IEnumerator"));
            if (baseEnumerator is null) return false;
            moveApplication = baseEnumerator;
            moveReader = baseEnumerator.Definition.Reader;
            moveOwner = IteratorOwner(baseEnumerator.Definition, null);
            moves = moveReader.GetTypeDefinition(baseEnumerator.Definition.Handle).GetMethods();
        }
        var moveHandle = moves.FirstOrDefault(methodHandle =>
        {
            var method = moveReader.GetMethodDefinition(methodHandle);
            if (moveReader.GetString(method.Name) != "MoveNext" ||
                (method.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public ||
                (method.Attributes & MethodAttributes.Static) != 0 ||
                method.GetGenericParameters().Count != 0)
                return false;
            var signature = NativeSignatureReader.Declaration(moveReader, methodHandle, nominal: IteratorNominal);
            if (signature.ParameterTypes.Length != 0 ||
                IteratorSignatureValue(signature.ReturnType) is not TypeNode.Fqn { Name: "System.Boolean", Args: null } boolean)
                return false;
            // Primitive Boolean carries no scope. A nominal spelling must
            // resolve to the actual core type, not a same-named declaration.
            return boolean.Assembly is null ||
                _publicTypeCatalog.ResolveExactMethodReturn(moveApplication, methodHandle) is { } resolved &&
                IsCoreLibraryDefinition(resolved.Definition);
        });
        if (moveHandle.IsNil) return false;

        foreach (var propertyHandle in definition.GetProperties())
        {
            var property = reader.GetPropertyDefinition(propertyHandle);
            if (reader.GetString(property.Name) != "Current") continue;
            var getterHandle = property.GetAccessors().Getter;
            if (getterHandle.IsNil) continue;
            var getter = reader.GetMethodDefinition(getterHandle);
            if ((getter.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public ||
                (getter.Attributes & MethodAttributes.Static) != 0)
                continue;
            var getterContext = context with { Method = getterHandle };
            var signature = property.DecodeProjectedSignature(signatures, getterContext);
            if (signature.ParameterTypes.Length != 0) continue;
            var projected = ProjectReturn(
                getterHandle,
                getter,
                signature.ReturnType,
                names,
                signatures,
                getterContext,
                reader);
            elementType = SubstituteTypeParameters(
                projected, enumeratorType.Argument);
            move = IteratorSlot(moveReader, moveOwner, moveHandle);
            current = IteratorSlot(reader, nativeOwner, getterHandle);
            return true;
        }
        return false;
    }

    // A foreign CLR overload family can differ in Kotlin ONLY because NRT annotations become real Kotlin
    // nullability. C# erases those annotations while ranking overloads, so
    //
    //   M(string? value)                         (N: fixed arity)
    //   M(string format, params object?[] args)  (V: expanded form)
    //
    // picks N in C# but V in Kotlin: String is strictly more specific than String?, before Kotlin reaches its
    // non-vararg tiebreak. Preserve BOTH real declarations and add a metadata-only, narrowed VIEW of N with V's
    // fixed-prefix Kotlin types. Stock Kotlin resolution then sees equally-specific String parameters and chooses the
    // fixed-arity view. The original nullable view is marked with Kotlin's standard low-priority annotation: it is
    // still the only applicable declaration for a nullable actual, while removing a three-way ambiguity for generic
    // T?/T families when the non-null view applies. The view still names N physically: NRT is absent from the CLR
    // signature, and the raw physical prefix equality below proves there is no Object-vs-String or
    // collapsed-delegate-type substitution hiding here.
    //
    // This is intentionally a CLOSED outer-nullability rule. It never widens a parameter, never looks through nested
    // variance/platform types, and never applies to a DotKt assembly (whose original Kotlin overload semantics must
    // round-trip unchanged). See #367.
    private void AddNrtParamsOverloadBridges(
        IReadOnlyList<ProjectedFunction> methods,
        Google.Protobuf.Collections.RepeatedField<Function> declarations,
        NameTable names)
    {
        var existing = declarations.Select(FunctionSurfaceKey).ToHashSet(StringComparer.Ordinal);
        foreach (var family in methods.GroupBy(x =>
        {
            var method = _md.GetMethodDefinition(x.Handle);
            return (
                Name: _md.GetString(method.Name),
                Static: (method.Attributes & MethodAttributes.Static) != 0,
                GenericArity: method.GetGenericParameters().Count);
        }))
        {
            var variadics = family.Where(x => IsParamsFunction(x.Declaration)).ToList();
            var fixedArity = family.Where(x => x.Declaration.ValueParameter.All(p => p.VarargElementType is null)).ToList();
            foreach (var variadic in variadics)
                foreach (var fixedMethod in fixedArity)
                {
                    if (!PhysicalPrefixMatches(fixedMethod.PhysicalParameters, variadic.PhysicalParameters)) continue;
                    var fixedTypes = FunctionParameterTypes(fixedMethod.Declaration);
                    var variadicTypes = FunctionParameterTypes(variadic.Declaration);
                    if (fixedTypes.Count != variadicTypes.Count - 1 ||
                        !IsStrictOuterNullabilityNarrowing(fixedTypes, variadicTypes))
                        continue;

                    var bridge = fixedMethod.Declaration.Clone();
                    ReplaceFunctionParameterTypes(bridge, variadicTypes.Take(fixedTypes.Count));
                    var key = FunctionSurfaceKey(bridge);
                    if (!existing.Add(key)) continue;
                    declarations.Add(bridge);
                    AddLowPriorityAnnotation(fixedMethod.Declaration.FunctionAnnotation, names);
                }
        }
    }

    private static void AddNrtParamsOverloadBridges(
        IReadOnlyList<ProjectedConstructor> constructors,
        Google.Protobuf.Collections.RepeatedField<Constructor> declarations,
        NameTable names, bool isAnnotation)
    {
        var existing = declarations.Select(ConstructorSurfaceKey).ToHashSet(StringComparer.Ordinal);
        var variadics = constructors.Where(x => IsParamsConstructor(x.Declaration)).ToList();
        var fixedArity = constructors.Where(x => x.Declaration.ValueParameter.All(p => p.VarargElementType is null)).ToList();
        foreach (var variadic in variadics)
            foreach (var fixedConstructor in fixedArity)
            {
                if (!PhysicalPrefixMatches(fixedConstructor.PhysicalParameters, variadic.PhysicalParameters)) continue;
                var fixedTypes = fixedConstructor.Declaration.ValueParameter.Select(p => p.Type).ToList();
                var variadicTypes = variadic.Declaration.ValueParameter.Select(p => p.Type).ToList();
                if (fixedTypes.Count != variadicTypes.Count - 1 ||
                    !IsStrictOuterNullabilityNarrowing(fixedTypes, variadicTypes))
                    continue;

                var bridge = fixedConstructor.Declaration.Clone();
                if (isAnnotation) bridge.Flags |= 1 << 4; // Only the declared annotation view is primary.
                for (var i = 0; i < fixedTypes.Count; i++)
                    bridge.ValueParameter[i].Type = variadicTypes[i].Clone();
                var key = ConstructorSurfaceKey(bridge);
                if (!existing.Add(key)) continue;
                declarations.Add(bridge);
                AddLowPriorityAnnotation(fixedConstructor.Declaration.ConstructorAnnotation, names);
            }
    }

    private static void AddLowPriorityAnnotation(
        Google.Protobuf.Collections.RepeatedField<Annotation> annotations,
        NameTable names)
    {
        var id = names.Class("kotlin.internal.LowPriorityInOverloadResolution", MetadataAttributes.StdlibClassifierAssembly);
        if (!annotations.Any(a => a.Id == id)) annotations.Add(new Annotation { Id = id });
    }

    private static void ApplySourceFunctionPriority(Function function, int kotlinFlags, NameTable names)
    {
        if ((kotlinFlags & (int)MemberFlags.LowPriority) == 0) return;
        AddLowPriorityAnnotation(function.FunctionAnnotation, names);
        function.Flags |= 1; // Standard Kotlin HAS_ANNOTATIONS, not another protobuf function flag.
    }

    private ImmutableArray<string> PhysicalParameterKeys(MethodDefinition method, GenericContext context) =>
        method.DecodeProjectedSignature(RawSignatureTypeProvider.Instance, context).ParameterTypes;

    private static bool PhysicalPrefixMatches(
        ImmutableArray<string> fixedParameters,
        ImmutableArray<string> variadicParameters) =>
        fixedParameters.Length == variadicParameters.Length - 1 &&
        fixedParameters.SequenceEqual(variadicParameters.Take(fixedParameters.Length), StringComparer.Ordinal);

    private static bool IsParamsFunction(Function function) =>
        function.ValueParameter.Count > 0 &&
        function.ValueParameter[^1].VarargElementType is not null &&
        function.ValueParameter.Take(function.ValueParameter.Count - 1).All(p => p.VarargElementType is null);

    private static bool IsParamsConstructor(Constructor constructor) =>
        constructor.ValueParameter.Count > 0 &&
        constructor.ValueParameter[^1].VarargElementType is not null &&
        constructor.ValueParameter.Take(constructor.ValueParameter.Count - 1).All(p => p.VarargElementType is null);

    private static List<KType> FunctionParameterTypes(Function function)
    {
        var result = new List<KType>();
        if (function.ReceiverType is { } receiver) result.Add(receiver);
        result.AddRange(function.ContextParameter.Select(p => p.Type));
        result.AddRange(function.ValueParameter.Select(p => p.Type));
        return result;
    }

    private static void ReplaceFunctionParameterTypes(Function function, IEnumerable<KType> replacements)
    {
        using var replacement = replacements.GetEnumerator();
        KType Next()
        {
            if (!replacement.MoveNext()) throw new InvalidOperationException("NRT params bridge type-vector mismatch");
            return replacement.Current.Clone();
        }
        if (function.ReceiverType is not null) function.ReceiverType = Next();
        foreach (var parameter in function.ContextParameter) parameter.Type = Next();
        foreach (var parameter in function.ValueParameter) parameter.Type = Next();
        if (replacement.MoveNext()) throw new InvalidOperationException("NRT params bridge type-vector mismatch");
    }

    private static bool IsStrictOuterNullabilityNarrowing(
        IReadOnlyList<KType> wider,
        IReadOnlyList<KType> narrower)
    {
        if (wider.Count > narrower.Count) return false;
        var strict = false;
        for (var i = 0; i < wider.Count; i++)
        {
            if (wider[i].Equals(narrower[i])) continue;
            if (!IsOuterNullabilityNarrowing(wider[i], narrower[i])) return false;
            strict = true;
        }
        return strict;
    }

    private static bool IsOuterNullabilityNarrowing(KType wider, KType narrower)
    {
        // A flexible/platform T! is already considered at both bounds by Kotlin. Replacing an explicit T? with one,
        // or treating its upper bound as a strict NRT contract, would lose information rather than repair an inversion.
        if (!wider.Nullable || narrower.Nullable ||
            wider.FlexibleUpperBound is not null || narrower.FlexibleUpperBound is not null ||
            wider.HasFlexibleTypeCapabilitiesId || narrower.HasFlexibleTypeCapabilitiesId)
            return false;
        var core = wider.Clone();
        core.Nullable = false;
        return core.Equals(narrower);
    }

    private static string FunctionSurfaceKey(Function function) =>
        $"{function.Name}|{function.Flags & (1 << 18)}|{function.TypeParameter.Count}|" +
        string.Join(";", FunctionParameterTypes(function).Select(TypeSurfaceKey));

    private static string ConstructorSurfaceKey(Constructor constructor) =>
        string.Join(";", constructor.ValueParameter.Select(p => TypeSurfaceKey(p.Type)));

    private static string TypeSurfaceKey(KType type) => Convert.ToBase64String(type.ToByteArray());

    // Delegate overload families whose parameter types differ only by
    // function shape are inherently ambiguous for a bare Kotlin lambda.
    // Preserve every overload and express preference with Kotlin's standard
    // annotation.
    private void MarkLowPriorityDelegateOverloads(
        Google.Protobuf.Collections.RepeatedField<Constructor> declarations,
        NameTable names)
    {
        MarkLowPriorityDelegateOverloads(
            declarations,
            _ => "",
            x => x.ValueParameter,
            x => x.ConstructorAnnotation,
            names);
    }

    private void MarkLowPriorityDelegateOverloads(
        Google.Protobuf.Collections.RepeatedField<Function> declarations,
        NameTable names)
    {
        MarkLowPriorityDelegateOverloads(
            declarations,
            x => names.StringValue(x.Name),
            x => x.ValueParameter,
            x => x.FunctionAnnotation,
            names);
    }

    private static void MarkLowPriorityDelegateOverloads<T>(
        IEnumerable<T> declarations,
        Func<T, string> name,
        Func<T, Google.Protobuf.Collections.RepeatedField<ValueParameter>> parameters,
        Func<T, Google.Protobuf.Collections.RepeatedField<Annotation>> annotations,
        NameTable names)
    {
        (bool IsFunction, int Rank) FunctionInfo(KType type)
        {
            if (!type.HasClassName ||
                names.ClassName(type.ClassName) is not string className ||
                !className.StartsWith("kotlin.Function", StringComparison.Ordinal) ||
                type.Argument.Count == 0)
                return (false, 0);
            var arity = Math.Max(0, type.Argument.Count - 1);
            var returnType = type.Argument[^1].Type;
            var returnsUnit = returnType is not null &&
                returnType.HasClassName &&
                names.ClassName(returnType.ClassName) == "kotlin.Unit";
            return (true, arity * 2 + (returnsUnit ? 0 : 1));
        }

        string Shape(T declaration)
        {
            var parts = new List<string>();
            foreach (var parameter in parameters(declaration))
            {
                var info = FunctionInfo(parameter.Type);
                parts.Add(info.IsFunction
                    ? "<function>"
                    : Convert.ToBase64String(parameter.Type.ToByteArray()));
            }
            return name(declaration) + "\0" + string.Join("\0", parts);
        }

        static bool Dominates(int[] preferred, int[] candidate)
        {
            var strict = false;
            for (var i = 0; i < candidate.Length; i++)
            {
                if (preferred[i] > candidate[i]) return false;
                if (preferred[i] < candidate[i]) strict = true;
            }
            return strict;
        }

        foreach (var family in declarations.GroupBy(Shape, StringComparer.Ordinal))
        {
            var members = family.ToList();
            if (members.Count < 2) continue;
            var functionPositions = parameters(members[0])
                .Select((p, i) => (Info: FunctionInfo(p.Type), Index: i))
                .Where(x => x.Info.IsFunction)
                .Select(x => x.Index)
                .ToArray();
            if (functionPositions.Length == 0) continue;
            int[] Ranks(T declaration) => functionPositions
                .Select(i => FunctionInfo(parameters(declaration)[i].Type).Rank)
                .ToArray();
            foreach (var candidate in members)
            {
                var rank = Ranks(candidate);
                if (!members.Any(preferred =>
                    !ReferenceEquals(preferred, candidate) &&
                    Dominates(Ranks(preferred), rank)))
                    continue;
                var annotation = annotations(candidate);
                AddLowPriorityAnnotation(annotation, names);
            }
        }
    }

    private bool IsSelfType(KType type, int ownerName)
    {
        if (!type.HasClassName) return false;
        return type.ClassName == ownerName;
    }

    // Publish the operator's actual static/instance MethodDef through the ordinary
    // function path. Conversion overloads use their separate target-selector
    // projection; publishing them here would lose result-type selection.
    private static bool IsExplicitOperatorMethod(string name, MethodAttributes attributes) =>
        (attributes & MethodAttributes.RTSpecialName) == 0 &&
        (attributes & (MethodAttributes.Static | MethodAttributes.Virtual)) != (MethodAttributes.Static | MethodAttributes.Virtual) &&
        name.StartsWith("op_", StringComparison.Ordinal) && name.Length > 3 &&
        name is not ("op_Implicit" or "op_Explicit" or "op_CheckedExplicit" or "op_CheckedImplicit");

    // Kotlin's ordinary arrays cannot name a CLR general array. Importing it as a
    // vector would publish the wrong overload, even when no vector overload exists.
    private static bool HasOperatorSurface(MethodSignature<SignatureDecoder.SignatureType> signature) =>
        !signature.ReturnType.ErasedArrayShape && !signature.ParameterTypes.Any(parameter => parameter.ErasedArrayShape);

    private static bool IsInheritedOperator(MetadataReader reader, MethodDefinitionHandle handle, SignatureDecoder decoder)
    {
        var declaration = reader.GetMethodDefinition(handle);
        return (declaration.Attributes & MethodAttributes.Static) == 0 &&
            IsExplicitOperatorMethod(reader.GetString(declaration.Name), declaration.Attributes) &&
            HasOperatorSurface(declaration.DecodeSignature(decoder.NativeProjectionProvider, InheritedContext(reader, handle, declaration)));
    }

    private static readonly Dictionary<string, string> OperatorNames = new(StringComparer.Ordinal)
    {
        ["op_Addition"] = "plus",
        ["op_Subtraction"] = "minus",
        ["op_Multiply"] = "times",
        ["op_Division"] = "div",
        ["op_Modulus"] = "rem",
        ["op_UnaryNegation"] = "unaryMinus",
        ["op_UnaryPlus"] = "unaryPlus",
        ["op_Increment"] = "inc",
        ["op_Decrement"] = "dec",
    };

    private static readonly HashSet<string> UnaryOperators = new(StringComparer.Ordinal) {
        "unaryMinus", "unaryPlus", "inc", "dec",
    };

    private void ReadCSharpExtensions(
        TypeDefinitionHandle owner,
        TypeDefinition def,
        Package package,
        NameTable names,
        SignatureDecoder signatures)
    {
        var projectedFunctions = new List<ProjectedFunction>();
        foreach (var methodHandle in def.GetMethods())
        {
            var method = _md.GetMethodDefinition(methodHandle);
            if ((method.Attributes & MethodAttributes.Static) == 0 ||
                !IsPublicOrProtected(method.Attributes) ||
                !_attrs.Has(methodHandle, "System.Runtime.CompilerServices.ExtensionAttribute", requireTrust: false))
                continue;
            var typeParameterIds = new Dictionary<GenericParameterHandle, int>();
            var context = new GenericContext(owner, methodHandle, typeParameterIds);
            var sig = method.DecodeProjectedSignature(signatures, context);
            var function = new Function
            {
                Name = names.String(_md.GetString(method.Name)),
                Flags = Flags.Callable(method.Attributes, CallableModality(method.Attributes)) & ~(1 << 18),
                ReturnType = ProjectReturn(methodHandle, method, sig.ReturnType, names, signatures, context),
                ValueParameter = { Parameters(methodHandle, method, sig.ParameterTypes, names, signatures, context) },
            };
            PromoteContextParameters(method, function);
            ApplySourceFunctionPriority(function,
                _attrs.KotlinMemberFlags(methodHandle), names);
            PromoteReceiver(methodHandle, method, function);
            foreach (var gpHandle in SourceMethodParameters(methodHandle))
            {
                var gp = _md.GetGenericParameter(gpHandle);
                var tp = new TypeParameter
                {
                    Id = 10000 + gp.Index,
                    Name = names.String(_md.GetString(gp.Name)),
                    Variance = TypeParameter.Types.Variance.Inv,
                };
                foreach (var constraint in KotlinNominalConstraints(_md, gp))
                {
                    tp.UpperBound.Add(signatures.DecodeEntity(constraint.Type, context, platform: false));
                }
                function.TypeParameter.Add(tp);
            }
            ExternalMethodBinding(function, names, owner);
            AttachMethodKey(function, names, owner, methodHandle);
            package.Function.Add(function);
            projectedFunctions.Add(new ProjectedFunction(
                methodHandle,
                function,
                PhysicalParameterKeys(method, context)));
            // An extension GetAwaiter is itself the selected provider of its bridge. Its receiver is the exact
            // definition named by the parameter; only an awaitable declared in this assembly offers the
            // capture-control overload, because this assembly owns that type's ConfigureAwait declaration.
            if (_md.GetString(method.Name) == "GetAwaiter" &&
                function.ReceiverType is { } receiver &&
                sig.ParameterTypes.Length == 1)
            {
                var provider = new ResolvedTypeApplication(new(_md, owner, _definitionPath));
                var selected = TrySelectAwaitChain(provider, methodHandle, sig.ReturnType, names, signatures, out var direct);
                if (Environment.GetEnvironmentVariable("DOTKT_DLL2KLIB_DEBUG_AWAIT") == "1")
                    Console.Error.WriteLine(
                        $"dll2klib: await extension {MetadataTypeName(owner)}.GetAwaiter selected={selected}");
                if (selected)
                {
                    var awaitable = _publicTypeCatalog.ResolveExactMethodParameter(provider, methodHandle, 0)?.Definition;
                    var awaitableArguments = (_publicTypeCatalog.ResolveMethodSignature(_md, methodHandle)
                        ?.ParameterTypes[0] as TypeNode.Fqn)?.Args;
                    AddAwaitBridges(package.Function, receiver, function.TypeParameter, direct,
                        awaitable is not null && IsCurrentAssembly(awaitable.Reader) ? awaitable : null, names, signatures,
                        awaitableArguments, methodHandle);
                }
            }
        }
        if (!_attrs.IsDotKtAssembly)
            AddNrtParamsOverloadBridges(projectedFunctions, package.Function, names);
    }

    private void ReadCSharp14StaticExtensions(
        TypeDefinitionHandle owner,
        Package package,
        NameTable names,
        SignatureDecoder signatures)
    {
        if (!_csharp14Extensions.TryGetContainer(owner, out var container)) return;
        var projectedFunctions = new List<ProjectedFunction>();
        foreach (var entry in container.Functions)
        {
            var method = _md.GetMethodDefinition(entry.KotlinImplementation);
            if (!IsPublicOrProtected(method.Attributes)) continue;
            var declarationIdentity = KotlinDeclarationIdentityCarrier(entry.KotlinImplementation);
            var typeParameterIds = new Dictionary<GenericParameterHandle, int>();
            var context = new GenericContext(owner, entry.KotlinImplementation, typeParameterIds);
            var signature = method.DecodeProjectedSignature(signatures, context);
            var kotlinFlags = _attrs.KotlinMemberFlags(entry.KotlinImplementation);
            var function = _sourceMetadata.Callable(declarationIdentity?.Id, names);
            if (function == null)
            {
                function = new Function
                {
                    Name = names.String(declarationIdentity?.Name ??
                        _md.GetString(_md.GetMethodDefinition(entry.Declaration).Name)),
                    Flags = (Flags.Callable(
                        method.Attributes,
                        CallableModality(method.Attributes),
                        kotlinFlags,
                        isInline: _attrs.Has(
                            entry.KotlinImplementation,
                            CompilerCarrierCatalog.Inline)) & ~(1 << 18)) |
                        (1 << 18),
                    ReturnType = (kotlinFlags & (int)MemberFlags.Suspend) != 0
                        ? ProjectReturn(
                            entry.KotlinImplementation, method, signature.ReturnType, names, signatures, context)
                        : declarationIdentity?.ReturnType is TypeNode semanticReturn
                            ? ProjectSemanticReturn(_md, method, semanticReturn, signatures)
                            : ProjectReturn(
                                entry.KotlinImplementation, method, signature.ReturnType, names, signatures, context),
                    ValueParameter = {
                        Parameters(entry.KotlinImplementation, method, signature.ParameterTypes, names, signatures, context,
                            declarationIdentity?.Parameters,
                            declarationIdentity?.NullableWitnessTypeParameterIndices.Count ?? 0)
                    },
                    ReceiverType = CSharp14ExtensionReceiver(
                        entry.ReceiverMarker, entry.BlockArity, names, signatures,
                        eraseBlockArguments: entry.KotlinImplementation != entry.Implementation),
                };
                function.Flags = CallableVisibility(entry.KotlinImplementation, function.Flags);
                PromoteContextParameters(method, function);
                AddCSharp14MethodTypeParameters(
                    entry.KotlinImplementation, method, function.TypeParameter, names, signatures, context,
                    declarationIdentity?.SemanticReifiedTypeParameterIndices);
                ApplySourceFunctionPriority(function, kotlinFlags, names);
            }
            ExternalMethodBinding(function, names, owner);
            AttachMethodKey(function, names, owner, entry.KotlinImplementation);
            if (declarationIdentity is { } identity)
                function.FunctionAnnotation.Add(
                    KotlinDeclarationIdentityAnnotation(names, identity.Id, ""));
            function.Flags |= 1;
            package.Function.Add(function);
            projectedFunctions.Add(new ProjectedFunction(
                entry.KotlinImplementation,
                function,
                PhysicalParameterKeys(method, context)));
        }
        AddNrtParamsOverloadBridges(projectedFunctions, package.Function, names);

        foreach (var entry in container.Properties)
        {
            var getter = _md.GetMethodDefinition(entry.KotlinGetterImplementation);
            if (!IsPublicOrProtected(getter.Attributes)) continue;
            var setterHandle = entry.KotlinSetterImplementation;
            // A non-public setter is not callable from the consuming module represented by this KLIB. Project the
            // external surface as `val`; the defining DLL keeps the physical setter so code compiled in that module
            // retains its source semantics. This also avoids inventing a public Kotlin setter by omitting its flags.
            if (!setterHandle.IsNil &&
                !IsPublicOrProtected(_md.GetMethodDefinition(setterHandle).Attributes))
                setterHandle = default;
            var typeParameterIds = new Dictionary<GenericParameterHandle, int>();
            var property = KotlinAccessorProperty(
                owner,
                entry.Declaration,
                _md.GetString(_md.GetPropertyDefinition(entry.Declaration).Name),
                entry.KotlinGetterImplementation,
                setterHandle,
                names,
                signatures,
                typeParameterIds,
                isStatic: true,
                companionReceiver: CSharp14ExtensionReceiver(
                    entry.ReceiverMarker, entry.BlockArity, names, signatures,
                    eraseBlockArguments: entry.KotlinGetterImplementation != entry.GetterImplementation));
            ApplyCSharp14PropertyStorageFacts(
                property, entry.KotlinGetterImplementation, names);
            property.PropertyAnnotation.Add(ScopedExternalAnnotation(names, owner));
            if (!_attrs.OwnsKotlinAbi(owner))
            {
                AttachAccessorKey(property, names, owner, _md, entry.KotlinGetterImplementation, setter: false);
                if (!setterHandle.IsNil) AttachAccessorKey(property, names, owner, _md, setterHandle, setter: true);
            }
            property.Flags |= 1;
            package.Property.Add(property);
        }
    }

    private void ApplyCSharp14PropertyStorageFacts(
        Property property,
        MethodDefinitionHandle getter,
        NameTable names)
    {
        var handle = CSharp14PropertyStorageField(getter);
        if (handle.IsNil) return;
        var field = _md.GetFieldDefinition(handle);
        if ((field.Attributes & FieldAttributes.Literal) != 0 &&
            CompileTimeValue(field, names) is { } constant)
        {
            property.Flags |= (1 << 11) | (1 << 13); // IS_CONST + HAS_CONSTANT
            property.CompileTimeValue = constant;
        }
    }

    private FieldDefinitionHandle CSharp14PropertyStorageField(MethodDefinitionHandle getter)
    {
        if (_attrs.Member(getter)?.Storage is not { } storage) return default;
        var storageOwnerName = storage.Owner;
        var storageOwners = ExactTypeDefinitions[storageOwnerName].Take(2).ToArray();
        if (storageOwners.Length != 1)
            throw new InvalidDataException(
                $"[KotlinMemberMetadata] storage owner '{storageOwnerName}' resolves {storageOwners.Length} time(s)");
        var fieldName = storage.Field;
        var matches = _md.GetTypeDefinition(storageOwners[0]).GetFields()
            .Where(handle => _md.GetString(_md.GetFieldDefinition(handle).Name) == fieldName)
            .ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException(
                $"[KotlinMemberMetadata] storage field '{fieldName}' resolves {matches.Length} time(s)");
        var fieldHandle = matches[0];
        var field = _md.GetFieldDefinition(fieldHandle);
        if ((field.Attributes & FieldAttributes.Static) == 0 ||
            (field.Attributes & FieldAttributes.FieldAccessMask) != FieldAttributes.Private)
            throw new InvalidDataException("[KotlinMemberMetadata] storage must name a private static field");

        return fieldHandle;
    }

    private KType CSharp14ExtensionReceiver(
        MethodDefinitionHandle markerHandle,
        int blockArity,
        NameTable names,
        SignatureDecoder signatures,
        bool eraseBlockArguments = false)
    {
        var marker = _md.GetMethodDefinition(markerHandle);
        var markerOwner = marker.GetDeclaringType();
        var context = new GenericContext(
            markerOwner,
            markerHandle,
            new Dictionary<GenericParameterHandle, int>());
        var signature = marker.DecodeProjectedSignature(signatures, context);
        // Roslyn omits the Param row when the synthetic receiver parameter has an empty metadata name. Its type is
        // still present in the method signature; a nil slot correctly falls back to the marker method's NRT context.
        var parameterHandle = PhysicalParameters(marker).Select(parameter => parameter.Handle).FirstOrDefault();
        var receiver = ProjectType(
            parameterHandle,
            signature.ParameterTypes.Single(),
            markerOwner,
            names,
            signatures,
            context);
        if (!eraseBlockArguments)
            return RebindCSharp14BlockParameters(receiver, blockArity);
        // DotKt's associated classifier is intentionally bare (`companion fun G.foo`, never `G<T>.foo`). The
        // receiver block exists solely so C# can close the standard wrapper from `G<string>.foo()`; it is not a
        // Kotlin callable type-parameter declaration and must not leak an unbound 10000+i id into KLIB.
        receiver.Argument.Clear();
        if (receiver.FlexibleUpperBound is { } upper) upper.Argument.Clear();
        return receiver;
    }

    private static KType RebindCSharp14BlockParameters(KType source, int blockArity) =>
        LiftOwnerParameters(source, blockArity, 0);

    private static KType LiftOwnerParameters(KType source, int blockArity, int methodArity)
    {
        var result = source.Clone();
        if (result.HasTypeParameter && result.TypeParameter >= 0 && result.TypeParameter < blockArity)
            result.TypeParameter = 10000 + methodArity + result.TypeParameter;
        for (var index = 0; index < result.Argument.Count; index++)
            if (result.Argument[index].Type is { } argument)
                result.Argument[index].Type = LiftOwnerParameters(argument, blockArity, methodArity);
        if (result.FlexibleUpperBound is { } upper)
            result.FlexibleUpperBound = LiftOwnerParameters(upper, blockArity, methodArity);
        return result;
    }

    // Kotlin static qualifiers do not bind class type parameters. Make the closed
    // declaring type inferable from the operands (or explicit function type arguments).
    private void ProjectStaticOwnerParameters(TypeDefinitionHandle owner, MethodDefinitionHandle method,
        Function function, NameTable names, SignatureDecoder signatures, GenericContext context)
    {
        var parameters = _md.GetTypeDefinition(owner).GetGenericParameters();
        var methodArity = function.TypeParameter.Count;
        KType Lift(KType type) => LiftOwnerParameters(type, parameters.Count, methodArity);
        function.ReturnType = Lift(function.ReturnType);
        foreach (var p in function.ValueParameter)
        {
            p.Type = Lift(p.Type);
            if (p.VarargElementType != null) p.VarargElementType = Lift(p.VarargElementType);
        }
        foreach (var p in function.TypeParameter)
            for (var b = 0; b < p.UpperBound.Count; b++) p.UpperBound[b] = Lift(p.UpperBound[b]);
        foreach (var handle in parameters)
        {
            var gp = _md.GetGenericParameter(handle);
            var lifted = new TypeParameter { Id = 10000 + methodArity + gp.Index,
                Name = names.String(_md.GetString(gp.Name)), Variance = TypeParameter.Types.Variance.Inv };
            foreach (var constraint in KotlinNominalConstraints(_md, gp))
                lifted.UpperBound.Add(Lift(signatures.DecodeEntity(constraint.Type, context, platform: false)));
            function.TypeParameter.Add(lifted);
        }
        var binding = ExternalMethodBinding(function, names, owner);
        var target = new TypeNode.Fqn(ExactMetadataTypeName(owner), parameters.Count == 0 ? null : Enumerable.Range(methodArity, parameters.Count)
            .Select(index => (TypeNode)new TypeNode.Tv("method", index)).ToArray()) {
            Assembly = _md.IsAssembly && !_attrs.OwnsKotlinAbi(owner) ? AssemblySimpleName(_md) : null,
        };
        foreach (var (field, value) in new[] { ("memberOwner", TypeNode.ToJson(target)),
            ("memberName", _md.GetString(_md.GetMethodDefinition(method).Name)) })
            binding.Argument.Add(new Annotation.Types.Argument { NameId = names.String(field),
                Value = new Annotation.Types.Argument.Types.Value { Type = Annotation.Types.Argument.Types.Value.Types.Type.String,
                    StringValue = names.String(value) } });
    }

    private void AddCSharp14MethodTypeParameters(
        MethodDefinitionHandle methodHandle,
        MethodDefinition method,
        Google.Protobuf.Collections.RepeatedField<TypeParameter> destination,
        NameTable names,
        SignatureDecoder signatures,
        GenericContext context,
        IReadOnlyCollection<int>? semanticReified)
    {
        foreach (var gpHandle in SourceMethodParameters(methodHandle))
        {
            var gp = _md.GetGenericParameter(gpHandle);
            var parameter = new TypeParameter
            {
                Id = 10000 + gp.Index,
                Name = names.String(_md.GetString(gp.Name)),
                Variance = TypeParameter.Types.Variance.Inv,
                Reified = semanticReified?.Contains(gp.Index) == true,
            };
            foreach (var constraint in KotlinNominalConstraints(_md, gp))
            {
                parameter.UpperBound.Add(signatures.DecodeEntity(constraint.Type, context, platform: false));
            }
            destination.Add(parameter);
        }
        RestoreErasedMethodBounds(methodHandle, destination, signatures);
    }

    private void ReadNestedClasses(
        TypeDefinitionHandle parentHandle,
        Class parent,
        PackageFragment fragment,
        NameTable names,
        SignatureDecoder signatures)
    {
        var parentDef = _md.GetTypeDefinition(parentHandle);
        foreach (var childHandle in parentDef.GetNestedTypes())
        {
            if (_physicalCompanionCarriers.Contains(childHandle))
                continue;
            if (_existentialCarriers.Contains(childHandle))
                continue;
            if (_csharp14Extensions.IsInfrastructure(childHandle))
                continue;
            var childDef = _md.GetTypeDefinition(childHandle);
            // Generated implementation types are not source classifiers. An internal source
            // declaration may itself have a user-authored CompilerGenerated attribute.
            var generated = _attrs.IsDotKtAssembly && _attrs.Has(childHandle,
                "System.Runtime.CompilerServices.CompilerGeneratedAttribute", requireTrust: false);
            if (!_hiddenAnnotationDependencies.ContainsKey(childHandle) &&
                (!PublicTypeCatalog.HasProjectedVisibility(_md, childHandle) ||
                (generated && _attrs.SourceTypeVisibility(childHandle) != "internal")))
                continue;
            var child = ReadClass(childHandle, childDef, names, signatures, operatorPackage: fragment.Package);
            MergeGenericStaticCarrier(childHandle, child, names, signatures);
            parent.NestedClassName.Add(names.String(KotlinDefinitionPath(childHandle).Chain[^1]));
            fragment.Class.Add(child);
            fragment.ClassName.Add(child.FqName);
            AddCompanion(childHandle, child, fragment, names, signatures);
            ReadNestedClasses(childHandle, child, fragment, names, signatures);
            if (_genericStaticCarrierByOwner.TryGetValue(childHandle, out var staticCarrier))
                ReadNestedClasses(staticCarrier, child, fragment, names, signatures);
        }
    }

    private void MergeGenericStaticCarrier(
        TypeDefinitionHandle semanticOwner,
        Class declaration,
        NameTable names,
        SignatureDecoder signatures)
    {
        if (!_genericStaticCarrierByOwner.TryGetValue(semanticOwner, out var carrierHandle)) return;
        var carrier = ReadClass(carrierHandle, _md.GetTypeDefinition(carrierHandle), names, signatures);
        declaration.Function.Add(carrier.Function);
        declaration.Property.Add(carrier.Property);
    }

    private void ValidateGenericStaticCarrierMembers(TypeDefinitionHandle handle)
    {
        var definition = _md.GetTypeDefinition(handle);
        foreach (var fieldHandle in definition.GetFields())
            if ((_md.GetFieldDefinition(fieldHandle).Attributes & FieldAttributes.Static) == 0)
                throw new InvalidDataException(
                    $"KotlinStaticCarrier '{MetadataTypeName(handle)}' contains an instance field");
        foreach (var methodHandle in definition.GetMethods())
            if ((_md.GetMethodDefinition(methodHandle).Attributes & MethodAttributes.Static) == 0)
                throw new InvalidDataException(
                    $"KotlinStaticCarrier '{MetadataTypeName(handle)}' contains an instance method or constructor");
        foreach (var propertyHandle in definition.GetProperties())
        {
            var accessors = _md.GetPropertyDefinition(propertyHandle).GetAccessors();
            var methods = new[] { accessors.Getter, accessors.Setter }
                .Where(method => !method.IsNil).ToArray();
            if (methods.Length == 0 || methods.Any(method =>
                    (_md.GetMethodDefinition(method).Attributes & MethodAttributes.Static) == 0))
                throw new InvalidDataException(
                    $"KotlinStaticCarrier '{MetadataTypeName(handle)}' contains a non-static property");
        }
    }

    private void ReadFileFacade(
        TypeDefinitionHandle handle,
        TypeDefinition def,
        Package package,
        NameTable names,
        SignatureDecoder signatures)
    {
        var typeParameterIds = new Dictionary<GenericParameterHandle, int>();
        var accessorPairs = KotlinAccessorPairs(handle, def, typeParameterIds, requireStatic: true);
        var customFieldAccessors = CustomFieldAccessors(def, requireStatic: true);
        var kotlinPropertyAccessorMethods = accessorPairs
            .SelectMany(x => new[] { x.Getter, x.Setter }.Where(method => !method.IsNil))
            .ToHashSet();
        var customPropertyAccessorMethods = customFieldAccessors.Values
            .SelectMany(x => x.Handles)
            .ToHashSet();
        // Every MethodSemantics accessor is excluded from the function surface. Only extension/context pairs and
        // field-backed custom accessors are excluded from the ordinary CLR Property-row projection: a receiverless
        // computed property is owned by that row and must not disappear merely because its accessor has no parameters.
        var methodAccessorMethods = kotlinPropertyAccessorMethods
            .Concat(def.GetProperties().SelectMany(propertyHandle =>
            {
                var accessors = _md.GetPropertyDefinition(propertyHandle).GetAccessors();
                return new[] { accessors.Getter, accessors.Setter }.Where(method => !method.IsNil);
            }))
            .Concat(customPropertyAccessorMethods)
            .ToHashSet();
        var separatelyProjectedPropertyAccessors = kotlinPropertyAccessorMethods
            .Concat(customPropertyAccessorMethods)
            .ToHashSet();
        foreach (var pair in accessorPairs)
        {
            var representative = pair.Getter.IsNil ? pair.Setter : pair.Getter;
            var representativeRole = pair.Getter.IsNil ? "set" : "get";
            var companion = CompanionExtension(representative, signatures, representativeRole);
            var setterCompanion = pair.Setter.IsNil ? null : CompanionExtension(pair.Setter, signatures, "set");
            if (!pair.Setter.IsNil && ((companion is null) != (setterCompanion is null) ||
                (companion is not null && setterCompanion is not null &&
                    (companion.Name != setterCompanion.Name || !companion.Receiver.Equals(setterCompanion.Receiver))))
            )
                throw new InvalidDataException("inconsistent companion-extension accessor carriers");
            var property = KotlinAccessorProperty(handle, pair.Declaration, pair.Name,
                pair.Getter, pair.Setter, names, signatures, typeParameterIds,
                isStatic: companion is not null, companionReceiver: companion?.Receiver);
            if (companion is not null)
            {
                property.Name = names.String(companion.Name);
            }
            property.PropertyAnnotation.Add(ClrExternalFacadeAnnotation(names, handle));
            property.Flags |= 1;
            package.Property.Add(property);
        }

        foreach (var methodHandle in def.GetMethods())
        {
            var method = _md.GetMethodDefinition(methodHandle);
            if (_attrs.Has(methodHandle,
                    "System.Runtime.CompilerServices.CompilerGeneratedAttribute",
                    requireTrust: false))
                continue;
            var declarationIdentity = KotlinDeclarationIdentityCarrier(methodHandle);
            var name = declarationIdentity?.Name ?? _md.GetString(method.Name);
            if (!IsPublicOrProtected(method.Attributes) || name is ".ctor" or ".cctor" ||
                (method.Attributes & MethodAttributes.SpecialName) != 0 || name.StartsWith('<') ||
                methodAccessorMethods.Contains(methodHandle))
                continue;
            var context = new GenericContext(handle, methodHandle, typeParameterIds);
            var sig = method.DecodeProjectedSignature(signatures, context);
            var modality = (method.Attributes & MethodAttributes.Abstract) != 0 ? 2
                : (method.Attributes & MethodAttributes.Virtual) != 0 && (method.Attributes & MethodAttributes.Final) == 0 ? 1 : 0;
            var companion = CompanionExtension(methodHandle, signatures, "function");
            var sourceMethodName = _attrs.KotlinSourceMethodName(methodHandle);
            var kotlinFlags = _attrs.KotlinMemberFlags(methodHandle);
            var function = _sourceMetadata.Callable(declarationIdentity?.Id, names);
            if (function == null)
            {
                function = new Function
                {
                    Name = names.String(companion?.Name ?? sourceMethodName ?? name),
                    Flags = Flags.Callable(method.Attributes, modality,
                        kotlinFlags,
                        isInline: _attrs.Has(methodHandle, CompilerCarrierCatalog.Inline)) & ~(1 << 18),
                    ReturnType = (kotlinFlags & (int)MemberFlags.Suspend) != 0
                        ? ProjectReturn(methodHandle, method, sig.ReturnType, names, signatures, context)
                        : declarationIdentity?.ReturnType is TypeNode semanticReturn
                            ? ProjectSemanticReturn(_md, method, semanticReturn, signatures)
                            : ProjectReturn(methodHandle, method, sig.ReturnType, names, signatures, context),
                    ValueParameter = { Parameters(methodHandle, method, sig.ParameterTypes, names, signatures, context,
                        declarationIdentity?.Parameters,
                        declarationIdentity?.NullableWitnessTypeParameterIndices.Count ?? 0) },
                };
                function.Flags = CallableVisibility(methodHandle, function.Flags);
                PromoteContextParameters(method, function);
                // A Kotlin 2.4 COMPANION EXTENSION (`companion fun C.foo()`) is physically an ordinary receiverless static
                // of this facade; the trusted carrier holds the type it is associated with. Restoring it needs no new
                // encoding — a static callable with a receiver IS the standard shape (`isStatic && receiverParameter`), so
                // put the static flag back and take the receiver from the carrier instead of from a physical parameter,
                // which a companion extension does not have.
                if (companion is not null)
                {
                    function.Flags |= 1 << 18;
                    function.ReceiverType = companion.Receiver;
                }
                else PromoteReceiver(methodHandle, method, function);
                foreach (var gpHandle in SourceMethodParameters(methodHandle))
                {
                    var gp = _md.GetGenericParameter(gpHandle);
                    var tp = new TypeParameter
                    {
                        Id = 10000 + gp.Index,
                        Name = names.String(_md.GetString(gp.Name)),
                        Variance = TypeParameter.Types.Variance.Inv,
                        Reified = declarationIdentity?.SemanticReifiedTypeParameterIndices.Contains(gp.Index) == true,
                    };
                    foreach (var constraint in KotlinNominalConstraints(_md, gp))
                    {
                        tp.UpperBound.Add(signatures.DecodeEntity(constraint.Type, context, platform: false));
                    }
                    function.TypeParameter.Add(tp);
                }
                RestoreErasedMethodBounds(methodHandle, function.TypeParameter, signatures);
                ApplySourceFunctionPriority(function, kotlinFlags, names);
            }
            ApplyPInvokeProjection(method, function, names);
            function.FunctionAnnotation.Add(ClrExternalFacadeAnnotation(names, handle));
            if (declarationIdentity is { } identity)
                function.FunctionAnnotation.Add(
                    KotlinDeclarationIdentityAnnotation(names, identity.Id, ""));
            function.Flags |= 1;
            package.Function.Add(function);
        }

        // Only receiverless Property rows suppress a same-named public field. Extension/context accessor pairs are
        // overloads of an independent receiverless field-backed property, not alternate accessors for that field.
        var propertyNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var propertyHandle in def.GetProperties())
        {
            var property = _md.GetPropertyDefinition(propertyHandle);
            var accessors = property.GetAccessors();
            var methodHandle = !accessors.Getter.IsNil ? accessors.Getter : accessors.Setter;
            if (methodHandle.IsNil) continue;
            // Kotlin ordinary-method accessors were already projected above from this exact MethodSemantics row.
            // The remaining loop is for CLR special-name properties. Projecting the same row twice creates a second
            // receiverless Kotlin property and makes every context/extension use ambiguous.
            if (separatelyProjectedPropertyAccessors.Contains(methodHandle)) continue;
            var method = _md.GetMethodDefinition(methodHandle);
            if (!IsPublicOrProtected(method.Attributes)) continue;
            if (PluginSourceProperty(accessors.Getter, accessors.Setter, names) is { } sourceProperty)
            {
                sourceProperty.PropertyAnnotation.Add(ClrExternalFacadeAnnotation(names, handle));
                package.Property.Add(sourceProperty);
                if (sourceProperty.ReceiverType == null && sourceProperty.ContextParameter.Count == 0)
                    propertyNames.Add(KotlinPropertySourceName(property, accessors));
                continue;
            }
            var context = new GenericContext(handle, methodHandle, typeParameterIds);
            var sig = property.DecodeProjectedSignature(signatures, context);
            var type = !accessors.Getter.IsNil
                ? ProjectReturn(methodHandle, method, sig.ReturnType, names, signatures, context)
                : ProjectType(
                    PhysicalParameters(method).Last().Handle,
                    sig.ReturnType,
                    handle,
                    names,
                    signatures,
                    context);
            var canWrite = !accessors.Setter.IsNil && IsPublicOrProtected(_md.GetMethodDefinition(accessors.Setter).Attributes);
            // The CLR-property twin of the facade field/method paths: a companion extension that emits a real property
            // row (a delegated one) is still a static declaration whose receiver comes from the carrier.
            var representativeRole = accessors.Getter.IsNil ? "set" : "get";
            var propCompanion = CompanionExtension(methodHandle, signatures, representativeRole);
            var propSetterCompanion = accessors.Setter.IsNil
                ? null
                : CompanionExtension(accessors.Setter, signatures, "set");
            if (!accessors.Setter.IsNil && ((propCompanion is null) != (propSetterCompanion is null) ||
                (propCompanion is not null && propSetterCompanion is not null &&
                    (propCompanion.Name != propSetterCompanion.Name ||
                        !propCompanion.Receiver.Equals(propSetterCompanion.Receiver))))
            )
                throw new InvalidDataException("inconsistent companion-extension property carriers");
            var projected = new Property
            {
                Name = names.String(propCompanion?.Name ?? KotlinPropertySourceName(property, accessors)),
                ReturnType = type,
                Flags = Flags.Property(method.Attributes, canWrite, isStatic: propCompanion is not null),
                SetterValueParameter = canWrite ? new ValueParameter { Name = names.String("value"), Type = type.Clone() } : null,
            };
            if (propCompanion is not null)
            {
                projected.ReceiverType = propCompanion.Receiver;
            }
            else if (!_attrs.IsDotKtAssembly && sig.ParameterTypes.Length != 0)
            {
                var receiverHandle = method.GetParameters()
                    .Select(h => (Handle: h, Row: _md.GetParameter(h)))
                    .First(x => x.Row.SequenceNumber == 1).Handle;
                projected.ReceiverType = ProjectType(receiverHandle, sig.ParameterTypes[0], handle, names, signatures, context);
            }
            ApplyAccessorFlags(projected, accessors.Getter, accessors.Setter);
            var getterIdentity = accessors.Getter.IsNil
                ? null
                : KotlinDeclarationIdentityCarrier(accessors.Getter)?.Id;
            var setterIdentity = accessors.Setter.IsNil
                ? null
                : KotlinDeclarationIdentityCarrier(accessors.Setter)?.Id;
            projected.PropertyAnnotation.Add(ClrExternalFacadeAnnotation(names, handle));
            if (getterIdentity is not null || setterIdentity is not null)
                projected.PropertyAnnotation.Add(KotlinDeclarationIdentityAnnotation(
                    names, getterIdentity ?? "", setterIdentity ?? ""));
            projected.Flags |= 1;
            package.Property.Add(projected);
            propertyNames.Add(KotlinPropertySourceName(property, accessors));
        }
        foreach (var fieldHandle in def.GetFields())
        {
            var field = _md.GetFieldDefinition(fieldHandle);
            var name = _md.GetString(field.Name);
            if (!IsPublicOrProtected(field.Attributes) || name.StartsWith('<') || propertyNames.Contains(name)) continue;
            var context = new GenericContext(handle, default, typeParameterIds);
            var type = ProjectType(fieldHandle, field.DecodeProjectedSignature(signatures, context), handle, names, signatures, context);
            var hasCustomAccessors = customFieldAccessors.TryGetValue(name, out var custom);
            var canWrite = hasCustomAccessors && (custom.Access & 2) != 0 ||
                (field.Attributes & (FieldAttributes.InitOnly | FieldAttributes.Literal)) == 0 &&
                !MemberHasFlag(_attrs, fieldHandle, MemberFlags.ReadOnly);
            // `companion val C.bar = 1` stores into a plain static field of this facade; its carrier restores both the
            // static declaration flag and the associated type, exactly as the method path above does.
            var fieldCompanion = CompanionExtension(fieldHandle, signatures, "field");
            var projected = new Property
            {
                Name = names.String(fieldCompanion?.Name ?? name),
                ReturnType = type,
                Flags = CallableVisibility(fieldHandle, fieldCompanion is null
                    ? Flags.Property(field.Attributes, canWrite) & ~(1 << 19)
                    : Flags.Property(field.Attributes, canWrite)),
                ReceiverType = fieldCompanion?.Receiver,
                SetterValueParameter = canWrite ? new ValueParameter { Name = names.String("value"), Type = type.Clone() } : null,
            };
            if ((field.Attributes & FieldAttributes.Literal) != 0 &&
                CompileTimeValue(field, names) is { } constant)
            {
                projected.Flags |= (1 << 11) | (1 << 13); // IS_CONST + HAS_CONSTANT
                projected.CompileTimeValue = constant;
            }
            projected.PropertyAnnotation.Add(ClrExternalFacadeAnnotation(names, handle));
            if (hasCustomAccessors)
                ApplyCustomAccessors(projected, names, name, custom.Handles);
            else
            {
                projected.PropertyAnnotation.Add(ClrFieldAnnotation(names));
                AttachFieldKey(projected, names, handle, _md, fieldHandle);
                ReadNativeFieldPropertyAnnotations(projected, handle, fieldHandle, names, facade: true);
            }
            projected.Flags |= 1;
            package.Property.Add(projected);
        }
    }

    private Dictionary<string, (int Access, List<MethodDefinitionHandle> Handles)> CustomFieldAccessors(
        TypeDefinition def,
        bool requireStatic = false)
    {
        if (!_attrs.IsDotKtAssembly) return new(StringComparer.Ordinal);
        var fields = def.GetFields()
            .Select(h => _md.GetString(_md.GetFieldDefinition(h).Name))
            .ToHashSet(StringComparer.Ordinal);
        var result = new Dictionary<string, (int Access, List<MethodDefinitionHandle> Handles)>(StringComparer.Ordinal);
        foreach (var propertyHandle in def.GetProperties())
        {
            var property = _md.GetPropertyDefinition(propertyHandle);
            var propertyName = _md.GetString(property.Name);
            if (!fields.Contains(propertyName)) continue;
            var accessors = property.GetAccessors();
            // Same-name extension/context properties are independent overloads, not custom accessors for this field.
            // A getter owns no value slot; a setter owns exactly its final value slot when the Property is receiverless.
            int ParameterCount(MethodDefinitionHandle handle) => _md.GetMethodDefinition(handle).GetParameters()
                .Count(parameter => _md.GetParameter(parameter).SequenceNumber != 0);
            var receiverless = !accessors.Getter.IsNil
                ? ParameterCount(accessors.Getter) == 0
                : !accessors.Setter.IsNil && ParameterCount(accessors.Setter) == 1;
            if (!receiverless) continue;
            var handles = new[] { accessors.Getter, accessors.Setter }.Where(handle => !handle.IsNil).ToList();
            var accepted = handles.Where(handle =>
            {
                var method = _md.GetMethodDefinition(handle);
                return IsPublicOrProtected(method.Attributes)
                    && (!requireStatic || (method.Attributes & MethodAttributes.Static) != 0);
            }).ToList();
            var access = (!accessors.Getter.IsNil && accepted.Contains(accessors.Getter) ? 1 : 0)
                | (!accessors.Setter.IsNil && accepted.Contains(accessors.Setter) ? 2 : 0);
            if (access == 0) continue;
            if (!result.TryGetValue(propertyName, out var existing))
                existing = (0, new List<MethodDefinitionHandle>());
            existing.Access |= access;
            existing.Handles.AddRange(accepted);
            result[propertyName] = existing;
        }
        return result;
    }

    // ECMA-335 literal fields have no runtime storage.  Preserve their value in
    // KLIB's standard compile_time_value extension so FIR treats the projected
    // declaration exactly like a Kotlin const val and inlines it at the use
    // site.  The extension uses Annotation.Argument.Value as its wire format.
    private Annotation.Types.Argument.Types.Value? CompileTimeValue(
        FieldDefinition field,
        NameTable names)
    {
        var handle = field.GetDefaultValue();
        if (handle.IsNil) return null;
        var constant = _md.GetConstant(handle);
        var blob = _md.GetBlobReader(constant.Value);
        var value = new Annotation.Types.Argument.Types.Value();
        switch (constant.TypeCode)
        {
            case ConstantTypeCode.Boolean:
                value.Type = Annotation.Types.Argument.Types.Value.Types.Type.Boolean;
                value.IntValue = blob.ReadBoolean() ? 1 : 0;
                break;
            case ConstantTypeCode.Char:
                value.Type = Annotation.Types.Argument.Types.Value.Types.Type.Char;
                value.IntValue = blob.ReadUInt16();
                break;
            case ConstantTypeCode.SByte:
                value.Type = Annotation.Types.Argument.Types.Value.Types.Type.Byte;
                value.IntValue = blob.ReadSByte();
                break;
            case ConstantTypeCode.Byte:
                value.Type = Annotation.Types.Argument.Types.Value.Types.Type.Byte;
                value.IntValue = blob.ReadByte();
                break;
            case ConstantTypeCode.Int16:
                value.Type = Annotation.Types.Argument.Types.Value.Types.Type.Short;
                value.IntValue = blob.ReadInt16();
                break;
            case ConstantTypeCode.UInt16:
                value.Type = Annotation.Types.Argument.Types.Value.Types.Type.Short;
                value.IntValue = blob.ReadUInt16();
                break;
            case ConstantTypeCode.Int32:
                value.Type = Annotation.Types.Argument.Types.Value.Types.Type.Int;
                value.IntValue = blob.ReadInt32();
                break;
            case ConstantTypeCode.UInt32:
                value.Type = Annotation.Types.Argument.Types.Value.Types.Type.Int;
                value.IntValue = unchecked((int)blob.ReadUInt32());
                break;
            case ConstantTypeCode.Int64:
                value.Type = Annotation.Types.Argument.Types.Value.Types.Type.Long;
                value.IntValue = blob.ReadInt64();
                break;
            case ConstantTypeCode.UInt64:
                value.Type = Annotation.Types.Argument.Types.Value.Types.Type.Long;
                value.IntValue = unchecked((long)blob.ReadUInt64());
                break;
            case ConstantTypeCode.Single:
                value.Type = Annotation.Types.Argument.Types.Value.Types.Type.Float;
                value.FloatValue = blob.ReadSingle();
                break;
            case ConstantTypeCode.Double:
                value.Type = Annotation.Types.Argument.Types.Value.Types.Type.Double;
                value.DoubleValue = blob.ReadDouble();
                break;
            case ConstantTypeCode.String:
                value.Type = Annotation.Types.Argument.Types.Value.Types.Type.String;
                value.StringValue = names.String(blob.ReadUTF16(blob.RemainingBytes));
                break;
            default:
                return null;
        }
        return value;
    }

    private Property? PluginSourceProperty(MethodDefinitionHandle getterHandle, MethodDefinitionHandle setterHandle, NameTable names)
    {
        if (getterHandle.IsNil || KotlinDeclarationIdentityCarrier(getterHandle)?.Id is not { } getter ||
            _sourceMetadata.Property(getter, names) is not { } property) return null;
        var setter = setterHandle.IsNil ? null : KotlinDeclarationIdentityCarrier(setterHandle)?.Id;
        property.PropertyAnnotation.Add(KotlinDeclarationIdentityAnnotation(names, getter, setter ?? ""));
        property.Flags |= 1;
        return property;
    }

    private void ApplyAccessorFlags(
        Property property,
        MethodDefinitionHandle getter,
        MethodDefinitionHandle setter)
    {
        var representative = getter.IsNil ? setter : getter;
        if (!representative.IsNil) property.Flags = CallableVisibility(representative, property.Flags);
        if (!getter.IsNil && MemberHasFlag(_attrs, getter, MemberFlags.Lateinit))
            property.Flags |= 1 << 12; // IS_LATEINIT belongs to the Kotlin property, not its physical storage type.
        if (!getter.IsNil && IsPublicOrProtected(_md.GetMethodDefinition(getter).Attributes))
            property.GetterFlags = CallableVisibility(getter, Flags.Accessor(_md.GetMethodDefinition(getter).Attributes));
        if (!setter.IsNil && IsPublicOrProtected(_md.GetMethodDefinition(setter).Attributes))
            property.SetterFlags = CallableVisibility(setter, Flags.Accessor(_md.GetMethodDefinition(setter).Attributes));
    }

    // A Kotlin property whose CLR storage shares its name is still one Kotlin property. Its accessors supply both the
    // accessor flags and the declaration identities that select them.
    private void ApplyCustomAccessors(Property property, NameTable names, string name,
        IReadOnlyCollection<MethodDefinitionHandle> accessors)
    {
        ApplyAccessorFlags(property, accessors);
        string? getter = null, setter = null;
        foreach (var handle in accessors)
        {
            var id = KlibCallableIdentity(handle) ?? throw new InvalidDataException(
                $"Kotlin property '{name}' has a custom accessor without a declaration identity");
            switch (PropertyAccessorAssociation(handle)?.Kind)
            {
                case 1: getter = id; break;
                case 2: setter = id; break;
                default: throw new InvalidDataException($"Kotlin property '{name}' has an unassociated custom accessor");
            }
        }
        property.PropertyAnnotation.Add(KotlinDeclarationIdentityAnnotation(names, getter ?? "", setter ?? ""));
        property.Flags |= 1;
    }

    private void ApplyAccessorFlags(
        Property property,
        IEnumerable<MethodDefinitionHandle> accessors)
    {
        foreach (var handle in accessors)
        {
            var method = _md.GetMethodDefinition(handle);
            var association = PropertyAccessorAssociation(handle);
            if (association?.Kind == 1)
            {
                property.Flags = CallableVisibility(handle, property.Flags);
                property.GetterFlags = CallableVisibility(handle, Flags.Accessor(method.Attributes));
            }
            else if (association?.Kind == 2)
                property.SetterFlags = CallableVisibility(handle, Flags.Accessor(method.Attributes));
        }
    }

    private int CallableVisibility(EntityHandle declaration, int flags)
        => CallableVisibility(_attrs, declaration, flags);

    private static bool MemberHasFlag(MetadataAttributes attributes, EntityHandle declaration, MemberFlags flag) =>
        ((attributes.Member(declaration)?.Flags ?? MemberFlags.None) & flag) != 0;

    private static int CallableVisibility(MetadataAttributes attributes, EntityHandle declaration, int flags)
    {
        if (attributes.Member(declaration)?.Visibility is not { } visibility) return flags;
        return (flags & ~0xE) | (visibility switch
        {
            "internal" => 0,
            "private" => 2,
            "protected" => 4,
            "public" => 6,
            _ => throw new InvalidDataException($"invalid Kotlin callable visibility '{visibility}'"),
        });
    }

    private (string Name, int Kind)? PropertyAccessorAssociation(MethodDefinitionHandle methodHandle)
    {
        if (KotlinPropertyAccessorCarrier(methodHandle) is { } carrier)
            return (carrier.Name, carrier.Kind);
        return _attrs.NativePropertyAccessor(methodHandle) is { } native
            ? (native.Name, native.Kind == "get" ? 1 : 2) : null;
    }

    private void AddCompanion(
        TypeDefinitionHandle ownerHandle,
        Class owner,
        PackageFragment fragment,
        NameTable names,
        SignatureDecoder signatures)
    {
        if (_liftedCompanions.TryGetValue(ownerHandle, out var companionHandle))
        {
            var companionCarrier = _companionCarriers[companionHandle];
            var companionName = names.String(companionCarrier.Name);
            owner.CompanionObjectName = companionName;
            owner.NestedClassName.Add(companionName);
            var companion = ReadClass(
                companionHandle,
                _md.GetTypeDefinition(companionHandle),
                names,
                signatures,
                semanticClassName: CompanionClassName(ownerHandle, names, companionCarrier.Name),
                semanticKind: 6);
            fragment.Class.Add(companion);
            fragment.ClassName.Add(companion.FqName);
            ReadNestedClasses(companionHandle, companion, fragment, names, signatures);
            return;
        }
    }

    private List<(string Name, PropertyDefinitionHandle Declaration,
        MethodDefinitionHandle Getter, MethodDefinitionHandle Setter)> KotlinAccessorPairs(
        TypeDefinitionHandle owner,
        TypeDefinition def,
        IReadOnlyDictionary<GenericParameterHandle, int> typeParameterIds,
        bool requireStatic = false)
    {
        var result = new List<(string, PropertyDefinitionHandle, MethodDefinitionHandle, MethodDefinitionHandle)>();
        var associatedMethods = new HashSet<MethodDefinitionHandle>();
        foreach (var propertyHandle in def.GetProperties())
        {
            var definition = _md.GetPropertyDefinition(propertyHandle);
            var accessors = definition.GetAccessors();
            var getterHandle = accessors.Getter;
            var setterHandle = accessors.Setter;
            var representativeHandle = getterHandle.IsNil ? setterHandle : getterHandle;
            if (representativeHandle.IsNil) continue;
            var representative = _md.GetMethodDefinition(representativeHandle);
            if ((representative.Attributes & MethodAttributes.SpecialName) != 0 ||
                !IsPublicOrProtected(representative.Attributes) ||
                requireStatic && (representative.Attributes & MethodAttributes.Static) == 0)
                continue;
            var physical = SemanticPhysicalParameters(representativeHandle, representative);
            // A setter-only Property row represents a semantic `var` whose getter is inherited. The final semantic
            // parameter is the value slot and is not part of the Kotlin receiver/context prefix.
            var propertyPhysical = getterHandle.IsNil ? physical.Take(physical.Count - 1).ToList() : physical;
            var hasReceiver = HasKotlinExtensionReceiver(representativeHandle);
            // A COMPANION EXTENSION property accessor carries its receiver in trusted metadata instead of a physical
            // receiver slot (the frontend drops the parameter), so a receiverless zero-argument getter IS an accessor
            // here when the carrier says so. Without this the associated getter would surface as a plain function.
            var hasCompanionReceiver = _attrs.Member(representativeHandle)?.CompanionExtension is not null;
            var contextStart = hasReceiver ? 1 : 0;
            var carrier = KotlinPropertyAccessorCarrier(representativeHandle);
            var hasEventAssociation = carrier?.EventAdderId is not null || carrier?.Inherited == true;
            if (!hasReceiver && !hasCompanionReceiver && propertyPhysical.Count == 0 && !hasEventAssociation ||
                propertyPhysical.Skip(contextStart).Any(x =>
                    _attrs.SlotRole(x.Handle) != DeclarationSlotRole.ContextParameter))
                continue;
            MethodSignature<string>? getterSignature = getterHandle.IsNil
                ? null
                : _md.GetMethodDefinition(getterHandle).DecodeProjectedSignature(
                    RawSignatureTypeProvider.Instance,
                    new GenericContext(owner, getterHandle, typeParameterIds));
            // Context parameters participate in Kotlin property overload resolution. Parameter count alone can pair
            // `context(A) var C.p`'s setter with `context(B) val C.p`'s getter, silently making the latter writable.
            // Compare the complete physical context/receiver prefix and the setter value against the getter result.
            if (!getterHandle.IsNil && !setterHandle.IsNil)
            {
                var setter = _md.GetMethodDefinition(setterHandle);
                if ((setter.Attributes & MethodAttributes.SpecialName) != 0 ||
                    !IsPublicOrProtected(setter.Attributes) ||
                    (setter.Attributes & MethodAttributes.Static) !=
                        (representative.Attributes & MethodAttributes.Static))
                {
                    setterHandle = default;
                }
                else
                {
                    if (HasKotlinExtensionReceiver(getterHandle) != HasKotlinExtensionReceiver(setterHandle))
                        throw new InvalidDataException(
                            "Kotlin property getter/setter disagree about the extension-receiver role");
                    var setterSignature = setter.DecodeProjectedSignature(
                    RawSignatureTypeProvider.Instance,
                    new GenericContext(owner, setterHandle, typeParameterIds));
                    var getterParameterCount = SemanticParameterCount(
                        getterHandle, getterSignature!.Value.ParameterTypes.Length);
                    var setterParameterCount = SemanticParameterCount(
                        setterHandle, setterSignature.ParameterTypes.Length);
                    if (getterSignature.Value.GenericParameterCount != setterSignature.GenericParameterCount ||
                        setterParameterCount != getterParameterCount + 1 ||
                        !getterSignature.Value.ParameterTypes.Take(getterParameterCount).SequenceEqual(
                            setterSignature.ParameterTypes.Take(getterParameterCount),
                            StringComparer.Ordinal) ||
                        getterSignature.Value.ReturnType != setterSignature.ParameterTypes[setterParameterCount - 1])
                        setterHandle = default;
                }
            }
            result.Add((KotlinPropertySourceName(definition, accessors),
                propertyHandle, getterHandle, setterHandle));
            if (!getterHandle.IsNil) associatedMethods.Add(getterHandle);
            if (!setterHandle.IsNil) associatedMethods.Add(setterHandle);
        }

        // Method-generic extension accessors cannot be associated through a CLR Property row because that row has no
        // owner for `!!T`. A signature-changing MethodImpl bridge can likewise own the one physical Property row while
        // its source accessor remains the Kotlin declaration. Consume the exact trusted carriers written by bir2cir
        // and pair only by their opaque associations; physical names and erased signatures are irrelevant.
        var carrierGroups = new Dictionary<string,
            (string? Name, MethodDefinitionHandle Getter, MethodDefinitionHandle Setter)>(StringComparer.Ordinal);
        var carrierMethods = def.GetMethods()
            .Select(methodHandle => (Method: methodHandle, Carrier: KotlinPropertyAccessorCarrier(methodHandle)))
            .Where(item => item.Carrier is not null).ToArray();
        var bridgeSourceAssociations = carrierMethods
            .Select(item => item.Carrier!.Value.SourceAssociation)
            .Where(association => association is not null)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (methodHandle, carrierValue) in carrierMethods)
        {
            if (associatedMethods.Contains(methodHandle)) continue;
            var carrier = carrierValue!.Value;
            // This delta belongs only to the native Property row. It cannot
            // pair another accessor as a property-less Kotlin declaration.
            if (carrier.Association is not { } association) continue;
            var method = _md.GetMethodDefinition(methodHandle);
            if ((method.Attributes & MethodAttributes.SpecialName) != 0 ||
                !IsPublicOrProtected(method.Attributes) ||
                requireStatic && (method.Attributes & MethodAttributes.Static) == 0)
                continue;
            carrierGroups.TryGetValue(association, out var pair);
            if (pair.Name is not null && pair.Name != carrier.Name)
                throw new InvalidDataException("Kotlin property accessor association has inconsistent source names");
            pair.Name = carrier.Name;
            if (carrier.Kind == 1)
            {
                if (!pair.Getter.IsNil)
                    throw new InvalidDataException("Kotlin property accessor association has duplicate getters");
                pair.Getter = methodHandle;
            }
            else
            {
                if (!pair.Setter.IsNil)
                    throw new InvalidDataException("Kotlin property accessor association has duplicate setters");
                pair.Setter = methodHandle;
            }
            carrierGroups[association] = pair;
        }
        foreach (var (association, pair) in carrierGroups)
        {
            var representativeHandle = pair.Getter.IsNil ? pair.Setter : pair.Getter;
            if (representativeHandle.IsNil || pair.Name is null) continue;
            // The accessor association supplies the pairing even without a Property row. Its
            // plugin-added parameters need not match the source receiver/context signature.
            if (!pair.Getter.IsNil && _sourceMetadata.HasProperty(KotlinDeclarationIdentityCarrier(pair.Getter)?.Id))
            {
                result.Add((pair.Name, default, pair.Getter, pair.Setter));
                continue;
            }
            var representative = _md.GetMethodDefinition(representativeHandle);
            var representativeSignature = representative.DecodeProjectedSignature(
                RawSignatureTypeProvider.Instance,
                new GenericContext(owner, representativeHandle, typeParameterIds));
            if (representativeSignature.GenericParameterCount == 0
                && !bridgeSourceAssociations.Contains(association))
                throw new InvalidDataException(
                    $"[KotlinMemberMetadata] property association without a Property row requires a method-generic accessor: " +
                    $"{MetadataTypeName(owner)}::{_md.GetString(representative.Name)}");
            if (!pair.Getter.IsNil && !pair.Setter.IsNil)
            {
                var getter = _md.GetMethodDefinition(pair.Getter);
                var setter = _md.GetMethodDefinition(pair.Setter);
                if (HasKotlinExtensionReceiver(pair.Getter) != HasKotlinExtensionReceiver(pair.Setter))
                    throw new InvalidDataException(
                        "[KotlinMemberMetadata] getter/setter disagree about the extension-receiver role");
                var getterSignature = getter.DecodeProjectedSignature(
                    RawSignatureTypeProvider.Instance,
                    new GenericContext(owner, pair.Getter, typeParameterIds));
                var setterSignature = setter.DecodeProjectedSignature(
                    RawSignatureTypeProvider.Instance,
                    new GenericContext(owner, pair.Setter, typeParameterIds));
                var getterParameterCount = SemanticParameterCount(
                    pair.Getter, getterSignature.ParameterTypes.Length);
                var setterParameterCount = SemanticParameterCount(
                    pair.Setter, setterSignature.ParameterTypes.Length);
                if ((getter.Attributes & MethodAttributes.Static) != (setter.Attributes & MethodAttributes.Static)
                    || getterSignature.GenericParameterCount != setterSignature.GenericParameterCount
                    || setterParameterCount != getterParameterCount + 1
                    || !getterSignature.ParameterTypes.Take(getterParameterCount).SequenceEqual(
                        setterSignature.ParameterTypes.Take(getterParameterCount),
                        StringComparer.Ordinal)
                    || getterSignature.ReturnType != setterSignature.ParameterTypes[setterParameterCount - 1])
                    throw new InvalidDataException(
                        "[KotlinMemberMetadata] getter/setter signatures are incompatible");
            }
            var physical = SemanticPhysicalParameters(representativeHandle, representative);
            var propertyPhysical = pair.Getter.IsNil ? physical.Take(physical.Count - 1).ToList() : physical;
            var hasReceiver = HasKotlinExtensionReceiver(representativeHandle);
            var contextStart = hasReceiver ? 1 : 0;
            if (!hasReceiver && propertyPhysical.Count == 0 ||
                propertyPhysical.Skip(contextStart).Any(x =>
                    _attrs.SlotRole(x.Handle) != DeclarationSlotRole.ContextParameter))
                continue;
            result.Add((pair.Name, default, pair.Getter, pair.Setter));
        }
        return result;
    }

    private (string Name, int Kind, string? Association, string? SourceAssociation, string? EventAdderId, bool Inherited)? KotlinPropertyAccessorCarrier(
        MethodDefinitionHandle methodHandle) => KotlinPropertyAccessorCarrier(_attrs, methodHandle);

    private static (string Name, int Kind, string? Association, string? SourceAssociation, string? EventAdderId, bool Inherited)? KotlinPropertyAccessorCarrier(
        MetadataAttributes attributes, MethodDefinitionHandle methodHandle) =>
        attributes.Member(methodHandle)?.Accessor is { } accessor
            ? (accessor.Name!, accessor.Kind == "get" ? 1 : 2, accessor.Association,
                accessor.SourceAssociation, accessor.EventAdderId, accessor.Inherited)
            : null;

    private string? PublishedEventAdderId(MethodDefinitionHandle adder) =>
        !adder.IsNil && _attrs.DeclarationIdentity(adder) is { PhysicalOnly: true } identity ? identity.Id : null;

    private string KotlinPropertySourceName(PropertyDefinition property, PropertyAccessors accessors) =>
        KotlinPropertySourceName(_md, _attrs, property, accessors);

    private static string KotlinPropertySourceName(MetadataReader reader, MetadataAttributes attributes,
        PropertyDefinition property, PropertyAccessors accessors)
    {
        var carriedNames = new[] { accessors.Getter, accessors.Setter }
            .Where(handle => !handle.IsNil)
            .Select(handle => KotlinPropertyAccessorCarrier(attributes, handle))
            .Where(carrier => carrier is not null)
            .Select(carrier => carrier!.Value.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (carriedNames.Length > 1)
            throw new InvalidDataException("Property accessors carry inconsistent Kotlin source names");
        return carriedNames.Length == 1 ? carriedNames[0] : reader.GetString(property.Name);
    }

    private sealed record DeclarationIdentityCarrier(
        string Id,
        string Name,
        IReadOnlyList<TypeNode>? Parameters,
        TypeNode? ReturnType,
        IReadOnlyList<int> SemanticReifiedTypeParameterIndices,
        IReadOnlyList<int> NullableWitnessTypeParameterIndices,
        NullableRepresentationFrame? NullableFrame,
        bool? ConstructorPrimary);

    private IEnumerable<GenericParameterHandle> SourceMethodParameters(MethodDefinitionHandle methodHandle)
    {
        var frame = NullableFrameMetadata.MethodFrame(_attrs, methodHandle);
        foreach (var parameter in _md.GetMethodDefinition(methodHandle).GetGenericParameters())
            if (frame is null || _md.GetGenericParameter(parameter).Index < frame.SourceArity)
                yield return parameter;
    }

    // A public view may be the only way to expose an inherited Kotlin signature.
    // Its selected MethodDef is distinct from the ID used for authored source metadata.
    private string? KlibCallableIdentity(MethodDefinitionHandle method) => _attrs.DeclarationIdentity(method)?.Id;

    private DeclarationIdentityCarrier? KotlinDeclarationIdentityCarrier(MethodDefinitionHandle methodHandle)
    {
        // Physical projections are selected by the backend, not by FIR.
        if (_attrs.DeclarationIdentity(methodHandle) is not { PhysicalOnly: false } identity) return null;
        return new DeclarationIdentityCarrier(identity.Id,
            identity.DistinctName ?? _md.GetString(_md.GetMethodDefinition(methodHandle).Name),
            identity.Signature?.Parameters, identity.Signature?.ReturnType,
            identity.Reified ?? [], identity.NullableWitness ?? [],
            identity.NullableFrame, identity.ConstructorPrimary);
    }

    /// `isStatic` is the caller's, because the two call sites read it from different places: a CLASS member accessor
    /// is a Kotlin static exactly when its CLR accessor is static (a `companion { }` property), while a FILE-FACADE
    /// accessor is static only when the trusted companion-extension carrier says so — every ordinary top-level
    /// property has a static accessor and is not a static declaration.
    private Property KotlinAccessorProperty(
        TypeDefinitionHandle owner,
        PropertyDefinitionHandle propertyHandle,
        string propertyName,
        MethodDefinitionHandle getterHandle,
        MethodDefinitionHandle setterHandle,
        NameTable names,
        SignatureDecoder signatures,
        Dictionary<GenericParameterHandle, int> typeParameterIds,
        bool isStatic = false,
        KType? companionReceiver = null)
    {
        var representativeHandle = getterHandle.IsNil ? setterHandle : getterHandle;
        if (representativeHandle.IsNil)
            throw new InvalidDataException($"Kotlin accessor property '{propertyName}' has no accessor");
        if (PluginSourceProperty(getterHandle, setterHandle, names) is { } sourceProperty)
        {
            if (companionReceiver != null) sourceProperty.ReceiverType = companionReceiver;
            AddEventAssociation(sourceProperty);
            return sourceProperty;
        }
        var representative = _md.GetMethodDefinition(representativeHandle);
        var declarationIdentity = KotlinDeclarationIdentityCarrier(representativeHandle);
        var semanticPropertyName = PropertyAccessorAssociation(representativeHandle)?.Name ?? propertyName;
        var physical = SemanticPhysicalParameters(representativeHandle, representative);
        var propertyPhysical = getterHandle.IsNil ? physical.Take(physical.Count - 1).ToList() : physical;
        var hasReceiver = HasKotlinExtensionReceiver(representativeHandle);
        var context = new GenericContext(owner, representativeHandle, typeParameterIds);
        var propertySignature = propertyHandle.IsNil
            ? representative.DecodeProjectedSignature(signatures, context)
            : _md.GetPropertyDefinition(propertyHandle).DecodeProjectedSignature(signatures, context);
        var propertyTypeSignature = propertyHandle.IsNil && getterHandle.IsNil
            ? propertySignature.ParameterTypes[physical.Count - 1]
            : propertySignature.ReturnType;
        var type = declarationIdentity is { ReturnType: { } semanticReturn } && !getterHandle.IsNil
            ? ProjectSemanticReturn(_md, representative, semanticReturn, signatures)
            : declarationIdentity?.Parameters is { Count: > 0 } setterSemanticParameters && getterHandle.IsNil
                ? ProjectSemanticType(_attrs, physical[^1].Handle, setterSemanticParameters[^1], signatures)
                : !getterHandle.IsNil
                    ? ProjectReturn(getterHandle, representative, propertyTypeSignature,
                        names, signatures, context)
                    : ProjectType(
                        physical[^1].Handle, propertyTypeSignature, owner, names, signatures, context);
        var property = new Property
        {
            // The CLR Property row may have a different physical name when two Kotlin properties erase to the same
            // CLI signature. #397's exact accessor association owns the semantic property spelling; never leak or
            // reverse-parse either the physical Property name or the accessor MethodDef name into KLIB.
            Name = names.String(semanticPropertyName),
            ReturnType = type,
            Flags = Flags.Property(representative.Attributes, !setterHandle.IsNil, isStatic),
            SetterValueParameter = setterHandle.IsNil
                ? null
                : new ValueParameter { Name = names.String("value"), Type = type.Clone() },
        };
        ApplyAccessorFlags(property, getterHandle, setterHandle);
        void AddEventAssociation(Property projected)
        {
            if (getterHandle.IsNil || KotlinPropertyAccessorCarrier(getterHandle)?.EventAdderId is not { } adderId) return;
            var eventAccessors = _md.GetTypeDefinition(owner).GetEvents()
                .Select(handle => _md.GetEventDefinition(handle).GetAccessors())
                .Single(accessors => PublishedEventAdderId(accessors.Adder) == adderId);
            projected.PropertyAnnotation.Add(EventDeclarationAnnotation(names, _md,
                eventAccessors, allowRaise: _attrs.IsDotKtAssembly));
        }
        AddEventAssociation(property);
        var getterIdentity = KlibCallableIdentity(getterHandle);
        var setterIdentity = KlibCallableIdentity(setterHandle);
        if (getterIdentity is not null || setterIdentity is not null)
            property.PropertyAnnotation.Add(KotlinDeclarationIdentityAnnotation(
                names, getterIdentity ?? "", setterIdentity ?? ""));
        var contextStart = 0;
        // A COMPANION EXTENSION has no physical receiver slot at all — the frontend drops it — so its associated
        // type comes from the carrier rather than from a leading physical receiver parameter.
        if (companionReceiver is not null)
            property.ReceiverType = companionReceiver;
        else if (hasReceiver)
        {
            property.ReceiverType = declarationIdentity?.Parameters is { Count: > 0 } receiverSemanticParameters
                ? ProjectSemanticType(_attrs, propertyPhysical[0].Handle, receiverSemanticParameters[0], signatures)
                : ProjectType(
                    propertyPhysical[0].Handle, propertySignature.ParameterTypes[0], owner, names, signatures, context);
            contextStart = 1;
        }
        for (var i = contextStart; i < propertyPhysical.Count; i++)
        {
            property.ContextParameter.Add(new ValueParameter
            {
                Name = names.String(propertyPhysical[i].Row.Name.IsNil
                    ? $"context{i - contextStart}"
                    : _md.GetString(propertyPhysical[i].Row.Name)),
                Type = declarationIdentity?.Parameters is { } contextSemanticParameters
                    ? ProjectSemanticType(_attrs, propertyPhysical[i].Handle, contextSemanticParameters[i], signatures)
                    : ProjectType(
                        propertyPhysical[i].Handle, propertySignature.ParameterTypes[i], owner, names, signatures, context),
            });
        }
        foreach (var gpHandle in SourceMethodParameters(representativeHandle))
        {
            var gp = _md.GetGenericParameter(gpHandle);
            var parameter = new TypeParameter
            {
                Id = 10000 + gp.Index,
                Name = names.String(_md.GetString(gp.Name)),
                Variance = TypeParameter.Types.Variance.Inv,
                Reified = declarationIdentity?.SemanticReifiedTypeParameterIndices.Contains(gp.Index) == true,
            };
            foreach (var constraint in KotlinNominalConstraints(_md, gp))
            {
                parameter.UpperBound.Add(signatures.DecodeEntity(constraint.Type, context, platform: false));
            }
            property.TypeParameter.Add(parameter);
        }
        RestoreErasedMethodBounds(representativeHandle, property.TypeParameter, signatures);
        return property;
    }

    private List<(ParameterHandle Handle, Parameter Row)> PhysicalParameters(MethodDefinition method) =>
        method.GetParameters()
            .Select(h => (Handle: h, Row: _md.GetParameter(h)))
            .Where(x => x.Row.SequenceNumber > 0)
            .OrderBy(x => x.Row.SequenceNumber)
            .ToList();

    private List<(ParameterHandle Handle, Parameter Row)> SemanticPhysicalParameters(
        MethodDefinitionHandle methodHandle,
        MethodDefinition method)
    {
        var physical = PhysicalParameters(method);
        return physical.Take(SemanticParameterCount(methodHandle, physical.Count)).ToList();
    }

    private void ValidateKotlinExtensionReceiverCarriers()
    {
        if (!_attrs.DefinesTrustedCarrier(SlotMetadataCodec.AttributeName)) return;
        foreach (var methodHandle in _md.MethodDefinitions)
        {
            var method = _md.GetMethodDefinition(methodHandle);
            var allRows = method.GetParameters()
                .Select(handle => (Handle: handle, Row: _md.GetParameter(handle)))
                .ToList();
            var marked = allRows
                .Where(entry => _attrs.SlotRole(entry.Handle) == DeclarationSlotRole.ExtensionReceiver)
                .ToList();
            if (marked.Count == 0) continue;
            if (marked.Count != 1 || marked[0].Row.SequenceNumber != 1
                || _md.GetString(method.Name) is ".ctor" or ".cctor")
                throw new InvalidDataException(
                    "A Kotlin extension receiver must be the leading semantic parameter of a method");
            var physicalCount = allRows.Count(entry => entry.Row.SequenceNumber > 0);
            if (SemanticParameterCount(methodHandle, physicalCount) == 0)
                throw new InvalidDataException(
                    "A Kotlin extension receiver cannot be a nullable witness or return parameter");
        }
    }

    private bool HasKotlinExtensionReceiver(MethodDefinitionHandle methodHandle)
    {
        var method = _md.GetMethodDefinition(methodHandle);
        var physical = PhysicalParameters(method);
        var semanticCount = SemanticParameterCount(methodHandle, physical.Count);
        if (semanticCount == 0) return false;
        return _attrs.SlotRole(physical[0].Handle) == DeclarationSlotRole.ExtensionReceiver;
    }

    private int SemanticParameterCount(MethodDefinitionHandle methodHandle, int physicalCount)
    {
        var identity = KotlinDeclarationIdentityCarrier(methodHandle);
        if (identity?.Parameters is not { } semanticParameters) return physicalCount;
        if (semanticParameters.Count + identity.NullableWitnessTypeParameterIndices.Count != physicalCount)
            throw new InvalidDataException(
                $"[KotlinDeclarationIdentity] signature parameter count does not match " +
                $"'{_md.GetString(_md.GetMethodDefinition(methodHandle).Name)}'");
        return semanticParameters.Count;
    }

    // The owner is named in this image either way: as a Kotlin declaration or as a CLR TypeDef.
    private Annotation ScopedExternalAnnotation(NameTable names, TypeDefinitionHandle owner)
    {
        var annotation = ClrExternalAnnotation(names, owner);
        if (_md.IsAssembly)
            AddStringAnnotationArgument(annotation, names, _attrs.OwnsKotlinAbi(owner) ? "kotlinAssembly" : "declaringAssembly",
                AssemblySimpleName(_md));
        return annotation;
    }

    private Annotation ClrExternalFacadeAnnotation(NameTable names, TypeDefinitionHandle owner)
    {
        var annotation = ClrExternalAnnotation(names, owner);
        if (_md.IsAssembly && _attrs.IsDotKtAssembly)
            AddStringAnnotationArgument(annotation, names, "kotlinAssembly", AssemblySimpleName(_md));
        return annotation;
    }

    private Annotation ClrExternalAnnotation(NameTable names, TypeDefinitionHandle owner)
    {
        var annotation = new Annotation { Id = names.Class("kotlin.clr.ClrExternal") };
        annotation.Argument.Add(new Annotation.Types.Argument
        {
            NameId = names.String("owner"),
            Value = new Annotation.Types.Argument.Types.Value
            {
                Type = Annotation.Types.Argument.Types.Value.Types.Type.String,
                StringValue = names.String(_semanticOwnerNames.GetValueOrDefault(owner) ?? KotlinFullName(owner)),
            },
        });
        annotation.Argument.Add(new Annotation.Types.Argument
        {
            NameId = names.String("physicalOwner"),
            Value = new Annotation.Types.Argument.Types.Value
            {
                Type = Annotation.Types.Argument.Types.Value.Types.Type.String,
                StringValue = names.String(ExactMetadataTypeName(owner)),
            },
        });
        return annotation;
    }

    private static Annotation.Types.Argument SourceViewArgument(NameTable names, string source, string assembly) =>
        new()
        {
            NameId = names.String("sourceView"),
            Value = new Annotation.Types.Argument.Types.Value
            {
                Type = Annotation.Types.Argument.Types.Value.Types.Type.Class,
                ClassId = names.Class(source, assembly),
            },
        };

    private void ApplyPInvokeProjection(MethodDefinition method, Function function, NameTable names)
    {
        var import = method.GetImport();
        var hasImportFlag = (method.Attributes & MethodAttributes.PinvokeImpl) != 0;
        var hasImportRow = !import.Module.IsNil;
        if (hasImportFlag != hasImportRow)
            throw new InvalidDataException(
                $"P/Invoke MethodDef '{_md.GetString(method.Name)}' has an inconsistent PinvokeImpl/ImplMap pair");
        if (!hasImportRow) return;

        function.Flags |= (1 << 0) | (1 << 12); // HAS_ANNOTATIONS + IS_EXTERNAL
        var annotation = new Annotation
        {
            Id = WellKnownClass(names, "System.Runtime.InteropServices.DllImportAttribute"),
        };
        var callingConventionClass = WellKnownClass(names, "System.Runtime.InteropServices.CallingConvention");
        var charSetClass = WellKnownClass(names, "System.Runtime.InteropServices.CharSet");
        AddStringAnnotationArgument(
            annotation,
            names,
            "dllName",
            _md.GetString(_md.GetModuleReference(import.Module).Name));

        var entryPoint = _md.GetString(import.Name);
        var methodName = _md.GetString(method.Name);
        if (entryPoint != methodName)
            AddStringAnnotationArgument(annotation, names, "EntryPoint", entryPoint);

        switch (import.Attributes & MethodImportAttributes.CallingConventionMask)
        {
            case MethodImportAttributes.None: break;
            case MethodImportAttributes.CallingConventionWinApi:
                AddEnumAnnotationArgument(annotation, names, "CallingConvention",
                    callingConventionClass, "Winapi");
                break;
            case MethodImportAttributes.CallingConventionCDecl:
                AddEnumAnnotationArgument(annotation, names, "CallingConvention",
                    callingConventionClass, "Cdecl");
                break;
            case MethodImportAttributes.CallingConventionStdCall:
                AddEnumAnnotationArgument(annotation, names, "CallingConvention",
                    callingConventionClass, "StdCall");
                break;
            case MethodImportAttributes.CallingConventionThisCall:
                AddEnumAnnotationArgument(annotation, names, "CallingConvention",
                    callingConventionClass, "ThisCall");
                break;
            case MethodImportAttributes.CallingConventionFastCall:
                AddEnumAnnotationArgument(annotation, names, "CallingConvention",
                    callingConventionClass, "FastCall");
                break;
            default:
                throw new InvalidDataException(
                    $"P/Invoke MethodDef '{methodName}' has an unsupported calling convention");
        }

        switch (import.Attributes & MethodImportAttributes.CharSetMask)
        {
            case MethodImportAttributes.None: break;
            case MethodImportAttributes.CharSetAnsi:
                AddEnumAnnotationArgument(annotation, names, "CharSet",
                    charSetClass, "Ansi");
                break;
            case MethodImportAttributes.CharSetUnicode:
                AddEnumAnnotationArgument(annotation, names, "CharSet",
                    charSetClass, "Unicode");
                break;
            case MethodImportAttributes.CharSetAuto:
                AddEnumAnnotationArgument(annotation, names, "CharSet",
                    charSetClass, "Auto");
                break;
            default:
                throw new InvalidDataException($"P/Invoke MethodDef '{methodName}' has an unsupported character set");
        }

        if ((import.Attributes & MethodImportAttributes.ExactSpelling) != 0)
            AddBooleanAnnotationArgument(annotation, names, "ExactSpelling", true);
        if ((import.Attributes & MethodImportAttributes.SetLastError) != 0)
            AddBooleanAnnotationArgument(annotation, names, "SetLastError", true);
        if ((method.ImplAttributes & MethodImplAttributes.PreserveSig) == 0)
            AddBooleanAnnotationArgument(annotation, names, "PreserveSig", false);

        AddTriStateAnnotationArgument(
            annotation,
            names,
            "BestFitMapping",
            import.Attributes & MethodImportAttributes.BestFitMappingMask,
            MethodImportAttributes.BestFitMappingEnable,
            MethodImportAttributes.BestFitMappingDisable,
            methodName);
        AddTriStateAnnotationArgument(
            annotation,
            names,
            "ThrowOnUnmappableChar",
            import.Attributes & MethodImportAttributes.ThrowOnUnmappableCharMask,
            MethodImportAttributes.ThrowOnUnmappableCharEnable,
            MethodImportAttributes.ThrowOnUnmappableCharDisable,
            methodName);
        // The MethodDef and ImplMap own this directive, including defaults that the producer lowered.
        function.FunctionAnnotation.Add(annotation);
    }

    private static void AddTriStateAnnotationArgument(
        Annotation annotation,
        NameTable names,
        string name,
        MethodImportAttributes value,
        MethodImportAttributes enabled,
        MethodImportAttributes disabled,
        string methodName)
    {
        if (value == MethodImportAttributes.None) return;
        if (value == enabled) AddBooleanAnnotationArgument(annotation, names, name, true);
        else if (value == disabled) AddBooleanAnnotationArgument(annotation, names, name, false);
        else throw new InvalidDataException($"P/Invoke MethodDef '{methodName}' has an invalid {name} flag pair");
    }

    private Annotation ExternalMethodBinding(Function function, NameTable names, TypeDefinitionHandle owner)
    {
        var existing = function.FunctionAnnotation.SingleOrDefault(a => a.Id == names.Class("kotlin.clr.ClrExternal"));
        if (existing != null) return existing;
        var binding = ScopedExternalAnnotation(names, owner);
        function.FunctionAnnotation.Add(binding);
        function.Flags |= 1;
        return binding;
    }

    private void AttachMethodKey(Function function, NameTable names, TypeDefinitionHandle owner, MethodDefinitionHandle method)
    {
        // Projection may hide physical slots anywhere in a CLR signature,
        // including arguments of a nominal type supplied by another assembly.
        // Preserve the MethodDef independently of its Kotlin surface. A Kotlin declaration on a Kotlin-ABI owner is
        // named by its declaration identity instead; a member there without one (a generated CLR forwarder) is a
        // physical declaration and keeps its MethodDef key.
        if (!_attrs.OwnsKotlinAbi(owner) || KlibCallableIdentity(method) is null)
            AddStringAnnotationArgument(ExternalMethodBinding(function, names, owner), names,
                "methodKey", RawSignatureTypeProvider.MethodKey(_md, method));
    }

    private void AttachAccessorKey(Property property, NameTable names, TypeDefinitionHandle owner,
        MetadataReader reader, MethodDefinitionHandle method, bool setter, TypeNode.Fqn? selectedOwner = null)
    {
        var binding = ClrExternalAnnotation(names, owner);
        if (_md.IsAssembly) AddStringAnnotationArgument(binding, names, "declaringAssembly", AssemblySimpleName(_md));
        RecordProjectedMethod(binding, names, reader, method, selectedOwner);
        // The selected CLR slot can be abstract even when its Kotlin view has an
        // implementation. Use the Kotlin modality and visibility, but mark the
        // explicit accessor record that now carries the CLR binding.
        var flags = (property.Flags & 0x3e) | Flags.NotDefaultAccessor;
        if (setter)
        {
            property.PropertySetterAnnotation.Add(binding);
            property.SetterFlags = (property.HasSetterFlags ? property.SetterFlags : flags) | 1;
        }
        else
        {
            property.PropertyGetterAnnotation.Add(binding);
            property.GetterFlags = (property.HasGetterFlags ? property.GetterFlags : flags) | 1;
        }
    }

    private void AttachInheritedMethodKey(Function function, NameTable names, TypeDefinitionHandle owner,
        InheritedDefaultImplementation inherited)
    {
        // An inherited view denotes the inherited declaration itself. On a Kotlin-ABI owner a Kotlin declaration is
        // named by its declaration identity; every other declaration by its MethodDef on the selected native owner.
        if (_attrs.IsDotKtAssembly && InheritedKotlinIdentity(inherited) is { } id)
        {
            function.FunctionAnnotation.Add(KotlinDeclarationIdentityAnnotation(names, id, ""));
            function.Flags |= 1;
            return;
        }
        RecordProjectedMethod(ExternalMethodBinding(function, names, owner), names,
            inherited.Reader, inherited.Declaration, inherited.NativeOwner);
    }

    private static string? InheritedKotlinIdentity(InheritedDefaultImplementation inherited) =>
        SignatureDecoderSeeds.Attributes(inherited.Reader).DeclarationIdentity(inherited.Declaration)?.Id;

    private static void RecordProjectedMethod(Annotation binding, NameTable names, MetadataReader reader,
        MethodDefinitionHandle method, TypeNode.Fqn? selectedOwner)
    {
        AddStringAnnotationArgument(binding, names, "methodKey", RawSignatureTypeProvider.MethodKey(reader, method));
        if (selectedOwner == null) return;
        AddStringAnnotationArgument(binding, names, "memberOwner", TypeNode.ToJson(selectedOwner));
        AddStringAnnotationArgument(binding, names, "memberName", reader.GetString(reader.GetMethodDefinition(method).Name));
    }

    private static Annotation EventDeclarationAnnotation(NameTable names, MetadataReader reader,
        EventAccessors accessors, TypeNode.Fqn? declaringOwner = null, bool allowRaise = false)
    {
        if (accessors.Adder.IsNil || accessors.Remover.IsNil)
            throw new InvalidDataException("projected CLR event must have both subscription accessors");
        var annotation = new Annotation { Id = names.Class("kotlin.clr.ClrEventDeclaration") };
        AddStringAnnotationArgument(annotation, names, "addKey", RawSignatureTypeProvider.MethodKey(reader, accessors.Adder));
        AddStringAnnotationArgument(annotation, names, "removeKey", RawSignatureTypeProvider.MethodKey(reader, accessors.Remover));
        if (allowRaise && !accessors.Raiser.IsNil)
            AddStringAnnotationArgument(annotation, names, "raiseKey", RawSignatureTypeProvider.MethodKey(reader, accessors.Raiser));
        if (declaringOwner != null)
            AddStringAnnotationArgument(annotation, names, "declaringOwner", TypeNode.ToJson(declaringOwner));
        return annotation;
    }

    private static void AddStringAnnotationArgument(
        Annotation annotation, NameTable names, string name, string value) =>
        annotation.Argument.Add(new Annotation.Types.Argument
        {
            NameId = names.String(name),
            Value = new Annotation.Types.Argument.Types.Value
            {
                Type = Annotation.Types.Argument.Types.Value.Types.Type.String,
                StringValue = names.String(value),
            },
        });

    private static void AddBooleanAnnotationArgument(
        Annotation annotation, NameTable names, string name, bool value) =>
        annotation.Argument.Add(new Annotation.Types.Argument
        {
            NameId = names.String(name),
            Value = new Annotation.Types.Argument.Types.Value
            {
                Type = Annotation.Types.Argument.Types.Value.Types.Type.Boolean,
                IntValue = value ? 1 : 0,
            },
        });

    private static void AddEnumAnnotationArgument(
        Annotation annotation, NameTable names, string name, int enumClass, string entry) =>
        annotation.Argument.Add(new Annotation.Types.Argument
        {
            NameId = names.String(name),
            Value = new Annotation.Types.Argument.Types.Value
            {
                Type = Annotation.Types.Argument.Types.Value.Types.Type.Enum,
                ClassId = enumClass,
                EnumValueId = names.String(entry),
            },
        });

    private static Annotation ClrAttributeNamedArgumentAnnotation(
        NameTable names, string kind, string name)
    {
        var annotation = new Annotation { Id = names.Class("kotlin.clr.ClrAttributeNamedArgument") };
        annotation.Argument.Add(new Annotation.Types.Argument
        {
            NameId = names.String("kind"),
            Value = new Annotation.Types.Argument.Types.Value
            {
                Type = Annotation.Types.Argument.Types.Value.Types.Type.String,
                StringValue = names.String(kind),
            },
        });
        annotation.Argument.Add(new Annotation.Types.Argument
        {
            NameId = names.String("name"),
            Value = new Annotation.Types.Argument.Types.Value
            {
                Type = Annotation.Types.Argument.Types.Value.Types.Type.String,
                StringValue = names.String(name),
            },
        });
        return annotation;
    }

    private AttributeNamedArgument[] ProjectAttributeNamedArguments(
        TypeDefinitionHandle owner,
        TypeDefinition definition,
        NameTable names,
        SignatureDecoder signatures,
        GenericContext context)
    {
        var result = new List<AttributeNamedArgument>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fieldHandle in definition.GetFields())
        {
            var field = _md.GetFieldDefinition(fieldHandle);
            if ((field.Attributes & FieldAttributes.FieldAccessMask) != FieldAttributes.Public ||
                (field.Attributes & (FieldAttributes.Static | FieldAttributes.InitOnly | FieldAttributes.Literal)) != 0)
                continue;
            var name = _md.GetString(field.Name);
            if (!seen.Add(name))
                throw new InvalidDataException(
                    $"CLR attribute '{MetadataTypeName(owner)}' declares duplicate named argument '{name}'");
            var type = ProjectType(
                fieldHandle,
                field.DecodeProjectedSignature(signatures, context),
                owner,
                names,
                signatures,
                context);
            var blob = _md.GetBlobReader(field.Signature);
            _ = blob.ReadSignatureHeader();
            AddNamed("field", name, type, ref blob);
        }

        foreach (var propertyHandle in definition.GetProperties())
        {
            var property = _md.GetPropertyDefinition(propertyHandle);
            var accessors = property.GetAccessors();
            if (accessors.Setter.IsNil) continue;
            var setter = _md.GetMethodDefinition(accessors.Setter);
            if ((setter.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public ||
                (setter.Attributes & MethodAttributes.Static) != 0)
                continue;
            var signature = property.DecodeProjectedSignature(signatures, context);
            if (signature.ParameterTypes.Length != 0) continue;
            var name = _md.GetString(property.Name);
            if (!seen.Add(name))
                throw new InvalidDataException(
                    $"CLR attribute '{MetadataTypeName(owner)}' declares duplicate named argument '{name}'");
            var valueParameter = setter.GetParameters()
                .Select(parameterHandle => (Handle: parameterHandle, Row: _md.GetParameter(parameterHandle)))
                .Single(parameter => parameter.Row.SequenceNumber == 1).Handle;
            var type = ProjectType(
                valueParameter,
                signature.ReturnType,
                owner,
                names,
                signatures,
                context);
            var blob = _md.GetBlobReader(property.Signature);
            _ = blob.ReadSignatureHeader();
            _ = blob.ReadCompressedInteger(); // index parameter count above is zero
            AddNamed("property", name, type, ref blob);
        }
        return result.ToArray();

        void AddNamed(string kind, string name, KType type, ref BlobReader blob)
        {
            var slot = NativeAnnotationValues.ReadSlot(ref blob, _ => null,
                handle => IsAnnotationTypeToken(_md, handle), ignoreValueModifiers: true);
            result.Add(new(kind, name, type, slot.Element == NativeAnnotationValues.ClassToken ? slot.Array : null));
        }
    }

    private static KType ClassLiteralAnnotationType(NameTable names, bool array)
    {
        var literal = new KType { ClassName = names.Class("kotlin.reflect.KClass"),
            Argument = { new KType.Types.Argument { Projection = KType.Types.Argument.Types.Projection.Star } } };
        return !array ? literal : new KType { ClassName = names.Class("kotlin.Array"),
            Argument = { new KType.Types.Argument { Projection = KType.Types.Argument.Types.Projection.Inv, Type = literal } } };
    }

    private static void RenameFixedAttributeParameters(
        IReadOnlyList<ValueParameter> parameters,
        IReadOnlyList<AttributeNamedArgument> namedArguments,
        NameTable names)
    {
        var parameterNames = parameters.Select(parameter => names.StringValue(parameter.Name)).ToArray();
        var reserved = namedArguments.Select(argument => argument.Name).ToHashSet(StringComparer.Ordinal);
        var used = parameterNames.Concat(reserved).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < parameters.Count; i++)
        {
            var original = parameterNames[i];
            if (!reserved.Contains(original)) continue;
            var candidate = "__fixed_" + original;
            for (var suffix = 2; !used.Add(candidate); suffix++) candidate = $"__fixed_{original}_{suffix}";
            parameters[i].Name = names.String(candidate);
        }
    }

    private static Annotation KotlinDeclarationIdentityAnnotation(
        NameTable names, string id, string setterId)
    {
        var annotation = new Annotation { Id = names.Class("kotlin.clr.KotlinDeclarationIdentity") };
        annotation.Argument.Add(new Annotation.Types.Argument
        {
            NameId = names.String("id"),
            Value = new Annotation.Types.Argument.Types.Value
            {
                Type = Annotation.Types.Argument.Types.Value.Types.Type.String,
                StringValue = names.String(id),
            },
        });
        annotation.Argument.Add(new Annotation.Types.Argument
        {
            NameId = names.String("setterId"),
            Value = new Annotation.Types.Argument.Types.Value
            {
                Type = Annotation.Types.Argument.Types.Value.Types.Type.String,
                StringValue = names.String(setterId),
            },
        });
        return annotation;
    }

    private static Annotation ClrFlagsOperationAnnotation(NameTable names, string role)
    {
        var annotation = new Annotation { Id = names.Class("kotlin.clr.ClrFlagsOperation") };
        annotation.Argument.Add(new Annotation.Types.Argument
        {
            NameId = names.String("role"),
            Value = new Annotation.Types.Argument.Types.Value
            {
                Type = Annotation.Types.Argument.Types.Value.Types.Type.String,
                StringValue = names.String(role),
            },
        });
        return annotation;
    }

    private static IEnumerable<Annotation> ExplicitSlotAnnotations(NameTable names)
    {
        var deprecated = new Annotation { Id = names.Class("kotlin.Deprecated") };
        deprecated.Argument.Add(new Annotation.Types.Argument
        {
            NameId = names.String("message"),
            Value = new Annotation.Types.Argument.Types.Value
            {
                Type = Annotation.Types.Argument.Types.Value.Types.Type.String,
                StringValue = names.String("compiler-projected explicit interface slot"),
            },
        });
        deprecated.Argument.Add(new Annotation.Types.Argument
        {
            NameId = names.String("level"),
            Value = new Annotation.Types.Argument.Types.Value
            {
                Type = Annotation.Types.Argument.Types.Value.Types.Type.Enum,
                ClassId = names.Class("kotlin.DeprecationLevel"),
                EnumValueId = names.String("HIDDEN"),
            },
        });
        yield return deprecated;
    }

    private static Annotation ClrFieldAnnotation(NameTable names) =>
        new() { Id = names.Class("kotlin.clr.ClrField") };

    private void AttachFieldKey(Property property, NameTable names, TypeDefinitionHandle surfaceOwner,
        MetadataReader reader, FieldDefinitionHandle field)
    {
        // The Kotlin-facing property shape does not replace the selected
        // physical storage. Address-taking needs the same FieldDef across
        // DLLs, regardless of which compiler authored the declaration.
        var binding = property.PropertyAnnotation.SingleOrDefault(annotation => annotation.Id == names.Class("kotlin.clr.ClrExternal"));
        if (binding == null)
        {
            binding = ClrExternalAnnotation(names, surfaceOwner);
            property.PropertyAnnotation.Add(binding);
        }
        AddStringAnnotationArgument(binding, names, "fieldKey", RawSignatureTypeProvider.FieldKey(reader, field));
    }

    private string? DefaultIndexedMember(ResolvedTypeDefinition current)
    {
        const string AttributeName = "System.Reflection.DefaultMemberAttribute";
        if (SignatureDecoderSeeds.Attributes(current.Reader).OwnsKotlinAbi(current.Handle))
            return null;
        var seen = new HashSet<(MetadataReader, TypeDefinitionHandle)>();
        while (seen.Add((current.Reader, current.Handle)))
        {
            var reader = current.Reader;
            var attributes = reader == _md ? _attrs : SignatureDecoderSeeds.Attributes(reader);
            foreach (var attribute in attributes.Applications(current.Handle, AttributeName))
            {
                if (!_publicTypeCatalog.TryResolveDefinition(reader, attribute.Type, out var definition, current.DefinitionPath) ||
                    !IsInOwnerCoreLibrary(definition, definition))
                    continue;
                var blob = reader.GetBlobReader(attribute.Value);
                if (blob.ReadUInt16() != 1)
                    throw new BadImageFormatException("Invalid DefaultMemberAttribute prolog");
                var name = blob.ReadSerializedString();
                if (blob.ReadUInt16() != 0 || blob.RemainingBytes != 0)
                    throw new BadImageFormatException("Invalid DefaultMemberAttribute arguments");
                return name;
            }
            var baseType = reader.GetTypeDefinition(current.Handle).BaseType;
            if (baseType.IsNil || !_publicTypeCatalog.TryResolveDefinition(reader, baseType, out current, current.DefinitionPath))
                break;
        }
        return null;
    }

    private void AddIndexedProperty(
        Class owner,
        PropertyAccessors accessors,
        bool canWrite,
        bool isOperator,
        NameTable names,
        SignatureDecoder signatures,
        GenericContext context,
        Action<Function, MethodDefinitionHandle, GenericContext> reconcileOverride)
    {
        if (!accessors.Getter.IsNil)
        {
            var getter = _md.GetMethodDefinition(accessors.Getter);
            if (IsPublicOrProtected(getter.Attributes))
            {
                var sig = getter.DecodeProjectedSignature(signatures, context with { Method = accessors.Getter });
                var function = new Function
                {
                    Name = names.String(isOperator ? "get" : _md.GetString(getter.Name)),
                    Flags = Flags.Callable(getter.Attributes, CallableModality(getter.Attributes), kotlinFlags: isOperator ? 2 : 0),
                    ReturnType = ProjectReturn(
                        accessors.Getter,
                        getter,
                        sig.ReturnType,
                        names,
                        signatures,
                        context with { Method = accessors.Getter }),
                    ValueParameter = { Parameters(accessors.Getter, getter, sig.ParameterTypes, names, signatures, context) },
                };
                reconcileOverride(function, accessors.Getter, context with { Method = accessors.Getter });
                AttachMethodKey(function, names, context.Type, accessors.Getter);
                ApplySourceFunctionPriority(function,
                    _attrs.KotlinMemberFlags(accessors.Getter), names);
                owner.Function.Add(function);
            }
        }
        if (canWrite && !accessors.Setter.IsNil)
        {
            var setter = _md.GetMethodDefinition(accessors.Setter);
            var setterContext = context with { Method = accessors.Setter };
            var sig = setter.DecodeProjectedSignature(signatures, setterContext);
            var function = new Function
            {
                Name = names.String(isOperator ? "set" : _md.GetString(setter.Name)),
                Flags = Flags.Callable(setter.Attributes, CallableModality(setter.Attributes), kotlinFlags: isOperator ? 2 : 0),
                ReturnType = signatures.NamedType("kotlin.Unit"),
                ValueParameter = { Parameters(accessors.Setter, setter, sig.ParameterTypes, names, signatures, setterContext) },
            };
            reconcileOverride(function, accessors.Setter, setterContext);
            AttachMethodKey(function, names, context.Type, accessors.Setter);
            ApplySourceFunctionPriority(function,
                _attrs.KotlinMemberFlags(accessors.Setter), names);
            owner.Function.Add(function);
        }
    }

    private KType ProjectReturn(
        MethodDefinitionHandle methodHandle,
        MethodDefinition method,
        KType physical,
        NameTable names,
        SignatureDecoder signatures,
        GenericContext context,
        MetadataReader? declarationReader = null)
    {
        var reader = declarationReader ?? _md;
        var attrs = signatures.Attributes;
        var returnHandle = method.GetParameters()
            .FirstOrDefault(h => reader.GetParameter(h).SequenceNumber == 0);
        // A CLR ref return is consumed as a Kotlin value by default. The
        // explicit byref(call()) marker retains lvalue identity at the call
        // site; advertising ClrRef<T> as the ordinary return type instead
        // makes delegated `by byref(...)` expose ClrRef<T> as its value.
        if (signatures.ByRefElement(physical) is { } element)
            physical = element;
        var suspend = (attrs.KotlinMemberFlags(methodHandle) & (int)MemberFlags.Suspend) != 0;
        if (suspend)
        {
            var logical = attrs.KotlinSuspendResult(methodHandle)
                ?? throw new InvalidDataException(
                    $"suspend MethodDef '{reader.GetString(method.Name)}' has no trusted logical-result carrier");
            return ProjectSemanticType(attrs, returnHandle, logical, signatures);
        }
        if (!IsCurrentAssembly(reader))
            return ProjectInheritedType(reader, returnHandle, physical, methodHandle, signatures, flowContract: true);
        return ProjectType(
            returnHandle,
            physical,
            methodHandle,
            names,
            signatures,
            context,
            flowContract: true);
    }

    // RESTORE THE PRE-ERASURE SUPERTYPE EDGES (#86). A supertype argument is a reified argument and erases with the
    // rest — `class E : Sink<Int?>` emits `Sink<object>` — and unlike a member slot the EDGE has no per-slot
    // attribute to carry its Kotlin type. Left erased, a consumer re-imports `E : Sink<Any?>` and `val s:
    // Sink<Int?> = E()` no longer compiles: a Kotlin SOURCE break, which is the one thing an internal
    // representation decision may not spend. The producer therefore states the edges it erased on a type-level
    // type hierarchy metadata, and they are put back here.
    //
    // The base edge has one declaration-owned role, independent of its physical classifier or generic arity.
    // Restore it in that role: nullable representation frames can add CLR parameters, and an authoritative Kotlin
    // base must not be discarded because its argument count differs from the physical TypeSpec.
    // Interface corrections match by Kotlin classifier identity, not position or physical arity: projection drops
    // non-generic shadows and collapses the `IComparable` bridge, so a physical interface index would line up with
    // nothing. Only recorded corrections replace these interfaces; untouched edges retain their normal projection.
    //
    // A TYPE-PARAMETER BOUND is the same fact one level down and rides the same carrier's `bounds`. `class Box<T :
    // Sink<Int?>>` constrains T to a physical `Sink<object>`, so a consumer that re-derived the bound from the CLR
    // constraint would either weaken it to `Sink<Any?>` or, as it did, publish no bound at all and let
    // `Box<BadSink>` compile and then fail to LOAD. Restored here, the frontend rejects the bad argument where the
    // author wrote it. Keyed by parameter INDEX — a type's own parameter list IS a transcription of the metadata's,
    // unlike its supertype list — and restored as the complete source list. The CLR rows are an erased physical
    // approximation of that same list, so retaining any of them beside the carrier can publish a false stronger bound.
    // CLR GenericParam flags provide the variance unless a source delta exists: classes cannot express source
    // variance on CLR, and a physical interface signature may require an invariant parameter as well.
    private void RestoreErasedSupertypes(TypeHierarchyMetadata? hierarchy, Class result, SignatureDecoder signatures,
        IReadOnlySet<int> capturedSourceIndices, int? projectedBaseIndex)
    {
        if (hierarchy is null) return;
        var pre = new List<KType>();
        if (hierarchy.Base is { } parent)
        {
            var sourceBase = signatures.FromTypeNode(parent);
            if (projectedBaseIndex is int index) result.Supertype[index] = sourceBase;
            else result.Supertype.Insert(0, sourceBase);
        }
        if (!hierarchy.Interfaces.IsDefaultOrEmpty)
            foreach (var edge in hierarchy.Interfaces)
            {
                var source = signatures.FromTypeNode(edge);
                if (!signatures.IsCompilerOwnedSlotCarrier(source)) pre.Add(source);
            }
        RestoreErasedBounds(hierarchy, result, signatures, capturedSourceIndices);
        RestoreKotlinVariances(hierarchy, result, capturedSourceIndices);
        if (pre.Count == 0) return;
        for (var i = 0; i < result.Supertype.Count; i++)
        {
            var cur = result.Supertype[i];
            if (!cur.HasClassName) continue;
            var match = pre.FirstOrDefault(p => p.HasClassName && p.ClassName == cur.ClassName);
            if (match is not null) result.Supertype[i] = match;
        }
        // A physical projection can collapse a generic interface into its non-generic CLR face. That face is
        // deliberately absent from the Kotlin projection, so restore its declaration-owned source edge as well.
        foreach (var source in pre)
            if (source.HasClassName && !result.Supertype.Any(current => current.HasClassName
                    && current.ClassName == source.ClassName))
                result.Supertype.Add(source);
    }

    private static void RestoreErasedBounds(TypeHierarchyMetadata hierarchy, Class result,
        SignatureDecoder signatures, IReadOnlySet<int> capturedSourceIndices)
    {
        if (hierarchy.Bounds is not { } bounds) return;
        foreach (var (index, restoredNodes) in bounds)
        {
            // Empty is an explicit source fact, not an absent carrier: replace any physical-only bounds too.
            // Carrier keys are Kotlin source indices, not positions in the CLR
            // enclosing prefix (which may include nullable companion slots).
            // Exclude precisely the source declarations owned by the outer class.
            if (capturedSourceIndices.Contains(index)) continue;
            var parameter = result.TypeParameter.FirstOrDefault(p => p.Id == index)
                ?? throw new InvalidDataException("[KotlinTypeMetadata] bound index has no projected source parameter");
            var restored = restoredNodes.Select(signatures.FromTypeNode).ToArray();
            // NullableGenericErasure records the parameter's WHOLE source constraint list when any constraint moves.
            // The CLR rows are only its physical approximation: merging leaves an erased `object` row beside a
            // restored `T?` and publishes the stronger, false Kotlin bound `E : Any, T?`. Replace the parameter as
            // one semantic unit so the KLIB surface is exactly the producer-authored list.
            parameter.UpperBound.Clear();
            parameter.UpperBound.Add(restored);
        }
    }

    private static void RestoreKotlinVariances(TypeHierarchyMetadata hierarchy, Class result,
        IReadOnlySet<int> capturedSourceIndices)
    {
        if (hierarchy.Variances is not { } variances) return;
        foreach (var (index, direction) in variances)
        {
            if (capturedSourceIndices.Contains(index)) continue;
            var parameter = result.TypeParameter.FirstOrDefault(candidate => candidate.Id == index)
                ?? throw new InvalidDataException("[KotlinTypeMetadata] variance index has no projected source parameter");
            parameter.Variance = direction == "out" ? TypeParameter.Types.Variance.Out : TypeParameter.Types.Variance.In;
        }
    }

    private static KType ProjectSemanticReturn(MetadataReader reader, MethodDefinition method,
        TypeNode semantic, SignatureDecoder signatures)
    {
        var slot = method.GetParameters().FirstOrDefault(h => reader.GetParameter(h).SequenceNumber == 0);
        return ProjectSemanticType(signatures.Attributes, slot, semantic, signatures);
    }

    private static KType ProjectSemanticType(MetadataAttributes attrs, EntityHandle slot,
        TypeNode semantic, SignatureDecoder signatures) =>
        signatures.ApplyFunctionTypeRoles(attrs.Slot(slot), signatures.FromTypeNode(semantic));

    private KType ProjectType(
        EntityHandle slot,
        KType physical,
        EntityHandle contextOwner,
        NameTable names,
        SignatureDecoder signatures,
        GenericContext context,
        bool flowContract = false)
        => ProjectSlot(_attrs, slot, physical, NullableContext(contextOwner), signatures, flowContract,
            valueOwnerParameters: ValueOwnerParameters(context));

    private static KType ProjectSlot(MetadataAttributes attrs, EntityHandle slot, KType physical, byte contextByte,
        SignatureDecoder signatures, bool flowContract, bool outerNullabilityOnly = false,
        SignatureDecoder? argumentSignatures = null, bool preserveDecodedNullable = false,
        IReadOnlySet<int>? valueOwnerParameters = null, ImmutableArray<KType> ownerArguments = default)
    {
        var facts = attrs.Slot(slot);
        var result = facts switch
        {
            { Exact: { } exact } => signatures.FromTypeNode(exact),
            { SuspendFunction: { } suspend } => signatures.FromTypeNode(suspend),
            { Erased: { } erased } => signatures.FromTypeNode(StripOuterNullability(erased, signatures)),
            { Bottom: true } => signatures.NamedType("kotlin.Nothing"),
            _ => physical,
        };
        result = signatures.ApplyFunctionTypeRoles(facts, result);
        var bytes = attrs.Nullability(slot);
        // A Kotlin slot defaults to non-null; a native signature is read as
        // CLR metadata even when a neighboring TypeDef has Kotlin ABI.
        if (signatures.ProjectsKotlinAbi && contextByte == 0)
            contextByte = 1;
        result = facts switch
        {
            // This carrier is the exact source type and therefore owns every
            // nullable wrapper in its subtree.
            { Exact: not null } => result,
            // These carriers own the function/nested-generic shape while the
            // declaration slot's NRT byte owns its outer nullability. For
            // DotKt, a missing NRT byte is handled above as Kotlin non-null.
            { SuspendFunction: not null } or { Erased: not null }
                => signatures.ApplyOuterNullability(result, bytes, contextByte),
            _ when outerNullabilityOnly => (argumentSignatures ?? signatures).ApplyOuterNullability(result, bytes, contextByte, valueOwnerParameters),
            _ => signatures.ApplyNullability(result, bytes, contextByte, preserveDecodedNullable, valueOwnerParameters),
        };
        // A Kotlin type override is decoded in its declaring owner's frame. The physical fallback
        // has already been closed by the caller; substituting it again could capture a caller variable.
        if (!ownerArguments.IsDefaultOrEmpty && facts is ({ Exact: not null } or { SuspendFunction: not null } or { Erased: not null }))
            result = SubstituteTypeParameters(result, ownerArguments);
        if (flowContract && attrs.Has(slot, MetadataAttributes.MaybeNull, requireTrust: false))
            result = signatures.AsPlatform(result);
        else if (flowContract && attrs.Has(slot, MetadataAttributes.NotNull, requireTrust: false))
            result = signatures.AsNonNull(result);
        return result;
    }

    // The erased view's outer `?` normally rides the slot's NRT byte, so it is stripped here
    // and re-applied from that byte. A VALUE inner cannot use that channel at all: an NRT byte array describes
    // REFERENCE nodes only, and `Int` contributes none, so a stripped `Int?` comes back as a non-null `Int`. Where the
    // byte cannot carry it, the carrier keeps it — an erasure bridge's `object` slot over a declared `Int?` is exactly
    // that shape.
    private static TypeNode StripOuterNullability(TypeNode type, SignatureDecoder signatures) => type switch
    {
        TypeNode.Nullable n when signatures.ConsumesOuterNullability(n.Of) => n.Of,
        TypeNode.Oblivious o => o.Of,
        _ => type,
    };

    private byte NullableContext(EntityHandle owner)
    {
        var current = owner;
        while (!current.IsNil)
        {
            if (_attrs.Byte(current, MetadataAttributes.NullableContext, requireTrust: false) is byte b) return b;
            current = current.Kind switch
            {
                HandleKind.MethodDefinition => _md.GetMethodDefinition((MethodDefinitionHandle)current).GetDeclaringType(),
                HandleKind.TypeDefinition => _md.GetTypeDefinition((TypeDefinitionHandle)current).GetDeclaringType(),
                _ => default,
            };
        }
        return 0;
    }

    private void ValidateCompanionExtensionPhysicalMembers(TypeDefinitionHandle handle, TypeDefinition def)
    {
        var isFileFacade = _attrs.TypeFacts(handle)?.Role == KotlinTypeRole.FileFacade;
        foreach (var methodHandle in def.GetMethods())
        {
            if (_attrs.Member(methodHandle)?.CompanionExtension is null) continue;
            var method = _md.GetMethodDefinition(methodHandle);
            if (!isFileFacade ||
                (method.Attributes & MethodAttributes.Static) == 0)
                throw new InvalidDataException(
                    "[KotlinMemberMetadata] companion extension must annotate a static method on a Kotlin file facade");
            if ((method.Attributes & MethodAttributes.SpecialName) != 0)
                throw new InvalidDataException(
                    "[KotlinMemberMetadata] companion extension must annotate an ordinary static method");
        }
        foreach (var fieldHandle in def.GetFields())
        {
            if (_attrs.Member(fieldHandle)?.CompanionExtension is null) continue;
            if (!isFileFacade ||
                (_md.GetFieldDefinition(fieldHandle).Attributes & FieldAttributes.Static) == 0)
                throw new InvalidDataException(
                    "[KotlinMemberMetadata] companion extension must annotate a static field on a Kotlin file facade");
        }
    }

    /// The Kotlin type a declaration is associated with when it is a Kotlin 2.4 COMPANION EXTENSION
    /// (`companion fun C.foo()`, `companion val C.bar`), or null when it is not one.
    ///
    /// The frontend drops a companion extension's receiver parameter, so the emitted member carries no physical trace
    /// of the association. The residual Member record supplies it only where the standard CLR graph does not.

    private sealed record CompanionExtensionInfo(KType Receiver, string Name);

    private CompanionExtensionInfo? CompanionExtension(
        EntityHandle slot, SignatureDecoder signatures, string expectedKind)
    {
        if (_attrs.Member(slot)?.CompanionExtension is not { } payload) return null;
        if (payload.Kind != expectedKind)
            throw new InvalidDataException("[KotlinMemberMetadata] companion extension role does not match the selected member");
        return new CompanionExtensionInfo(
            signatures.FromTypeNode(payload.Receiver),
            payload.Name);
    }

    private void PromoteReceiver(
        MethodDefinitionHandle handle,
        MethodDefinition method,
        Function function,
        bool recognizeClrExtension = true)
    {
        if (function.ValueParameter.Count == 0) return;
        var isReceiver =
            (recognizeClrExtension &&
                _attrs.Has(handle, "System.Runtime.CompilerServices.ExtensionAttribute", requireTrust: false)) ||
            HasKotlinExtensionReceiver(handle);
        if (!isReceiver) return;
        function.ReceiverType = function.ValueParameter[0].Type;
        function.ValueParameter.RemoveAt(0);
    }

    private void PromoteContextParameters(MethodDefinition method, Function function)
    {
        var physical = method.GetParameters()
            .Select(h => (Handle: h, Row: _md.GetParameter(h)))
            .Where(x => x.Row.SequenceNumber > 0)
            .OrderBy(x => x.Row.SequenceNumber)
            .ToList();
        for (var i = physical.Count - 1; i >= 0; i--)
        {
            if (_attrs.SlotRole(physical[i].Handle) != DeclarationSlotRole.ContextParameter)
                continue;
            function.ContextParameter.Insert(0, function.ValueParameter[i]);
            function.ValueParameter.RemoveAt(i);
        }
    }

    private int ClassName(TypeDefinitionHandle handle, NameTable names)
    {
        var (package, chain) = KotlinDefinitionPath(handle);
        return names.Class(package, chain, SignatureDecoderSeeds.ClassifierAssembly(_md));
    }

    private (string Package, IReadOnlyList<string> Chain) KotlinDefinitionPath(TypeDefinitionHandle handle)
        => SignatureDecoderSeeds.DefinitionKotlinPath(_md, _arityNames, handle);

    private int CompanionClassName(
        TypeDefinitionHandle handle,
        NameTable names,
        string sourceName = "Companion")
    {
        if (_semanticOwnerNames.TryGetValue(handle, out var semanticOwner))
        {
            var semanticPackage = SignatureDecoderSeeds.DefinitionKotlinPackage(_md, handle);
            var classPart = string.IsNullOrEmpty(semanticPackage)
                ? semanticOwner
                : semanticOwner.StartsWith(semanticPackage + ".", StringComparison.Ordinal)
                    ? semanticOwner[(semanticPackage.Length + 1)..]
                    : throw new InvalidDataException(
                        $"semantic companion owner '{semanticOwner}' is outside Kotlin package '{semanticPackage}'");
            return names.Class(
                semanticPackage,
                classPart.Split('.', StringSplitOptions.None).Append(sourceName),
                SignatureDecoderSeeds.ClassifierAssembly(_md));
        }
        var (package, chain) = KotlinDefinitionPath(handle);
        return names.Class(package, chain.Append(sourceName), SignatureDecoderSeeds.ClassifierAssembly(_md));
    }

    private IReadOnlyDictionary<TypeDefinitionHandle, int> SemanticCompanionTypeNames(NameTable names) =>
        _liftedCompanions.ToDictionary(
            association => association.Value,
            association => CompanionClassName(
                association.Key, names, _companionCarriers[association.Value].Name));

    private int SemanticClassName(TypeDefinitionHandle handle, NameTable names, string semanticName)
    {
        var package = SignatureDecoderSeeds.DefinitionKotlinPackage(_md, handle);
        var classPart = string.IsNullOrEmpty(package)
            ? semanticName
            : semanticName.StartsWith(package + ".", StringComparison.Ordinal)
                ? semanticName[(package.Length + 1)..]
                : throw new InvalidDataException(
                    $"semantic companion owner '{semanticName}' is outside Kotlin package '{package}'");
        var chain = classPart.Split('.', StringSplitOptions.None);
        if (chain.Length == 0)
            throw new InvalidDataException($"semantic companion owner '{semanticName}' has no class name");
        return names.Class(package, chain, SignatureDecoderSeeds.ClassifierAssembly(_md));
    }

    private string KotlinFullName(TypeDefinitionHandle handle)
    {
        var (package, chain) = KotlinDefinitionPath(handle);
        return string.Join(".", chain.Prepend(package).Where(x => !string.IsNullOrEmpty(x)));
    }

    private static int CallableModality(MethodAttributes attrs) =>
        (attrs & MethodAttributes.Abstract) != 0 ? 2
        : (attrs & MethodAttributes.Virtual) != 0 && (attrs & MethodAttributes.Final) == 0 ? 1 : 0;

    private IEnumerable<ValueParameter> Parameters(
        MethodDefinitionHandle methodHandle,
        MethodDefinition method,
        ImmutableArray<KType> types,
        NameTable names,
        SignatureDecoder signatures,
        GenericContext context,
        IReadOnlyList<TypeNode>? semanticTypes = null,
        int hiddenTrailingParameters = 0)
    {
        if (semanticTypes is not null && semanticTypes.Count + hiddenTrailingParameters != types.Length)
            throw new InvalidDataException(
                $"[KotlinDeclarationIdentity] signature parameter count does not match '{_md.GetString(method.Name)}'");
        var rows = method.GetParameters().Select(h => (Handle: h, Row: _md.GetParameter(h)))
            .Where(p => p.Row.SequenceNumber > 0).ToDictionary(p => p.Row.SequenceNumber);
        var visibleCount = semanticTypes?.Count ?? types.Length;
        for (var i = 0; i < visibleCount; i++)
        {
            if (!rows.TryGetValue(i + 1, out var entry))
            {
                // ECMA-335 permits a signature parameter without a Param row.
                // Synthesized delegates emitted by ilemit use that compact
                // form. The signature is authoritative; only the optional
                // name/attributes are absent.
                yield return new ValueParameter
                {
                    Name = names.String($"arg{i}"),
                    Type = semanticTypes is null
                        ? ProjectType(default(EntityHandle), types[i], methodHandle, names, signatures, context)
                        : signatures.FromTypeNode(semanticTypes[i]),
                };
                continue;
            }
            var row = entry.Row;
            var name = row.Name.IsNil ? $"arg{i}" : _md.GetString(row.Name);
            var projected = semanticTypes is null
                ? ProjectType(entry.Handle, types[i], methodHandle, names, signatures, context)
                : ProjectSemanticType(_attrs, entry.Handle, semanticTypes[i], signatures);
            var flags = (row.Attributes & (ParameterAttributes.Optional | ParameterAttributes.HasDefault)) != 0 ||
                _attrs.Has(entry.Handle, CompilerCarrierCatalog.Default) ? 1 << 1 : 0;
            var value = new ValueParameter
            {
                Name = names.String(string.IsNullOrEmpty(name) ? $"arg{i}" : name),
                Type = projected,
                Flags = flags,
            };
            if (_attrs.Has(entry.Handle, "System.ParamArrayAttribute", requireTrust: false) &&
                signatures.ArrayElement(projected) is { } element)
                value.VarargElementType = element;
            yield return value;
        }
    }

    private string FullName(TypeDefinition def, string? simpleName = null)
    {
        var ns = _md.GetString(def.Namespace);
        var name = simpleName ?? _md.GetString(def.Name);
        return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    }

    private string MetadataTypeName(TypeDefinitionHandle handle)
    {
        var chain = new Stack<string>();
        var current = handle;
        string package = "";
        while (!current.IsNil)
        {
            var def = _md.GetTypeDefinition(current);
            // The owner annotation carries the CLR identity stem; generic arity is already represented by the KLIB
            // classifier's type parameters and the BIR TypeNode arguments. Retaining `` `N`` here makes ilemit append
            // arity a second time (`Signal`1`1), so keep only the metadata-name stem.
            chain.Push(StripArity(_md.GetString(def.Name)));
            var parent = def.GetDeclaringType();
            if (parent.IsNil) package = _md.GetString(def.Namespace);
            current = parent;
        }
        var name = string.Join("+", chain);
        return string.IsNullOrEmpty(package) ? name : package + "." + name;
    }

    // The exact ECMA-335 TypeDef identity. Unlike MetadataTypeName, this retains each nested segment's own `N arity;
    // a flattened Kotlin argument vector cannot distinguish Outer`1+Leaf`1 from Outer+Leaf`2 by itself.
    private string ExactMetadataTypeName(TypeDefinitionHandle handle) => ExactMetadataTypeName(_md, handle);

    private static string ExactMetadataTypeName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var chain = new Stack<string>();
        var current = handle;
        string package = "";
        while (!current.IsNil)
        {
            var def = reader.GetTypeDefinition(current);
            chain.Push(reader.GetString(def.Name));
            var parent = def.GetDeclaringType();
            if (parent.IsNil) package = reader.GetString(def.Namespace);
            current = parent;
        }
        var name = string.Join("+", chain);
        return string.IsNullOrEmpty(package) ? name : package + "." + name;
    }

    private static bool IsPublicOrProtected(MethodAttributes attrs) =>
        (attrs & MethodAttributes.MemberAccessMask) is MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem;
    private static bool IsPublicOrProtected(FieldAttributes attrs) =>
        (attrs & FieldAttributes.FieldAccessMask) is FieldAttributes.Public or FieldAttributes.Family or FieldAttributes.FamORAssem;
    private bool IsSystemType(EntityHandle handle, string ns, string name)
    {
        if (handle.IsNil) return false;
        return handle.Kind switch
        {
            HandleKind.TypeReference => IsReference(_md.GetTypeReference((TypeReferenceHandle)handle)),
            HandleKind.TypeDefinition => IsDefinition(_md.GetTypeDefinition((TypeDefinitionHandle)handle)),
            _ => false,
        };
        bool IsReference(TypeReference t) => _md.GetString(t.Namespace) == ns && _md.GetString(t.Name) == name;
        bool IsDefinition(TypeDefinition t) => _md.GetString(t.Namespace) == ns && _md.GetString(t.Name) == name;
    }

    private bool IsExactSystemFlagsEnum(TypeDefinitionHandle handle, TypeDefinition definition)
    {
        if (!_publicTypeCatalog.TryResolveDefinition(
                _md, definition.BaseType, out var enumBase, _definitionPath) ||
            !IsTargetCoreLibraryEnum(enumBase) ||
            !HasSupportedEnumStorage(definition))
            return false;
        var flags = _attrs.AttributeTypes(handle, "System.FlagsAttribute");
        if (flags.Count == 0) return false;
        if (flags.Count != 1)
            throw new InvalidDataException(
                $"enum '{MetadataTypeName(handle)}' carries duplicate System.FlagsAttribute applications");
        if (!_publicTypeCatalog.TryResolveDefinition(_md, flags[0], out var flagsType, _definitionPath) ||
            !IsResolvedSystemType(flagsType, "FlagsAttribute"))
            return false;
        return StringComparer.Ordinal.Equals(enumBase.DefinitionPath, flagsType.DefinitionPath);

        bool IsTargetCoreLibraryEnum(ResolvedTypeDefinition resolvedEnum)
        {
            if (!IsResolvedSystemType(resolvedEnum, "Enum")) return false;
            var enumDefinition = resolvedEnum.Reader.GetTypeDefinition(resolvedEnum.Handle);
            if (!_publicTypeCatalog.TryResolveDefinition(
                    resolvedEnum.Reader, enumDefinition.BaseType, out var valueType, resolvedEnum.DefinitionPath) ||
                !IsResolvedSystemType(valueType, "ValueType") ||
                !StringComparer.Ordinal.Equals(resolvedEnum.DefinitionPath, valueType.DefinitionPath))
                return false;
            var valueDefinition = valueType.Reader.GetTypeDefinition(valueType.Handle);
            if (!_publicTypeCatalog.TryResolveDefinition(
                    valueType.Reader, valueDefinition.BaseType, out var objectType, valueType.DefinitionPath) ||
                !IsResolvedSystemType(objectType, "Object") ||
                !StringComparer.Ordinal.Equals(resolvedEnum.DefinitionPath, objectType.DefinitionPath))
                return false;
            return objectType.Reader.GetTypeDefinition(objectType.Handle).BaseType.IsNil;
        }

        bool HasSupportedEnumStorage(TypeDefinition enumDefinition)
        {
            var storage = enumDefinition.GetFields()
                .Select(fieldHandle => _md.GetFieldDefinition(fieldHandle))
                .Where(field => (field.Attributes & FieldAttributes.Static) == 0)
                .ToArray();
            if (storage.Length != 1 || _md.GetString(storage[0].Name) != "value__") return false;
            var signature = _md.GetBlobBytes(storage[0].Signature);
            return signature.Length == 2 && signature[0] == 0x06 && signature[1] is >= 0x04 and <= 0x0b;
        }

        static bool IsResolvedSystemType(ResolvedTypeDefinition resolved, string name)
        {
            var type = resolved.Reader.GetTypeDefinition(resolved.Handle);
            return resolved.Reader.GetString(type.Namespace) == "System" &&
                resolved.Reader.GetString(type.Name) == name;
        }
    }

    private void AddFlagsEnumOperations(
        TypeDefinitionHandle handle,
        Class result,
        NameTable names)
    {
        var self = new KType { ClassName = result.FqName };
        foreach (var parameter in result.TypeParameter)
            self.Argument.Add(new KType.Types.Argument
            {
                Projection = KType.Types.Argument.Types.Projection.Inv,
                Type = new KType { TypeParameter = parameter.Id },
            });

        void Add(string name, string role, int kotlinFlags, bool takesArgument, bool returnsBoolean)
        {
            var nameId = names.String(name);
            var parameters = takesArgument
                ? new[]
                {
                    new ValueParameter
                    {
                        Name = names.String(role == "contains" ? "flag" : "other"),
                        Type = self.Clone(),
                    },
                }
                : Array.Empty<ValueParameter>();
            var collision = result.Function.FirstOrDefault(function =>
                function.Name == nameId &&
                function.TypeParameter.Count == 0 &&
                function.ValueParameter.Count == parameters.Length &&
                function.ValueParameter.Select(parameter => parameter.Type)
                    .SequenceEqual(parameters.Select(parameter => parameter.Type)));
            if (collision is not null)
                throw new InvalidDataException(
                    $"CLR [Flags] enum projection '{MetadataTypeName(handle)}' cannot synthesize '{name}': " +
                    "an actual CLR member has the same complete Kotlin declaration signature");

            var function = new Function
            {
                Name = nameId,
                Flags = Flags.Callable(MethodAttributes.Public, modality: 0, kotlinFlags: kotlinFlags),
                ReturnType = returnsBoolean
                    ? new KType { ClassName = names.Class("kotlin.Boolean") }
                    : self.Clone(),
            };
            function.ValueParameter.Add(parameters);
            function.FunctionAnnotation.Add(ClrFlagsOperationAnnotation(names, role));
            result.Function.Add(function);
        }

        Add("or", "or", kotlinFlags: 1, takesArgument: true, returnsBoolean: false);
        Add("and", "and", kotlinFlags: 1, takesArgument: true, returnsBoolean: false);
        Add("xor", "xor", kotlinFlags: 1, takesArgument: true, returnsBoolean: false);
        Add("inv", "inv", kotlinFlags: 0, takesArgument: false, returnsBoolean: false);
        Add("contains", "contains", kotlinFlags: 2, takesArgument: true, returnsBoolean: true);
    }

    // System.ValueType and System.Enum are physical CLR roots, not classifiers in Kotlin's nominal subtype lattice.
    // csc emits them as rows alongside struct/enum constraints; exposing the rows as KLIB upper bounds makes every
    // otherwise-legal Kotlin value fail frontend checking. bir2cir validates these rows together with the associated
    // GenericParameterAttributes against the actual physical TypeSpec.
    private static bool IsClrPhysicalOnlyConstraint(MetadataReader reader, EntityHandle handle)
    {
        if (handle.IsNil) return false;
        return handle.Kind switch
        {
            HandleKind.TypeReference => MatchReference(reader.GetTypeReference((TypeReferenceHandle)handle)),
            HandleKind.TypeDefinition => MatchDefinition(reader.GetTypeDefinition((TypeDefinitionHandle)handle)),
            HandleKind.TypeSpecification => reader.GetTypeSpecification((TypeSpecificationHandle)handle)
                .DecodeProjectedSignature(ClrPhysicalConstraintTypeProvider.Instance, genericContext: null),
            _ => false,
        };
        bool MatchReference(TypeReference type) => reader.GetString(type.Namespace) == "System" &&
            reader.GetString(type.Name) is "ValueType" or "Enum";
        bool MatchDefinition(TypeDefinition type) => reader.GetString(type.Namespace) == "System" &&
            reader.GetString(type.Name) is "ValueType" or "Enum";
    }

    // One projection policy for class parameters and every callable/accessor path: only Kotlin-nominal rows enter
    // KLIB bounds. CLR-only rows stay authoritative in the DLL and are validated by bir2cir at constructed uses.
    private static IEnumerable<GenericParameterConstraint> KotlinNominalConstraints(
        MetadataReader reader, GenericParameter parameter)
    {
        foreach (var handle in parameter.GetConstraints())
        {
            var constraint = reader.GetGenericParameterConstraint(handle);
            if (!IsClrPhysicalOnlyConstraint(reader, constraint.Type))
                yield return constraint;
        }
    }

    private bool IsAttributeType(TypeDefinitionHandle handle)
    {
        var seen = new HashSet<TypeDefinitionHandle>();
        var current = handle;
        while (!current.IsNil && seen.Add(current))
        {
            var baseType = _md.GetTypeDefinition(current).BaseType;
            if (IsSystemType(baseType, "System", "Attribute")) return true;
            if (baseType.Kind != HandleKind.TypeDefinition) return false;
            current = (TypeDefinitionHandle)baseType;
        }
        return false;
    }
    private static string StripArity(string name) => name.Contains('`') ? name[..name.IndexOf('`')] : name;
}

internal static class Flags
{
    public const int DeclarationMember = 0;
    public const int FakeOverride = 1;
    public const int NotDefaultAccessor = 1 << 6;

    // metadata.proto: hasAnnotations(1), visibility(3), modality(2), then class kind/member kind.
    public static int Declaration(int modality, int kind, bool isValue = false, bool isFun = false,
        bool hasEnumEntries = false, bool isInner = false, bool isData = false) =>
        6 | (modality << 4) | (kind << 6)
        | (isInner ? 1 << 9 : 0) | (isValue ? 1 << 13 : 0) | (isFun ? 1 << 14 : 0)
        | (hasEnumEntries ? 1 << 15 : 0) | (isData ? 1 << 10 : 0);
    public static int Callable(MethodAttributes attrs, int modality, int kotlinFlags = 0, bool isInline = false,
        int memberKind = DeclarationMember) =>
        Visibility(attrs) | (((kotlinFlags & (int)MemberFlags.FacadeAbstract) != 0 ? 2 :
            (kotlinFlags & (int)MemberFlags.FacadeOpen) != 0 ? 1 : modality) << 4)
        | (memberKind << 6)
        | ((kotlinFlags & (int)MemberFlags.Operator) != 0 ? 1 << 8 : 0)
        | ((kotlinFlags & (int)MemberFlags.Infix) != 0 ? 1 << 9 : 0)
        | (isInline ? 1 << 10 : 0)
        | ((kotlinFlags & (int)MemberFlags.Suspend) != 0 ? 1 << 13 : 0)
        // Kotlin 2.4 metadata Flags.IS_STATIC_FUNCTION. This is a frontend fact
        // present in ECMA-335 MethodAttributes, not a CLR call-shape decision.
        | ((attrs & MethodAttributes.Static) != 0 ? 1 << 18 : 0);
    public static int Visibility(MethodAttributes attrs) =>
        (attrs & MethodAttributes.MemberAccessMask) == MethodAttributes.Public ? 6 : 4; // PUBLIC=3, PROTECTED=2
    // Ordinary CLR constructors have no Kotlin primary-constructor semantics.
    // Only an explicit source fact (or the annotation constructor model) is primary.
    public static int Constructor(MethodAttributes attrs, bool primary) => Visibility(attrs) | (primary ? 0 : 1 << 4);
    public static int AsProtected(int flags) => (flags & ~0xE) | 4;
    public static int AsOpen(int flags) => (flags & ~(3 << 4)) | (1 << 4);

    public static bool IsStaticFunction(int flags) => (flags & (1 << 18)) != 0;
    public static int Property(MethodAttributes attrs, bool canWrite, bool isStatic,
        int memberKind = DeclarationMember) =>
        Visibility(attrs) | (((attrs & MethodAttributes.Abstract) != 0 ? 2
            : (attrs & MethodAttributes.Virtual) != 0 && (attrs & MethodAttributes.Final) == 0 ? 1 : 0) << 4)
        | (memberKind << 6)
        | (canWrite ? 1 << 8 : 0) | 1 << 9 | (canWrite ? 1 << 10 : 0)
        | (isStatic ? 1 << 19 : 0);
    public static int Property(FieldAttributes attrs, bool canWrite) =>
        ((attrs & FieldAttributes.FieldAccessMask) == FieldAttributes.Public ? 6 : 4)
        | (canWrite ? 1 << 8 : 0) | 1 << 9 | (canWrite ? 1 << 10 : 0)
        | ((attrs & FieldAttributes.Static) != 0 ? 1 << 19 : 0);
    // metadata.proto accessor flags: declaration prefix + IS_NOT_DEFAULT.
    // dll2klib only writes an accessor record when an actual CLR accessor
    // method exists; an omitted record is the standard default-accessor form.
    public static int Accessor(MethodAttributes attrs) =>
        Visibility(attrs)
        | (((attrs & MethodAttributes.Abstract) != 0 ? 2
            : (attrs & MethodAttributes.Virtual) != 0 && (attrs & MethodAttributes.Final) == 0 ? 1 : 0) << 4)
        | NotDefaultAccessor;
}

internal sealed class NameTable
{
    private readonly Dictionary<string, int> _strings = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Parent, int Short, QualifiedNameTable.Types.QualifiedName.Types.Kind Kind, string? Assembly), int> _qualified = new();
    private readonly Dictionary<int, string> _classNames = new();
    private readonly List<int> _classifierAuthorities = new();
    public StringTable Strings { get; } = new();
    public QualifiedNameTable QualifiedNames { get; } = new();
    public IReadOnlyList<int> ClassifierAuthorities => _classifierAuthorities;

    public int String(string value)
    {
        if (_strings.TryGetValue(value, out var id)) return id;
        id = Strings.String.Count;
        Strings.String.Add(value);
        _strings.Add(value, id);
        return id;
    }

    public int Package(string fqName)
    {
        var parent = -1;
        if (string.IsNullOrEmpty(fqName)) return parent;
        foreach (var part in fqName.Split('.'))
            parent = Qualified(parent, String(part), QualifiedNameTable.Types.QualifiedName.Types.Kind.Package);
        return parent;
    }

    public int Class(string fqName, string? declaringAssembly = null)
    {
        var dot = fqName.LastIndexOf('.');
        var package = dot < 0 ? "" : fqName[..dot];
        var simple = dot < 0 ? fqName : fqName[(dot + 1)..];
        var id = Qualified(Package(package), String(simple), QualifiedNameTable.Types.QualifiedName.Types.Kind.Class, declaringAssembly);
        _classNames[id] = fqName;
        return id;
    }

    public int Class(string package, IEnumerable<string> nestedNames, string? declaringAssembly = null)
    {
        var parent = Package(package);
        var full = package;
        foreach (var name in nestedNames)
        {
            parent = Qualified(parent, String(name), QualifiedNameTable.Types.QualifiedName.Types.Kind.Class, declaringAssembly);
            full = string.IsNullOrEmpty(full) ? name : full + "." + name;
            _classNames[parent] = full;
        }
        return parent;
    }

    public string? ClassName(int id) => _classNames.GetValueOrDefault(id);
    public string StringValue(int id) => Strings.String[id];

    private int Qualified(int parent, int shortName, QualifiedNameTable.Types.QualifiedName.Types.Kind kind, string? assembly = null)
    {
        var key = (parent, shortName, kind, assembly);
        if (_qualified.TryGetValue(key, out var id)) return id;
        id = QualifiedNames.QualifiedName.Count;
        QualifiedNames.QualifiedName.Add(new QualifiedNameTable.Types.QualifiedName
        {
            ParentQualifiedName = parent,
            ShortName = shortName,
            Kind = kind,
        });
        _qualified.Add(key, id);
        if (assembly is not null)
        {
            _classifierAuthorities.Add(id);
            _classifierAuthorities.Add(String(assembly));
        }
        return id;
    }
}

// A generic-constraint row may wrap its physical root in custom modifiers (`unmanaged` is encoded as
// `System.ValueType modreq(IsUnmanagedAttribute)`). Decode only enough of a TypeSpec to identify that root; every
// composite form remains nominal, and a modifier preserves the answer of the type it annotates.
internal sealed class ClrPhysicalConstraintTypeProvider : ISignatureTypeProvider<bool, object?>
{
    public static ClrPhysicalConstraintTypeProvider Instance { get; } = new();

    public bool GetArrayType(bool elementType, ArrayShape shape) => false;
    public bool GetByReferenceType(bool elementType) => false;
    public bool GetFunctionPointerType(MethodSignature<bool> signature) => false;
    public bool GetGenericInstantiation(bool genericType, ImmutableArray<bool> typeArguments) => false;
    public bool GetGenericMethodParameter(object? genericContext, int index) => false;
    public bool GetGenericTypeParameter(object? genericContext, int index) => false;
    public bool GetModifiedType(bool modifier, bool unmodifiedType, bool isRequired) => unmodifiedType;
    public bool GetPinnedType(bool elementType) => false;
    public bool GetPointerType(bool elementType) => false;
    public bool GetPrimitiveType(PrimitiveTypeCode typeCode) => false;
    public bool GetSZArrayType(bool elementType) => false;
    public bool GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
        Match(reader.GetString(reader.GetTypeDefinition(handle).Namespace),
            reader.GetString(reader.GetTypeDefinition(handle).Name));
    public bool GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) =>
        Match(reader.GetString(reader.GetTypeReference(handle).Namespace),
            reader.GetString(reader.GetTypeReference(handle).Name));
    public bool GetTypeFromSpecification(MetadataReader reader, object? genericContext,
        TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeProjectedSignature(this, genericContext);

    static bool Match(string ns, string name) => ns == "System" && name is "ValueType" or "Enum";
}

internal sealed record GenericContext(
    TypeDefinitionHandle Type,
    MethodDefinitionHandle Method,
    IReadOnlyDictionary<GenericParameterHandle, int> TypeParameterIds);


// SignatureDecoder is package-local because every KLIB package owns a distinct NameTable and mutable observations
// made while decoding that package. The facts discoverable solely from this assembly's TypeDef table are different:
// they are immutable assembly input. Discover them once and give each decoder its own mutable value-type overlay.
internal sealed record SignatureDecoderSeeds(
    ImmutableDictionary<string, TypeDefinitionHandle> DelegateDefinitions,
    ImmutableHashSet<string> ValueTypeNames)
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MetadataReader,
        Dictionary<TypeDefinitionHandle, TypeDefinitionHandle>> StaticTypeOwners = new();
    // These indexes are immutable per assembly. Do not rescan the full metadata universe per projected signature.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MetadataReader,
        MetadataAttributes> ReaderAttributes = new();
    internal static MetadataAttributes Attributes(MetadataReader reader) =>
        ReaderAttributes.GetValue(reader, value => new MetadataAttributes(value));

    internal static string? ClassifierAssembly(MetadataReader reader) => Attributes(reader).ClassifierAssembly;

    internal static TypeDefinitionHandle StaticTypeSourceOwner(MetadataReader reader, TypeDefinitionHandle physical) =>
        StaticTypeOwners.GetValue(reader, DiscoverStaticTypeOwners).GetValueOrDefault(physical);

    private static Dictionary<TypeDefinitionHandle, TypeDefinitionHandle> DiscoverStaticTypeOwners(MetadataReader reader)
    {
        var attrs = Attributes(reader);
        var carriers = new Dictionary<TypeDefinitionHandle, string>();
        foreach (var handle in reader.TypeDefinitions)
        {
            if (attrs.TypeFacts(handle)?.Statics is { } statics)
                carriers.Add(handle, statics.Owner);
        }
        if (carriers.Count == 0) return [];
        string SourceName(TypeDefinitionHandle handle)
        {
            if (carriers.TryGetValue(handle, out var owner)) return owner;
            if (CompanionReferenceCatalog.DefinitionSourceName(reader, handle) is string companion)
                return companion;
            var definition = reader.GetTypeDefinition(handle);
            var name = reader.GetString(definition.Name).Split('`')[0];
            var parent = definition.GetDeclaringType();
            var prefix = parent.IsNil ? reader.GetString(definition.Namespace) : SourceName(parent);
            return string.IsNullOrEmpty(prefix) ? name : prefix + "." + name;
        }
        var definitions = reader.TypeDefinitions.Where(handle => !carriers.ContainsKey(handle))
            .GroupBy(SourceName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        // The trusted carrier states its semantic owner explicitly; no physical-name convention is interpreted.
        return carriers.ToDictionary(pair => pair.Key, pair =>
        {
            var owners = definitions.GetValueOrDefault(pair.Value, [])
                .Where(handle => reader.GetTypeDefinition(handle).GetGenericParameters().Count > 0).ToArray();
            if (owners.Length != 1)
                throw new InvalidDataException(
                    $"malformed KotlinStaticCarrier: '{pair.Value}' must identify one generic declaration");
            return owners[0];
        });
    }
    // The Kotlin primitives, plus `kotlin.Unit`: Unit is physically a CLR class, but it is also the name ECMA `void`
    // decodes to, so it holds no NRT byte and takes no annotation. bir2cir's [NullableFlags] writer implements the
    // same rule from the other side. This intentional DotKt deviation is recorded in docs/dotkt-semantics.md § 9.
    private static readonly string[] BuiltInNoNrtTypeNames =
    [
        "kotlin.Unit", "kotlin.Boolean", "kotlin.Char", "kotlin.Byte", "kotlin.UByte",
        "kotlin.Short", "kotlin.UShort", "kotlin.Int", "kotlin.UInt",
        "kotlin.Long", "kotlin.ULong", "kotlin.Float", "kotlin.Double",
        "System.IntPtr", "System.UIntPtr",
    ];

    internal static SignatureDecoderSeeds Discover(MetadataReader md, ArityNames arityNames)
    {
        var delegates = ImmutableDictionary.CreateBuilder<string, TypeDefinitionHandle>(StringComparer.Ordinal);
        var valueTypes = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        valueTypes.UnionWith(BuiltInNoNrtTypeNames);
        foreach (var handle in md.TypeDefinitions)
        {
            var definition = md.GetTypeDefinition(handle);
            if (IsSystemType(md, definition.BaseType, "System", "MulticastDelegate"))
                delegates[DefinitionKotlinName(md, arityNames, handle)] = handle;
            else if (IsSystemType(md, definition.BaseType, "System", "ValueType") ||
                     IsSystemType(md, definition.BaseType, "System", "Enum"))
                valueTypes.Add(arityNames.Full(
                    md.GetString(definition.Namespace), md.GetString(definition.Name)));
        }
        return new SignatureDecoderSeeds(delegates.ToImmutable(), valueTypes.ToImmutable());
    }

    // Generic-static and companion carriers can move a source declaration into a different CLR namespace.
    // Follow their exact owner TypeDefs to the original top-level declaration before splitting the source name.
    internal static string DefinitionKotlinPackage(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var staticOwners = StaticTypeOwners.GetValue(reader, DiscoverStaticTypeOwners);
        var visited = new HashSet<TypeDefinitionHandle>();
        while (visited.Add(handle))
        {
            if (staticOwners.TryGetValue(handle, out var owner))
            {
                handle = owner;
                continue;
            }
            var companionOwner = CompanionReferenceCatalog.DefinitionSourceOwner(reader, handle);
            if (!companionOwner.IsNil)
            {
                handle = companionOwner;
                continue;
            }
            var definition = reader.GetTypeDefinition(handle);
            var parent = definition.GetDeclaringType();
            if (parent.IsNil) return reader.GetString(definition.Namespace);
            handle = parent;
        }
        throw new InvalidDataException("cyclic Kotlin classifier ownership");
    }

    internal static (string Package, IReadOnlyList<string> Names) DefinitionKotlinPath(
        MetadataReader reader,
        ArityNames arityNames,
        TypeDefinitionHandle handle)
    {
        var handles = new Stack<TypeDefinitionHandle>();
        for (var current = handle; !current.IsNil;)
        {
            handles.Push(current);
            current = reader.GetTypeDefinition(current).GetDeclaringType();
        }
        var package = reader.GetString(reader.GetTypeDefinition(handles.Peek()).Namespace);
        var rawScope = package;
        var names = new List<string>();
        var staticOwners = StaticTypeOwners.GetValue(reader, DiscoverStaticTypeOwners);
        foreach (var current in handles)
        {
            var metadataName = reader.GetString(reader.GetTypeDefinition(current).Name);
            if (staticOwners.TryGetValue(current, out var owner))
            {
                var sourceOwner = DefinitionKotlinPath(reader, arityNames, owner);
                package = sourceOwner.Package;
                names = sourceOwner.Names.ToList();
            }
            else if (CompanionReferenceCatalog.DefinitionSourcePath(reader, current) is { } companion)
            {
                // The carrier's trusted association owns its source name, regardless of whether
                // it is nested in its CLR owner or hoisted beside it.
                package = companion.Package;
                names = companion.Classes.ToList();
            }
            else names.Add(arityNames.Simple(rawScope, metadataName));
            rawScope = string.IsNullOrEmpty(rawScope) ? metadataName : rawScope + "." + metadataName;
        }
        return (package, names);
    }

    internal static string DefinitionKotlinName(
        MetadataReader reader,
        ArityNames arityNames,
        TypeDefinitionHandle handle)
    {
        var (package, names) = DefinitionKotlinPath(reader, arityNames, handle);
        return string.Join(".", names.Prepend(package).Where(x => !string.IsNullOrEmpty(x)));
    }

    private static bool IsSystemType(MetadataReader md, EntityHandle handle, string ns, string name)
    {
        if (handle.IsNil) return false;
        return handle.Kind switch
        {
            HandleKind.TypeReference => MatchReference(md.GetTypeReference((TypeReferenceHandle)handle)),
            HandleKind.TypeDefinition => MatchDefinition(md.GetTypeDefinition((TypeDefinitionHandle)handle)),
            _ => false,
        };
        bool MatchReference(TypeReference type) =>
            md.GetString(type.Namespace) == ns && md.GetString(type.Name) == name;
        bool MatchDefinition(TypeDefinition type) =>
            md.GetString(type.Namespace) == ns && md.GetString(type.Name) == name;
    }
}

// An AssemblyScanner projects every visible namespace with a distinct NameTable, but all of those package-local
// decoders read the same referenced assemblies. Keep each referenced PE and its read-only metadata prerequisites open
// for the scanner's lifetime so the first external delegate in every namespace does not reopen and rescan it.
internal sealed class ExternalSignatureDecoderCache : IDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<Source>> _sources = new(StringComparer.Ordinal);
    private readonly string? _inheritedArityClashes;

    internal ExternalSignatureDecoderCache(string? inheritedArityClashes) =>
        _inheritedArityClashes = inheritedArityClashes;

    internal Source Get(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return _sources.GetOrAdd(fullPath,
            key => new Lazy<Source>(() => new Source(key, _inheritedArityClashes))).Value;
    }

    internal Source Get(string path, MetadataReader reader)
    {
        var fullPath = Path.GetFullPath(path);
        // PublicTypeCatalog owns this reader until after AssemblyScanner is disposed. A direct delegate lookup
        // may instead have populated an owned source; only the winning lazy may open an owned PE.
        return _sources.GetOrAdd(fullPath,
            _ => new Lazy<Source>(() => new Source(reader, _inheritedArityClashes))).Value;
    }

    public void Dispose()
    {
        foreach (var source in _sources.Values)
            if (source.IsValueCreated) source.Value.Dispose();
        _sources.Clear();
    }

    internal sealed class Source : IDisposable
    {
        private readonly FileStream? _file;
        private readonly PEReader? _pe;

        internal Source(MetadataReader reader, string? inheritedArityClashes)
        {
            Reader = reader;
            ArityNames = ArityNames.Create(Reader, inheritedArityClashes);
            Attributes = new MetadataAttributes(Reader);
            Seeds = SignatureDecoderSeeds.Discover(Reader, ArityNames);
        }

        internal Source(string path, string? inheritedArityClashes)
        {
            _file = File.OpenRead(path);
            PEReader? pe = null;
            try
            {
                pe = new PEReader(_file, PEStreamOptions.PrefetchMetadata);
                _pe = pe;
                if (!pe.HasMetadata)
                    throw new InvalidDataException(
                        $"delegate catalog target is not a managed PE: {path}");
                Reader = pe.GetMetadataReader();
                ArityNames = ArityNames.Create(Reader, inheritedArityClashes);
                Attributes = new MetadataAttributes(Reader);
                Seeds = SignatureDecoderSeeds.Discover(Reader, ArityNames);
            }
            catch
            {
                pe?.Dispose();
                _file.Dispose();
                throw;
            }
        }

        internal MetadataReader Reader { get; }
        internal MetadataAttributes Attributes { get; }
        internal ArityNames ArityNames { get; }
        internal SignatureDecoderSeeds Seeds { get; }

        public void Dispose()
        {
            _pe?.Dispose();
            _file?.Dispose();
        }
    }
}

internal sealed partial class SignatureDecoder : ISignatureTypeProvider<KType, GenericContext>
{
    private const int SuspendTypeFlag = 1;
    private readonly MetadataReader _md;
    private readonly NameTable _names;
    private readonly MetadataAttributes _attrs;
    private readonly ArityNames _arityNames;
    private readonly DelegateReferenceCatalog _delegateCatalog;
    private readonly CompanionReferenceCatalog _companionCatalog;
    private readonly InnerReferenceCatalog _innerCatalog;
    private readonly ExternalSignatureDecoderCache _externalSignatureDecoders;
    private readonly PublicTypeCatalog _publicTypeCatalog;
    private readonly IReadOnlyDictionary<TypeDefinitionHandle, int> _semanticTypeNames;
    private readonly IReadOnlyDictionary<string, int> _semanticCompanionClassifiers;
    private readonly bool _restoreKotlinCollections;
    private readonly SignatureDecoderSeeds _seeds;
    private SignatureDecoder? _alternateProjection;
    private readonly IReadOnlyDictionary<string, TypeDefinitionHandle> _delegateDefinitions;
    private readonly Dictionary<KType, DelegateCatalogEntry> _externalDelegateTypes =
        new(ReferenceEqualityComparer.Instance);
    // A physical nested companion under a generic CLR owner repeats the owner's type slots on its TypeDef, but its
    // restored Kotlin companion classifier declares no type parameters. Remember the exact open KType object emitted
    // by GetTypeFromDefinition/Reference so GetGenericInstantiation can consume, rather than leak, those physical
    // capture arguments into the semantic KLIB type.
    private readonly HashSet<KType> _semanticCompanionTypes = new(ReferenceEqualityComparer.Instance);
    // A trusted DotKt inner TypeDef re-declares its enclosing CLR generic slots as a leading physical prefix. They are
    // not Kotlin type arguments of the inner classifier; consume that prefix when a signature constructs the type.
    private readonly Dictionary<KType, int[]> _semanticInnerTypes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<KType, NullableRepresentationFrame> _nullableTypeFrames = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, KType> _externalDelegateShapes = new(StringComparer.Ordinal);
    private readonly Dictionary<MetadataReader, SignatureDecoder> _representationDecoders = new(ReferenceEqualityComparer.Instance);
    // The struct-ness oracle for the NRT byte walk, keyed by the PROJECTED name a KType carries. An ECMA signature
    // states value-ness at every occurrence (`ELEMENT_TYPE_VALUETYPE` vs `ELEMENT_TYPE_CLASS`, the `rawTypeKind` the
    // provider callbacks receive), so no cross-assembly resolution is needed: a name observed once as a value type is
    // one everywhere. Seeded with this assembly's own struct/enum definitions and with the Kotlin primitives, so a
    // carrier-built type (which never passes a rawTypeKind) is answered too.
    private readonly IReadOnlySet<string> _seedValueTypeNames;
    private readonly HashSet<string> _observedValueTypeNames = new(StringComparer.Ordinal);

    public SignatureDecoder(
        MetadataReader md,
        NameTable names,
        MetadataAttributes attrs,
        ArityNames arityNames,
        DelegateReferenceCatalog delegateCatalog,
        CompanionReferenceCatalog companionCatalog,
        InnerReferenceCatalog innerCatalog,
        SignatureDecoderSeeds seeds,
        ExternalSignatureDecoderCache externalSignatureDecoders,
        PublicTypeCatalog publicTypeCatalog,
        IReadOnlyDictionary<TypeDefinitionHandle, int>? semanticTypeNames = null,
        bool? kotlinAbi = null)
    {
        _md = md;
        _names = names;
        _attrs = attrs;
        _arityNames = arityNames;
        _delegateCatalog = delegateCatalog;
        _companionCatalog = companionCatalog;
        _innerCatalog = innerCatalog;
        _externalSignatureDecoders = externalSignatureDecoders;
        _publicTypeCatalog = publicTypeCatalog;
        _seeds = seeds;
        _delegateDefinitions = seeds.DelegateDefinitions;
        _seedValueTypeNames = seeds.ValueTypeNames;
        _semanticTypeNames = semanticTypeNames ?? new Dictionary<TypeDefinitionHandle, int>();
        // A producer-relative classifier is tied to this module's companion link, not a reference-set name search.
        _semanticCompanionClassifiers = attrs.CompanionAssociations.ToDictionary(
            association => association.Value.Facts.Owner + ".<companion:" + association.Value.Facts.Name + ">",
            association => DefinitionKotlinClassName(md, association.Key),
            StringComparer.Ordinal);
        _restoreKotlinCollections = kotlinAbi ?? attrs.IsDotKtAssembly;
    }

    internal MetadataAttributes Attributes => _attrs;
    internal bool ProjectsKotlinAbi => _restoreKotlinCollections;

    // The signature provider callbacks lack an owner argument for TypeRefs.
    // Give each projection purpose its own decoder state and share the package
    // name table and immutable assembly indexes.
    internal SignatureDecoder ForDeclaration(TypeDefinitionHandle owner)
    {
        var kotlinAbi = _attrs.OwnsKotlinAbi(owner);
        if (kotlinAbi == ProjectsKotlinAbi) return this;
        return _alternateProjection ??= new SignatureDecoder(
            _md, _names, _attrs, _arityNames, _delegateCatalog, _companionCatalog, _innerCatalog,
            _seeds, _externalSignatureDecoders, _publicTypeCatalog, _semanticTypeNames, kotlinAbi)
        { _alternateProjection = this };
    }

    // Record `type`'s projected name as a value type when — and only when — the signature occurrence STATES
    // `ELEMENT_TYPE_VALUETYPE`. Never on "not Class": SRM passes `SignatureTypeKind.Unknown` for a CUSTOM MODIFIER's
    // type, and a modifier names a REFERENCE marker class (`InAttribute`, `IsExternalInit`, `CallConv*`) — recording
    // one would make that name value-ish for every later occurrence, in an assembly-global name-keyed set.
    private KType MarkValueTypeIfStated(byte rawTypeKind, KType type) =>
        rawTypeKind == (byte)SignatureTypeKind.ValueType ? MarkValueType(type) : type;

    // Record `type`'s projected name as a value type, AFTER any rename (`System.Span` -> `kotlin.clr.Span`), so the
    // recorded key is the one the NRT walk will look up.
    private KType MarkValueType(KType type)
    {
        if (type.HasClassName && _names.ClassName(type.ClassName) is { } name)
            _observedValueTypeNames.Add(name);
        return type;
    }

    private bool IsValueTypeName(string? name) => name is not null &&
        (_seedValueTypeNames.Contains(name) || _observedValueTypeNames.Contains(name));

    public KType GetArrayType(KType elementType, ArrayShape shape) => Array(elementType);
    public KType GetByReferenceType(KType elementType) => ByRef(elementType);
    public KType GetFunctionPointerType(MethodSignature<KType> signature) =>
        throw new InvalidOperationException("Function pointers require the complete native signature projection");
    public KType GetGenericInstantiation(KType genericType, ImmutableArray<KType> typeArguments)
    {
        if (_semanticCompanionTypes.Contains(genericType)) return genericType;
        if (_externalDelegateTypes.TryGetValue(genericType, out var externalDelegate))
        {
            if (externalDelegate.IsCanonicalFunction)
                return Substitute(DecodeExternalDelegate(externalDelegate), typeArguments);
            var nominal = genericType.Clone();
            nominal.Argument.Add(typeArguments.Select(t => new KType.Types.Argument
            {
                Projection = KType.Types.Argument.Types.Projection.Inv,
                Type = t,
            }));
            return nominal;
        }
        var genericName = genericType.HasClassName ? _names.ClassName(genericType.ClassName) : null;
        if (genericName is "System.Nullable" or "System.Nullable1" &&
            typeArguments.Length == 1)
            return Nullable(typeArguments[0]);
        if (genericName == "System.Span" && typeArguments.Length == 1)
        {
            var span = Named("kotlin.clr.Span");
            span.Argument.Add(new KType.Types.Argument
            {
                Projection = KType.Types.Argument.Types.Projection.Inv,
                Type = typeArguments[0].Clone(),
            });
            return MarkValueType(span);
        }
        // CLR nested TypeSpecs flatten an inner class as [outer capture..., own...]. Kotlin metadata flattens the
        // same classifier as [own..., outer...]; preserve every argument and rotate at this representation boundary.
        if (_nullableTypeFrames.TryGetValue(genericType, out var nullableFrame))
        {
            if (typeArguments.Length != nullableFrame.PhysicalArity)
                throw new InvalidDataException("Constructed type disagrees with nullable representation frame");
            typeArguments = Enumerable.Range(0, nullableFrame.SourceArity)
                .Select(nullableFrame.SourcePosition).Select(index => typeArguments[index]).ToImmutableArray();
        }
        IEnumerable<KType> semanticTypeArguments = typeArguments;
        if (_semanticInnerTypes.TryGetValue(genericType, out var semanticArgumentOrder))
        {
            if (semanticArgumentOrder.Length != typeArguments.Length)
                throw new InvalidDataException(
                    $"Kotlin inner type generic shape expects {semanticArgumentOrder.Length} CLR arguments, " +
                    $"but its signature supplies {typeArguments.Length}");
            semanticTypeArguments = semanticArgumentOrder.Select(index => typeArguments[index]);
        }
        var copy = genericType.Clone();
        copy.Argument.Add(semanticTypeArguments.Select(t => new KType.Types.Argument
        {
            Projection = KType.Types.Argument.Types.Projection.Inv,
            Type = t,
        }));
        if (copy.FlexibleUpperBound is { } upper)
            upper.Argument.Add(semanticTypeArguments.Select(t => new KType.Types.Argument
            {
                Projection = KType.Types.Argument.Types.Projection.Inv,
                Type = t.Clone(),
            }));
        return copy;
    }
    public KType GetGenericMethodParameter(GenericContext genericContext, int index)
    {
        var variable = new TypeNode.Tv("method", index);
        var frame = NullableFrameMetadata.MethodFrame(_attrs, genericContext.Method);
        return FromTypeNode(frame?.SemanticVariable(variable) ?? variable);
    }
    public KType GetGenericTypeParameter(GenericContext genericContext, int index)
    {
        var variable = new TypeNode.Tv("type", index);
        var frame = NullableFrameMetadata.TypeFrame(_attrs, genericContext.Type);
        return FromTypeNode(frame?.SemanticVariable(variable) ?? variable);
    }
    public KType GetModifiedType(KType modifier, KType unmodifiedType, bool isRequired) => unmodifiedType;
    public KType GetPinnedType(KType elementType) => elementType;
    public KType GetPointerType(KType elementType)
    {
        var pointer = Named("kotlin.clr.ClrPointer");
        pointer.Argument.Add(new KType.Types.Argument
        {
            Projection = KType.Types.Argument.Types.Projection.Inv,
            Type = elementType,
        });
        return pointer;
    }
    public KType GetPrimitiveType(PrimitiveTypeCode code) => code switch
    {
        PrimitiveTypeCode.Void => Named("kotlin.Unit"),
        PrimitiveTypeCode.Boolean => Named("kotlin.Boolean"),
        PrimitiveTypeCode.Char => Named("kotlin.Char"),
        PrimitiveTypeCode.SByte => Named("kotlin.Byte"),
        PrimitiveTypeCode.Byte => Named("kotlin.UByte"),
        PrimitiveTypeCode.Int16 => Named("kotlin.Short"),
        PrimitiveTypeCode.UInt16 => Named("kotlin.UShort"),
        PrimitiveTypeCode.Int32 => Named("kotlin.Int"),
        PrimitiveTypeCode.UInt32 => Named("kotlin.UInt"),
        PrimitiveTypeCode.Int64 => Named("kotlin.Long"),
        PrimitiveTypeCode.UInt64 => Named("kotlin.ULong"),
        PrimitiveTypeCode.IntPtr => WellKnownNamed("System.IntPtr"),
        PrimitiveTypeCode.UIntPtr => WellKnownNamed("System.UIntPtr"),
        PrimitiveTypeCode.Single => Named("kotlin.Float"),
        PrimitiveTypeCode.Double => Named("kotlin.Double"),
        PrimitiveTypeCode.String => Platform("kotlin.String"),
        PrimitiveTypeCode.Object => Platform("kotlin.Any"),
        _ => Any(nullable: true),
    };
    public KType GetSZArrayType(KType elementType) => Array(elementType);

    (string Package, IReadOnlyList<string> Names) DefinitionKotlinPath(
        MetadataReader reader, TypeDefinitionHandle handle) =>
        SignatureDecoderSeeds.DefinitionKotlinPath(reader, _arityNames, handle);

    string DefinitionKotlinName(MetadataReader reader, TypeDefinitionHandle handle)
        => SignatureDecoderSeeds.DefinitionKotlinName(reader, _arityNames, handle);

    int DefinitionKotlinClassName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var (package, names) = DefinitionKotlinPath(reader, handle);
        return _names.Class(package, names, SignatureDecoderSeeds.ClassifierAssembly(reader));
    }

    (string Package, IReadOnlyList<string> Names, string? Assembly) ReferenceKotlinPath(
        MetadataReader reader, TypeReferenceHandle handle)
    {
        var selected = _publicTypeCatalog.TryResolveDefinition(reader, handle, out var definition, exactAssemblyIdentity: true);
        var assembly = selected ? SignatureDecoderSeeds.ClassifierAssembly(definition.Reader) : PublicTypeCatalog.ReferenceAssemblyName(reader, handle);
        if (selected && SignatureDecoderSeeds.Attributes(definition.Reader).OwnsKotlinAbi(definition.Handle))
        {
            var (defPackage, defNames) = DefinitionKotlinPath(definition.Reader, definition.Handle);
            return (defPackage, defNames, assembly);
        }
        var metadataNames = new Stack<string>();
        var current = handle;
        var package = "";
        while (!current.IsNil)
        {
            var reference = reader.GetTypeReference(current);
            metadataNames.Push(reader.GetString(reference.Name));
            if (reference.ResolutionScope.Kind == HandleKind.TypeReference)
                current = (TypeReferenceHandle)reference.ResolutionScope;
            else
            {
                package = reader.GetString(reference.Namespace);
                break;
            }
        }
        var rawScope = package;
        var names = new List<string>();
        foreach (var metadataName in metadataNames)
        {
            names.Add(_arityNames.Simple(rawScope, metadataName));
            rawScope = string.IsNullOrEmpty(rawScope) ? metadataName : rawScope + "." + metadataName;
        }
        return (package, names, assembly);
    }

    string ReferenceKotlinName(MetadataReader reader, TypeReferenceHandle handle)
    {
        var (package, names, _) = ReferenceKotlinPath(reader, handle);
        return string.Join(".", names.Prepend(package).Where(x => !string.IsNullOrEmpty(x)));
    }

    int ReferenceKotlinClassName(MetadataReader reader, TypeReferenceHandle handle)
    {
        var (package, names, assembly) = ReferenceKotlinPath(reader, handle);
        return _names.Class(package, names, assembly);
    }

    string ReferenceMetadataName(MetadataReader reader, TypeReferenceHandle handle)
    {
        var names = new Stack<string>();
        var current = handle;
        var package = "";
        while (!current.IsNil)
        {
            var reference = reader.GetTypeReference(current);
            names.Push(StripArity(reader.GetString(reference.Name)));
            if (reference.ResolutionScope.Kind == HandleKind.TypeReference)
                current = (TypeReferenceHandle)reference.ResolutionScope;
            else
            {
                package = reader.GetString(reference.Namespace);
                break;
            }
        }
        return string.Join(".", names.Prepend(package).Where(x => !string.IsNullOrEmpty(x)));
    }

    public KType GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
    {
        // SRM decodes a custom modifier's TypeDefOrRef before calling GetModifiedType, whose Kotlin projection drops
        // the modifier. Do not expand a delegate graph that cannot affect the resulting KType.
        if (rawTypeKind == (byte)SignatureTypeKind.Unknown) return Any(nullable: true);
        var def = reader.GetTypeDefinition(handle);
        var name = DefinitionKotlinName(reader, handle);
        var className = DefinitionKotlinClassName(reader, handle);
        if (_semanticTypeNames.TryGetValue(handle, out var semanticName))
        {
            var semantic = rawTypeKind == (byte)SignatureTypeKind.Class
                ? Platform(semanticName)
                : MarkValueTypeIfStated(rawTypeKind, Named(semanticName));
            _semanticCompanionTypes.Add(semantic);
            return semantic;
        }
        var typeFacts = SignatureDecoderSeeds.Attributes(reader).TypeFacts(handle);
        if (SourceTypeFromDefinition(reader, handle) is { } representation)
            return representation;
        if (_delegateDefinitions.ContainsKey(name) && IsCanonicalLocalFunctionDelegate(name)
            && !def.GetGenericParameters().Any())
            return DecodeDelegate(handle);
        var result = rawTypeKind == (byte)SignatureTypeKind.Class
            ? Platform(className)
            : MarkValueTypeIfStated(rawTypeKind, Named(className));
        var nullableFrame = typeFacts?.Hierarchy?.NullableFrame;
        if (nullableFrame is not null) _nullableTypeFrames[result] = nullableFrame;
        if (typeFacts?.InnerCaptured is int capturedOuter)
            _semanticInnerTypes[result] = nullableFrame is null
                ? InnerReferenceCatalog.SemanticArgumentOrder(reader, handle)
                : SemanticInnerArgumentOrder(nullableFrame, capturedOuter);
        return result;
    }
    public KType GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        if (rawTypeKind == (byte)SignatureTypeKind.Unknown) return Any(nullable: true);
        if (_companionCatalog.TryResolve(reader, handle, out var externalCompanion))
        {
            var semantic = rawTypeKind == (byte)SignatureTypeKind.Class
                ? ExternalCompanion(externalCompanion, platform: true)
                : MarkValueTypeIfStated(rawTypeKind, ExternalCompanion(externalCompanion, platform: false));
            _semanticCompanionTypes.Add(semantic);
            return semantic;
        }
        // The exact referenced definition owns its source association, just as a local TypeDef does. Keep the
        // trusted payload authoritative across assembly boundaries; never reconstruct it from the physical name.
        if (SourceTypeFromReference(reader, handle) is { } sourceType)
            return sourceType;
        var type = reader.GetTypeReference(handle);
        var metadataName = reader.GetString(type.Name);
        var ns = reader.GetString(type.Namespace);
        var full = ReferenceKotlinName(reader, handle);
        var className = ReferenceKotlinClassName(reader, handle);
        var metadataFull = ReferenceMetadataName(reader, handle);
        if (_delegateCatalog.TryResolve(reader, handle, out var externalDelegate))
        {
            if (!metadataName.Contains('`'))
                return externalDelegate.IsCanonicalFunction
                    ? DecodeExternalDelegate(externalDelegate)
                    : rawTypeKind == (byte)SignatureTypeKind.Class
                        ? Platform(className)
                        : Named(className);
            var marker = rawTypeKind == (byte)SignatureTypeKind.Class
                ? Platform(className)
                : Named(className);
            _externalDelegateTypes[marker] = externalDelegate;
            return marker;
        }
        if (_innerCatalog.TryResolve(reader, handle, out var externalInner))
        {
            var marker = rawTypeKind == (byte)SignatureTypeKind.Class
                ? Platform(className)
                : MarkValueTypeIfStated(rawTypeKind, Named(className));
            _semanticInnerTypes[marker] = externalInner.SemanticArgumentOrder;
            RememberExternalNullableFrame(reader, handle, marker);
            return marker;
        }
        if (_restoreKotlinCollections && KotlinCollection(full) is string collection)
            return Platform(_names.Class(collection, declaringAssembly: MetadataAttributes.StdlibClassifierAssembly));
        if (_restoreKotlinCollections && metadataFull == "System.IComparable")
            return Named(_names.Class("kotlin.Comparable", declaringAssembly: MetadataAttributes.StdlibClassifierAssembly));
        var result = full switch
        {
            "System.String" => Platform("kotlin.String"),
            "System.Object" => Platform("kotlin.Any"),
            _ => rawTypeKind == (byte)SignatureTypeKind.Class ? Platform(className) : MarkValueTypeIfStated(rawTypeKind, Named(className)),
        };
        RememberExternalNullableFrame(reader, handle, result);
        return result;
    }

    private KType? SourceTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, string? definitionPath = null)
    {
        if (SignatureDecoderSeeds.Attributes(reader).TypeFacts(handle)?.Representation is not { } source)
            return null;
        if (ReferenceEquals(reader, _md)) return FromTypeNode(source);
        // The source representation belongs to its selected TypeDef's
        // module, even when a TypeRef to it occurs in another assembly.
        if (!_representationDecoders.TryGetValue(reader, out var decoder))
        {
            var definition = _externalSignatureDecoders.Get(definitionPath
                ?? throw new InvalidDataException("External representation requires its definition path"), reader);
            decoder = new SignatureDecoder(definition.Reader, _names, definition.Attributes, definition.ArityNames,
                _delegateCatalog, _companionCatalog, _innerCatalog, definition.Seeds, _externalSignatureDecoders, _publicTypeCatalog);
            _representationDecoders.Add(reader, decoder);
        }
        return decoder.FromTypeNode(source);
    }

    private KType? SourceTypeFromReference(MetadataReader reader, TypeReferenceHandle handle) =>
        _publicTypeCatalog.TryResolveDefinition(reader, handle, out var definition, exactAssemblyIdentity: true)
            ? SourceTypeFromDefinition(definition.Reader, definition.Handle, definition.DefinitionPath) : null;

    private void RememberExternalNullableFrame(MetadataReader reader, TypeReferenceHandle handle, KType type)
    {
        if (!_publicTypeCatalog.TryResolveDefinition(reader, handle, out var definition, exactAssemblyIdentity: true)) return;
        if (definition.DefinitionPath is null)
            throw new InvalidDataException("Resolved external type requires its definition path");
        var attributes = SignatureDecoderSeeds.Attributes(definition.Reader);
        var frame = NullableFrameMetadata.TypeFrame(attributes, definition.Handle);
        if (frame is null) return;
        _nullableTypeFrames[type] = frame;
        if (attributes.TypeFacts(definition.Handle)?.InnerCaptured is int capturedOuter)
            _semanticInnerTypes[type] = SemanticInnerArgumentOrder(frame, capturedOuter);
    }

    private static int[] SemanticInnerArgumentOrder(NullableRepresentationFrame frame, int capturedOuter)
        => Enumerable.Range(capturedOuter, frame.PhysicalArity - capturedOuter)
            .Concat(Enumerable.Range(0, capturedOuter)).Select(frame.SourceIndex)
            .Where(index => index.HasValue).Select(index => index!.Value).ToArray();

    public ImmutableArray<KType> DeclarationArguments(TypeDefinitionHandle owner, KType constructed)
        => DeclarationArguments(owner, constructed.Argument.Select(argument => argument.Type).ToImmutableArray());

    public ImmutableArray<T> DeclarationArguments<T>(TypeDefinitionHandle owner, ImmutableArray<T> arguments)
    {
        if (_attrs.TypeFacts(owner)?.InnerCaptured is not int capturedOuter)
            return arguments;
        var frame = NullableFrameMetadata.TypeFrame(_attrs, owner);
        var order = frame is null
            ? InnerReferenceCatalog.SemanticArgumentOrder(_md, owner)
            : SemanticInnerArgumentOrder(frame, capturedOuter);
        if (order.Length != arguments.Length)
            throw new InvalidDataException("constructed inner type arguments do not match its declaration frame");
        // KLIB presents inner arguments own-first, while declaration type-variable IDs are outer-first.
        var declarationArguments = new T[arguments.Length];
        for (var i = 0; i < order.Length; i++) declarationArguments[order[i]] = arguments[i];
        return declarationArguments.ToImmutableArray();
    }
    public KType GetTypeFromSpecification(MetadataReader reader, GenericContext genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeProjectedSignature(this, genericContext);

    public KType DecodeEntity(EntityHandle handle, GenericContext context, bool platform) =>
        handle.Kind switch
        {
            HandleKind.TypeDefinition => FromDefinition((TypeDefinitionHandle)handle, platform),
            HandleKind.TypeReference => FromReference((TypeReferenceHandle)handle, platform),
            // Signature decoding derives flexible class types from the raw
            // ECMA signature kind. That is right for an ordinary member slot,
            // but illegal for a declared base/interface edge: a Kotlin
            // supertype must be rigid. Preserve generic arguments and clear
            // only the outer platform wrapper requested by DecodeEntity.
            HandleKind.TypeSpecification => platform
                ? _md.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeProjectedSignature(this, context)
                : AsNonNull(_md.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeProjectedSignature(this, context)),
            _ => Any(nullable: true),
        };

    public KType NamedType(string fqName, bool nullable = false) => Named(fqName, nullable);
    public KType NamedType(string fqName, string assembly) => Named(_names.Class(fqName, assembly));

    // A signature element type without a TypeRef names its well-known platform declaration.
    internal KType WellKnownNamed(string name)
    {
        var definition = _publicTypeCatalog.ResolveCoreSignatureType(_md, name);
        return Named(DefinitionKotlinClassName(definition.Reader, definition.Handle));
    }

    public bool IsKotlinComparable(KType type) =>
        type.HasClassName && _names.ClassName(type.ClassName) == "kotlin.Comparable";

    // True for a type in the compiler's reserved `DotKt.Runtime.CompilerServices` namespace: a physical slot carrier
    // bir2cir attaches to an emitted TypeDef, never part of the Kotlin surface a consumer resolves against.
    public bool IsCompilerOwnedSlotCarrier(KType type) =>
        type.HasClassName && _names.ClassName(type.ClassName) is string fqn
        && fqn.StartsWith(MetadataAttributes.DotKtNs, System.StringComparison.Ordinal);

    public KType? ArrayElement(KType array)
    {
        if (!array.HasClassName) return null;
        var name = _names.ClassName(array.ClassName);
        if (name == "kotlin.Array" &&
            array.Argument.Count == 1 &&
            array.Argument[0].Type is { } element)
            return element.Clone();
        var elementName = name switch
        {
            "kotlin.BooleanArray" => "kotlin.Boolean",
            "kotlin.CharArray" => "kotlin.Char",
            "kotlin.ByteArray" => "kotlin.Byte",
            "kotlin.UByteArray" => "kotlin.UByte",
            "kotlin.ShortArray" => "kotlin.Short",
            "kotlin.UShortArray" => "kotlin.UShort",
            "kotlin.IntArray" => "kotlin.Int",
            "kotlin.UIntArray" => "kotlin.UInt",
            "kotlin.LongArray" => "kotlin.Long",
            "kotlin.ULongArray" => "kotlin.ULong",
            "kotlin.FloatArray" => "kotlin.Float",
            "kotlin.DoubleArray" => "kotlin.Double",
            _ => null,
        };
        return elementName is null ? null : Named(elementName);
    }

    public KType? ByRefElement(KType type) =>
        type.HasClassName &&
        _names.ClassName(type.ClassName) == "kotlin.clr.ClrRef" &&
        type.Argument.Count == 1
            ? type.Argument[0].Type?.Clone()
            : null;

    public KType FromTypeNode(TypeNode node) => node switch
    {
        TypeNode.Fqn f => FromFqn(f),
        TypeNode.Tv v => new KType { TypeParameter = v.Scope == "method" ? 10000 + v.I : v.I },
        TypeNode.Star => StarType(),
        TypeNode.Projection => throw new InvalidDataException(
            "Kotlin type projection appeared outside a type-argument position"),
        TypeNode.Fn f => FromFunction(f),
        TypeNode.Nullable n => AsNullable(FromTypeNode(n.Of)),
        TypeNode.Oblivious o => AsPlatform(FromTypeNode(o.Of)),
        TypeNode.Array a => FromArrayNode(a.Elem),
        TypeNode.ByRef b => ByRef(FromTypeNode(b.Of)),
        _ => Any(nullable: true),
    };

    // Fold a declaration slot's NRT metadata over a decoded type, walking the tree in the SAME pre-order the emitting
    // compiler flattened it in (see [ConsumesNullability] for which nodes hold a byte). A node that holds no byte still
    // has its arguments walked, because the flattening does: `Dictionary<int, string?>` is `[1, 2]`, not `[1]`.
    public KType ApplyNullability(KType source, byte[]? flags, byte context, bool preserveDecodedNullable = false,
        IReadOnlySet<int>? valueOwnerParameters = null)
    {
        var index = 0;
        return Walk(source);

        KType Walk(KType type, bool nativeSignature = false)
        {
            var copy = type.Clone();
            var name = copy.HasClassName ? _names.ClassName(copy.ClassName) : null;
            if (name == FunctionPointerVocabulary.Value)
            {
                copy.Argument[0].Type = Walk(copy.Argument[0].Type, nativeSignature);
                return copy;
            }
            if (name is FunctionPointerVocabulary.Required or FunctionPointerVocabulary.Optional)
            {
                copy.Argument[1].Type = Walk(copy.Argument[1].Type, nativeSignature);
                return copy;
            }
            var consumes = !(nativeSignature && name is "System.Nullable" or "System.Nullable1") && ConsumesNullability(copy);
            var byteValue = consumes
                ? flags is { Length: 1 } ? flags[0]
                : flags is not null && index < flags.Length ? flags[index]
                : context
                : (byte)1;
            if (consumes) index++;
            if (name == FunctionPointerVocabulary.Pointer)
            {
                // Roslyn visits the native return before its parameters. The
                // convention and Kotlin FunctionN wrapper consume no NRT bytes.
                var signature = copy.Argument[1].Type;
                signature.Argument[^1].Type = Walk(signature.Argument[^1].Type, nativeSignature: true);
                for (var i = 0; i < signature.Argument.Count - 1; i++)
                    signature.Argument[i].Type = Walk(signature.Argument[i].Type, nativeSignature: true);
                return copy;
            }
            for (var i = 0; i < copy.Argument.Count; i++)
                if (type.Argument[i].Type is { } arg)
                    copy.Argument[i].Type = Walk(arg, nativeSignature);
            // NRT on a native generic variable does not construct Nullable<T>.
            // Otherwise closing T at Int would change the callable ABI to int?.
            if (nativeSignature && copy.HasTypeParameter) return AsNonNull(copy);
            // The raw slot already distinguishes T from Nullable<T>. NRT cannot
            // turn a struct-constrained owner parameter into a platform type.
            if (copy.HasTypeParameter && valueOwnerParameters?.Contains(copy.TypeParameter) == true)
                return copy;
            // A VALUE type holds a byte position but never an annotation: its byte is always 0 (oblivious), and its
            // one nullable form is the structural `System.Nullable<T>` already folded in by the decoder. Reading the
            // byte — or, worse, the enclosing declaration's `[NullableContext]` — as an annotation is what turned
            // `String.Compare(String, String, StringComparison)` into a call taking `StringComparison?`.
            if (consumes && !IsValueType(copy))
                copy = byteValue switch
                {
                    0 => AsPlatform(copy),
                    2 => AsNullable(copy),
                    _ => AsNonNull(copy),
                };
            // A raw decoded Nullable<T> has already contributed this bit.
            // Declaration NRT may not erase that structural wrapper.
            return preserveDecodedNullable && type.Nullable ? AsNullable(copy) : copy;
        }
    }

    public KType AsPlatform(KType source)
    {
        var lower = AsNonNull(source);
        lower.FlexibleTypeCapabilitiesId = _names.String("dotkt.clr.PlatformType");
        lower.FlexibleUpperBound = AsNullable(lower);
        lower.FlexibleUpperBound.ClearFlexibleTypeCapabilitiesId();
        lower.FlexibleUpperBound.FlexibleUpperBound = null;
        return lower;
    }

    public KType AsNonNull(KType source)
    {
        var copy = source.Clone();
        copy.Nullable = false;
        copy.ClearFlexibleTypeCapabilitiesId();
        copy.FlexibleUpperBound = null;
        return copy;
    }

    internal KType ApplyFunctionTypeRoles(SlotMetadata? facts, KType source)
    {
        // FromFunction may already have written these two type roles.
        // The slot markers only supply roles absent from that selected type.
        if (facts is { ReceiverFunction: true })
        {
            var receiver = _names.Class("kotlin.ExtensionFunctionType");
            if (!source.TypeAnnotation.Any(annotation => annotation.Id == receiver))
            {
                source = source.Clone();
                source.TypeAnnotation.Add(new Annotation { Id = receiver });
            }
        }
        if (facts is { ContextCount: > 0 } contextual)
        {
            var count = contextual.ContextCount;
            var hasReceiver = source.TypeAnnotation.Any(annotation =>
                annotation.Id == _names.Class("kotlin.ExtensionFunctionType"));
            const string prefix = "kotlin.Function";
            // The KLIB function shape ends in the result and, for a suspend
            // function, contains one synthetic continuation before it.
            var visible = source.Argument.Count - 1 - ((source.Flags & SuspendTypeFlag) != 0 ? 1 : 0);
            if (!source.HasClassName || _names.ClassName(source.ClassName) is not { } function
                || !function.StartsWith(prefix, StringComparison.Ordinal)
                || !int.TryParse(function.AsSpan(prefix.Length), out var arity)
                || arity != source.Argument.Count - 1
                || count > visible - (hasReceiver ? 1 : 0))
                throw new InvalidDataException("Slot context count exceeds the visible function arguments");
            var context = _names.Class("kotlin.ContextFunctionTypeParams");
            var structural = source.TypeAnnotation.SingleOrDefault(annotation => annotation.Id == context);
            if (structural is null) source = AsContextFunction(source, count);
            else if (structural.Argument.Single().Value.IntValue != count)
                throw new InvalidDataException("Slot context count disagrees with its function type");
        }
        return source;
    }

    private KType AsContextFunction(KType source, int count)
    {
        var copy = source.Clone();
        var annotation = new Annotation { Id = _names.Class("kotlin.ContextFunctionTypeParams") };
        annotation.Argument.Add(new Annotation.Types.Argument
        {
            NameId = _names.String("count"),
            Value = new Annotation.Types.Argument.Types.Value
            {
                Type = Annotation.Types.Argument.Types.Value.Types.Type.Int,
                IntValue = count,
            },
        });
        copy.TypeAnnotation.Add(annotation);
        return copy;
    }

    public KType ApplyOuterNullability(KType source, byte[]? flags, byte context, IReadOnlySet<int>? valueOwnerParameters = null)
    {
        if (!ConsumesNullability(source) || IsValueType(source)
            || source.HasTypeParameter && valueOwnerParameters?.Contains(source.TypeParameter) == true) return source;
        var value = flags is { Length: > 0 } ? flags[0] : context;
        return value switch
        {
            0 => AsPlatform(source),
            2 => AsNullable(source),
            _ => AsNonNull(source),
        };
    }

    private KType AsNullable(KType source)
    {
        var copy = AsNonNull(source);
        copy.Nullable = true;
        return copy;
    }

    private KType FromFqn(TypeNode.Fqn f)
    {
        var type = NamedCarrierClassifier(f);
        if (f.Args is not null)
            type.Argument.Add(f.Args.Select(FromTypeArgument));
        return type;
    }

    private KType NamedCarrierClassifier(TypeNode.Fqn type)
    {
        var assembly = type.ProducerRelative == true
            ? SignatureDecoderSeeds.ClassifierAssembly(_md)
                ?? throw new InvalidDataException("A producer-relative Kotlin classifier requires an owning assembly")
            : type.DeclarationAssembly;
        if (type.Classifier is { } source)
            return Named(_names.Class(source.PackageName, source.OwnerPath.Append(source.Name), assembly));
        if (type.ProducerRelative == true)
            return _semanticCompanionClassifiers.TryGetValue(type.Name, out var relativeCompanion)
                ? Named(relativeCompanion)
                : ProjectCarrierMetadataPath(type.Name, assembly);
        if (type.KotlinAssembly is not null)
            return Named(_names.Class(type.Name, declaringAssembly: assembly));
        if (assembly is null)
        {
            // Only the authoritative Kotlin namespace needs no declaring scope: kotlin.* comes from the frontend KLIB.
            var kotlinName = NormalizeKotlinName(type.Name);
            if (kotlinName != "kotlin" && !kotlinName.StartsWith("kotlin.", StringComparison.Ordinal))
                throw new InvalidDataException($"carrier classifier '{type.Name}' names no declaring assembly");
            return ProjectCarrierMetadataPath(kotlinName);
        }
        if (_publicTypeCatalog.ResolveScopedDefinition(assembly, type.Name) is { } definition)
            return Named(DefinitionKotlinClassName(definition.Reader, definition.Handle));
        return ProjectCarrierMetadataPath(type.Name, assembly);
    }

    private KType.Types.Argument FromTypeArgument(TypeNode argument) => argument switch
    {
        TypeNode.Star => new KType.Types.Argument
            { Projection = KType.Types.Argument.Types.Projection.Star },
        TypeNode.Projection { Variance: "in" } projection => new KType.Types.Argument
        {
            Projection = KType.Types.Argument.Types.Projection.In,
            Type = FromTypeNode(projection.Of),
        },
        TypeNode.Projection { Variance: "out" } projection => new KType.Types.Argument
        {
            Projection = KType.Types.Argument.Types.Projection.Out,
            Type = FromTypeNode(projection.Of),
        },
        TypeNode.Projection projection => throw new InvalidDataException(
            $"Unknown Kotlin type projection variance '{projection.Variance}'"),
        _ => new KType.Types.Argument
        {
            Projection = KType.Types.Argument.Types.Projection.Inv,
            Type = FromTypeNode(argument),
        },
    };

    private KType FromArrayNode(TypeNode element)
    {
        // A semantic carrier's array node is Kotlin Array, not a CLR signature to reverse-project.
        // Specialized primitive arrays have their own FQN in Kotlin declaration metadata.
        var array = Named("kotlin.Array");
        array.Argument.Add(FromTypeArgument(element));
        return array;
    }

    // Carrier TypeNodes can name an exact nested metadata path with '+'. Keep the package/class boundary and each
    // nesting segment explicit in the KLIB qualified-name table; treating the whole suffix as one top-level simple
    // name creates a different Kotlin classifier even when its rendered text looks similar.
    private KType ProjectCarrierMetadataPath(string name, string? assembly = null)
    {
        var firstNested = name.IndexOf('+');
        var outer = firstNested < 0 ? name : name[..firstNested];
        var packageEnd = outer.LastIndexOf('.');
        var package = packageEnd < 0 ? "" : outer[..packageEnd];
        var outerSimple = packageEnd < 0 ? outer : outer[(packageEnd + 1)..];
        var rawNames = firstNested < 0
            ? new[] { outerSimple }
            : name[(firstNested + 1)..].Split('+', StringSplitOptions.None).Prepend(outerSimple);
        var rawScope = package;
        var projected = new List<string>();
        foreach (var rawName in rawNames)
        {
            // An exact CLR classifier in a source carrier must use the same arity-clash projection as its
            // TypeDef/TypeRef. Removing `N first loses which declaration the source slot names.
            projected.Add(_arityNames.Simple(rawScope, rawName));
            rawScope = string.IsNullOrEmpty(rawScope) ? rawName : rawScope + "." + rawName;
        }
        return Named(_names.Class(package, projected, assembly));
    }

    private KType FromFunction(TypeNode.Fn function)
    {
        var parameters = new List<TypeNode>();
        if (function.Ctx is not null) parameters.AddRange(function.Ctx);
        if (function.Recv is not null) parameters.Add(function.Recv);
        parameters.AddRange(function.Params);
        // Kotlin metadata serializes a suspend function type as its runtime
        // FunctionN shape (logical params + Continuation<R> -> Any?) plus the
        // Type.SUSPEND flag. The deserializer reconstructs the source-level
        // suspend function from that shape.
        var result = Named($"kotlin.Function{parameters.Count + (function.Suspend ? 1 : 0)}");
        result.Flags = function.Suspend ? SuspendTypeFlag : 0;
        if (function.Recv is not null)
            result.TypeAnnotation.Add(new Annotation { Id = _names.Class("kotlin.ExtensionFunctionType") });
        if (function.Ctx is { Length: > 0 })
            result = AsContextFunction(result, function.Ctx.Length);
        foreach (var parameter in parameters)
            result.Argument.Add(new KType.Types.Argument
            {
                Projection = KType.Types.Argument.Types.Projection.Inv,
                Type = FromTypeNode(parameter),
            });
        if (function.Suspend)
        {
            var continuation = Named("kotlin.coroutines.Continuation");
            continuation.Argument.Add(new KType.Types.Argument
            {
                Projection = KType.Types.Argument.Types.Projection.Inv,
                Type = FromTypeNode(function.Ret),
            });
            result.Argument.Add(new KType.Types.Argument
            {
                Projection = KType.Types.Argument.Types.Projection.Inv,
                Type = continuation,
            });
            result.Argument.Add(new KType.Types.Argument
            {
                Projection = KType.Types.Argument.Types.Projection.Inv,
                Type = Any(nullable: true),
            });
        }
        else
        {
            result.Argument.Add(new KType.Types.Argument
            {
                Projection = KType.Types.Argument.Types.Projection.Inv,
                Type = FromTypeNode(function.Ret),
            });
        }
        return result;
    }

    private KType StarType() => Any(nullable: true);

    private KType ByRef(KType element)
    {
        var result = Named("kotlin.clr.ClrRef");
        result.Argument.Add(new KType.Types.Argument
        {
            Projection = KType.Types.Argument.Types.Projection.Inv,
            Type = element,
        });
        return result;
    }

    // The same question asked of a carrier's TypeNode, before it becomes a KType: can this type's `?` ride an NRT
    // byte? Answered by the SAME predicate the walk uses, so [StripOuterNullability] never removes a `?` that
    // [ApplyOuterNullability] then declines to put back.
    public bool ConsumesOuterNullability(TypeNode type) => type switch
    {
        // A CONSTRUCTED value type holds a byte but is never annotated by it, so the bare carrier classifier here is
        // the right question for BOTH: can this node's `?` ride the byte at all.
        TypeNode.Fqn f => ConsumesNullability(NamedCarrierClassifier(f)),
        TypeNode.ByRef => false,
        _ => true,
    };

    // Does this node hold a byte in the flattened NRT array? The flattening is the emitting compiler's, and it is
    // measurable rather than a matter of taste — `Dictionary<int, string?>` is `[1, 2]`, `Dictionary<E, string?>`
    // (E an enum) is `[1, 2]`, `Dictionary<E[], string?>` is `[1, 1, 2]`, `KeyValuePair<string?, int>` is `[0, 2]`,
    // `Dictionary<string, KeyValuePair<string?, int>>` is `[1, 1, 0, 2]`. So:
    //   * a reference type and a type parameter hold a byte;
    //   * a value type holds one only when it is CONSTRUCTED (has type arguments) — and it is always 0, never an
    //     annotation (see the guard in [ApplyNullability]). A bare struct, enum or primitive holds none;
    //   * `System.Nullable<T>` and a byref are transparent, holding none — the decoder has already folded the former
    //     into the referent's `?` and surfaced the latter as `ClrRef<T>`.
    // Getting this wrong does not merely mis-annotate the node: every later byte in the same slot shifts.
    //
    // The signature-only positions need explicit accounting, which measures out differently per shape (all against
    // csc, `<Nullable>enable</Nullable>`):
    //   * native-sized integers are value types with no byte (`Dictionary<nint, string?>` is `[1, 2]`);
    //   * a function POINTER flattens its own node plus its return and parameters (`delegate*<string?, string?>` is
    //     `[0, 2, 2]`), visiting its return before its parameters;
    //   * an ordinary pointer holds exactly one byte (`delegate*<int*, string?, void>` is `[0, 0, 2]`); its preserved
    //     `ClrPointer<T>` node consumes that byte and nested pointers consume one apiece;
    //   * a `where T : struct` parameter holds one byte valued 0 (`Dictionary<T, string?>` is `[1, 0, 2]`), which is
    //     the byte a type parameter consumes here anyway: no shift, and the 0 reads back as a platform type.
    // A shift is always slot-local, never cross-parameter — the byte array is per declaration slot.
    private bool ConsumesNullability(KType type)
    {
        if (type.HasTypeParameter) return true;
        if (!type.HasClassName) return false;
        var name = _names.ClassName(type.ClassName);
        if (name == "kotlin.clr.ClrRef") return false;
        return !IsValueTypeName(name) || type.Argument.Count > 0;
    }

    // Is this node a CLR value type? Its NRT byte, when it holds one, is a placeholder rather than an annotation.
    internal bool IsValueType(KType type) =>
        !type.HasTypeParameter && type.HasClassName && IsValueTypeName(_names.ClassName(type.ClassName));

    private static string NormalizeKotlinName(string name) => name switch
    {
        "Unit" => "kotlin.Unit",
        "Boolean" => "kotlin.Boolean",
        "Char" => "kotlin.Char",
        "Byte" => "kotlin.Byte",
        "UByte" => "kotlin.UByte",
        "Short" => "kotlin.Short",
        "UShort" => "kotlin.UShort",
        "Int" => "kotlin.Int",
        "UInt" => "kotlin.UInt",
        "Long" => "kotlin.Long",
        "ULong" => "kotlin.ULong",
        "Float" => "kotlin.Float",
        "Double" => "kotlin.Double",
        "String" => "kotlin.String",
        "Any" => "kotlin.Any",
        "Nothing" => "kotlin.Nothing",
        // Kotlin classifiers are already semantic names. Exact CLR classifiers keep their metadata arity until
        // NamedCarrierClassifier applies the same projection as an ordinary TypeDef/TypeRef.
        _ => name,
    };

    private KType Named(string fqName, bool nullable = false) => new() { ClassName = _names.Class(fqName), Nullable = nullable };
    private static KType Named(int className, bool nullable = false) => new() { ClassName = className, Nullable = nullable };
    private KType Platform(string fqName)
    {
        var lower = Named(fqName);
        lower.FlexibleTypeCapabilitiesId = _names.String("dotkt.clr.PlatformType");
        lower.FlexibleUpperBound = Named(fqName, nullable: true);
        return lower;
    }
    private KType Platform(int className)
    {
        var lower = Named(className);
        lower.FlexibleTypeCapabilitiesId = _names.String("dotkt.clr.PlatformType");
        lower.FlexibleUpperBound = Named(className, nullable: true);
        return lower;
    }
    private KType ExternalCompanion(CompanionCatalogEntry entry, bool platform)
    {
        var className = _names.Class(entry.SemanticPackage, entry.SemanticClasses, entry.ClassifierAssembly);
        return platform ? Platform(className) : Named(className);
    }
    private KType FromDefinition(TypeDefinitionHandle handle, bool platform)
    {
        var def = _md.GetTypeDefinition(handle);
        var name = DefinitionKotlinName(_md, handle);
        var className = DefinitionKotlinClassName(_md, handle);
        if (_semanticTypeNames.TryGetValue(handle, out var semanticName))
            return platform ? Platform(semanticName) : Named(semanticName);
        if (SourceTypeFromDefinition(_md, handle) is { } sourceType)
            return sourceType;
        if (_delegateDefinitions.ContainsKey(name) && IsCanonicalLocalFunctionDelegate(name)
            && !def.GetGenericParameters().Any())
            return DecodeDelegate(handle);
        return platform ? Platform(className) : Named(className);
    }
    private KType FromReference(TypeReferenceHandle handle, bool platform)
    {
        if (_companionCatalog.TryResolve(_md, handle, out var externalCompanion))
            return ExternalCompanion(externalCompanion, platform);
        if (SourceTypeFromReference(_md, handle) is { } sourceType)
            return sourceType;
        var name = ReferenceKotlinName(_md, handle);
        var className = ReferenceKotlinClassName(_md, handle);
        var metadataFull = ReferenceMetadataName(_md, handle);
        // Semantic BCL projections intentionally replace the physical class path. Otherwise preserve the exact nested
        // NameTable path assembled above: an arity-disambiguated display name can differ from metadataFull without
        // being a semantic projection, and reparsing it would turn its last declaring-type segment into a package.
        if (_restoreKotlinCollections && KotlinCollection(name) is string collection)
            return KotlinStdlib(collection);
        if (_restoreKotlinCollections && metadataFull == "System.IComparable")
            return KotlinStdlib("kotlin.Comparable");
        if (metadataFull == "System.String")
            return platform ? Platform("kotlin.String") : Named("kotlin.String");
        if (metadataFull == "System.Object")
            return platform ? Platform("kotlin.Any") : Named("kotlin.Any");
        return platform ? Platform(className) : Named(className);

        KType KotlinStdlib(string kotlinName)
        {
            var stdlib = _names.Class(kotlinName, declaringAssembly: MetadataAttributes.StdlibClassifierAssembly);
            return platform ? Platform(stdlib) : Named(stdlib);
        }
    }
    private static KType Nullable(KType type)
    {
        var result = type.Clone();
        result.ClearFlexibleTypeCapabilitiesId();
        result.FlexibleUpperBound = null;
        result.Nullable = true;
        return result;
    }
    private KType Any(bool nullable) => Named("kotlin.Any", nullable);
    private KType Array(KType element)
    {
        // A Kotlin specialized array is an array of the NON-NULL primitive: `IntArray` is `int32[]`, while
        // `Array<Int?>` is a different Kotlin type with a different physical form (`object[]` — #86 D2). Collapsing a
        // nullable element onto the specialized name dropped the `?` and re-imported `Array<Int?>` as `IntArray`, so a
        // consumer holding the real thing could not pass it to the slot that declared it.
        if (element.HasClassName && !element.Nullable && _names.ClassName(element.ClassName) is string elementName &&
            PrimitiveArray(elementName) is string specialized)
            return Named(specialized);
        var t = Named("kotlin.Array");
        t.Argument.Add(new KType.Types.Argument { Projection = KType.Types.Argument.Types.Projection.Inv, Type = element });
        return t;
    }
    private static string FullName(string ns, string name) => string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    private static string StripArity(string name) => name.Contains('`') ? name[..name.IndexOf('`')] : name;

    private static string? KotlinCollection(string name) => name switch
    {
        "System.Collections.Generic.IEnumerable" => "kotlin.collections.Iterable",
        "System.Collections.Generic.IReadOnlyCollection" => "kotlin.collections.Collection",
        "System.Collections.Generic.ICollection" => "kotlin.collections.MutableCollection",
        "System.Collections.Generic.IReadOnlyList" => "kotlin.collections.List",
        "System.Collections.Generic.IList" => "kotlin.collections.MutableList",
        "System.Collections.Generic.IDictionary" => "kotlin.collections.Map",
        _ => null,
    };

    private static string? PrimitiveArray(string element) => element switch
    {
        "kotlin.Boolean" => "kotlin.BooleanArray",
        "kotlin.Char" => "kotlin.CharArray",
        "kotlin.Byte" => "kotlin.ByteArray",
        "kotlin.UByte" => "kotlin.UByteArray",
        "kotlin.Short" => "kotlin.ShortArray",
        "kotlin.UShort" => "kotlin.UShortArray",
        "kotlin.Int" => "kotlin.IntArray",
        "kotlin.UInt" => "kotlin.UIntArray",
        "kotlin.Long" => "kotlin.LongArray",
        "kotlin.ULong" => "kotlin.ULongArray",
        "kotlin.Float" => "kotlin.FloatArray",
        "kotlin.Double" => "kotlin.DoubleArray",
        _ => null,
    };

    private bool IsCanonicalLocalFunctionDelegate(string name) =>
        _attrs.IsStandardLibrary && DelegateReferenceCatalog.IsCanonicalWideFunctionDelegate(name);

    private KType DecodeDelegate(TypeDefinitionHandle handle)
    {
        var def = _md.GetTypeDefinition(handle);
        var invokeHandle = def.GetMethods()
            .FirstOrDefault(h => _md.GetString(_md.GetMethodDefinition(h).Name) == "Invoke");
        if (invokeHandle.IsNil) return Any(nullable: true);
        var ids = def.GetGenericParameters().ToDictionary(h => h, h => _md.GetGenericParameter(h).Index);
        var context = new GenericContext(handle, invokeHandle, ids);
        var sig = _md.GetMethodDefinition(invokeHandle).DecodeProjectedSignature(this, context);
        return Function(sig.ParameterTypes, sig.ReturnType);
    }

    private KType DecodeExternalDelegate(DelegateCatalogEntry entry)
    {
        var key = entry.DefinitionPath + "\0" +
            entry.TypeDefinitionRow.ToString(CultureInfo.InvariantCulture);
        if (_externalDelegateShapes.TryGetValue(key, out var cached))
            return cached.Clone();

        var source = _externalSignatureDecoders.Get(entry.DefinitionPath);
        var md = source.Reader;
        var handle = MetadataTokens.TypeDefinitionHandle(entry.TypeDefinitionRow);
        if (handle.IsNil || MetadataTokens.GetRowNumber(handle) > md.TypeDefinitions.Count)
            throw new InvalidDataException(
                $"delegate catalog contains an invalid TypeDef row for {entry.MetadataName}");
        var decoder = new SignatureDecoder(
            md,
            _names,
            source.Attributes,
            source.ArityNames,
            _delegateCatalog,
            _companionCatalog,
            _innerCatalog,
            source.Seeds,
            _externalSignatureDecoders,
            _publicTypeCatalog);
        var shape = decoder.DecodeDelegate(handle);
        _externalDelegateShapes[key] = shape;
        return shape.Clone();
    }

    private KType Function(IEnumerable<KType> parameters, KType returnType)
    {
        var ps = parameters.ToList();
        var result = Named($"kotlin.Function{ps.Count}");
        foreach (var item in ps.Append(returnType))
            result.Argument.Add(new KType.Types.Argument
            {
                Projection = KType.Types.Argument.Types.Projection.Inv,
                Type = item.Clone(),
            });
        return result;
    }

    private KType Substitute(KType source, ImmutableArray<KType> args)
    {
        if (source.HasTypeParameter && source.TypeParameter >= 0 && source.TypeParameter < args.Length)
            return args[source.TypeParameter].Clone();
        var copy = source.Clone();
        for (var i = 0; i < copy.Argument.Count; i++)
            if (copy.Argument[i].Type is { } arg)
                copy.Argument[i].Type = Substitute(arg, args);
        if (copy.FlexibleUpperBound is { } upper)
            copy.FlexibleUpperBound = Substitute(upper, args);
        return copy;
    }

}
