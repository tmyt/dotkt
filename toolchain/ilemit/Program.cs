// ilemit — emit a runnable .NET assembly directly from typed CIR. No C#, no csc.
//
//   ilemit <output-dir> <assemblyName> --compile-refs a.dll;b.dll;... [--runtime-refs a.dll;b.dll;...] [--jit-debugging <true|false>] [--target-framework-moniker <framework>] [--target-platform <platform>] [--supported-os-platform <platform>] [--target-rid <rid>] [--rid-graph-path <json>] [--assembly-options <json>] [--reference-assembly <dll>] [--portable-pdb <pdb>] <file.cir.json|file.cir.msgpack>...
//
// All CIR files compile into ONE assembly (so multi-file Kotlin cross-references resolve).
// D1.2 = M0 subset; D1.4 = user classes (fields, ctors, methods, inheritance, virtual/override).
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Cir;
using DotKt.Toolchain;

public static partial class IlEmit
{
    static int Main(string[] args)
    {
        try
        {
            args = ResponseFileArguments.Expand(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ilemit: {ex.Message}");
            return 1;
        }
        if (args.Length < 3) { Console.Error.WriteLine("usage: ilemit <out-dir> <asmName> --compile-refs <dll;dll;...> [--build-stdlib=metadata|runtime] [--runtime-refs <dll;dll;...>] [--jit-debugging <true|false>] [--target-framework-moniker <framework>] [--target-platform <platform>] [--supported-os-platform <platform>] [--target-rid <rid>] [--rid-graph-path <json>] [--assembly-options <json>] [--reference-assembly <dll>] [--portable-pdb <pdb>] <file.cir.json|file.cir.msgpack>..."); return 1; }
        var outDir = args[0];
        var asmName = args[1];
        // `--runtime-refs <dll;...>`: the exact implementation-assembly set selected by MSBuild (or a direct
        // script). It disambiguates contract/runtime twins already present in --compile-refs and never adds metadata
        // availability; deployment still copies those files beside the output.
        // `--build-stdlib=metadata|runtime`: the stdlib self-build mode (the SAME flag bir2cir parses). It drives the
        // StdlibStub knob (either mode — stub un-emittable methods instead of aborting). Round-trip metadata is no longer
        // ilemit's concern (#71 S2: bir2cir generates it and skips it in the runtime build). Absent = an app build.
        var bir = new List<string>();
        var compileRefs = new List<string>();
        var runtimeRefs = new List<string>();
        var compileRefsSeen = false;
        var mode = Emitter.BuildStdlibMode.App;
        // #51: the RID being COMPILED FOR (MSBuild's $(RuntimeIdentifier)) + the SDK's RID fallback graph
        // ($(RuntimeIdentifierGraphPath)). Used ONLY to pick the right runtimes/<rid>/lib asset when the copy-local
        // set carries multiple RID builds of one identity; empty/unset ⇒ the host RID (the direct/host-targeted case).
        string targetRid = null;
        string ridGraphPath = null;
        // Optional because CIR/IL fixtures also emit metadata-only assemblies outside a project driver. SDK and direct
        // CLI builds pass this explicitly; ilemit never derives it from the compiler host runtime.
        string targetFrameworkMoniker = null;
        string targetPlatform = null;
        string supportedOsPlatform = null;
        string assemblyOptionsPath = null;
        string referenceAssemblyPath = null;
        string portablePdbPath = null;
        bool? jitDebugging = null;
        var rest = args.Skip(2).ToList();
        for (int i = 0; i < rest.Count; i++)
        {
            if (rest[i] == "--compile-refs" && i + 1 < rest.Count)
            {
                compileRefsSeen = true;
                compileRefs.AddRange(ManagedReferenceCatalog.Split(rest[++i]));
            }
            else if (rest[i] == "--compile-refs") { Console.Error.WriteLine("ilemit: --compile-refs requires a semicolon-separated path list"); return 1; }
            else if (rest[i] == "--runtime-refs" && i + 1 < rest.Count) runtimeRefs.AddRange(ManagedReferenceCatalog.Split(rest[++i]));
            else if (rest[i] == "--runtime-refs") { Console.Error.WriteLine("ilemit: --runtime-refs requires a semicolon-separated path list"); return 1; }
            else if (rest[i] == "--target-rid" && i + 1 < rest.Count) targetRid = rest[++i];
            else if (rest[i] == "--rid-graph-path" && i + 1 < rest.Count) ridGraphPath = rest[++i];
            else if (rest[i] == "--target-framework-moniker" && i + 1 < rest.Count) targetFrameworkMoniker = rest[++i];
            else if (rest[i] == "--target-framework-moniker") { Console.Error.WriteLine("ilemit: --target-framework-moniker requires a framework name"); return 1; }
            else if (rest[i] == "--target-platform" && i + 1 < rest.Count) targetPlatform = rest[++i];
            else if (rest[i] == "--target-platform") { Console.Error.WriteLine("ilemit: --target-platform requires a platform name"); return 1; }
            else if (rest[i] == "--supported-os-platform" && i + 1 < rest.Count) supportedOsPlatform = rest[++i];
            else if (rest[i] == "--supported-os-platform") { Console.Error.WriteLine("ilemit: --supported-os-platform requires a platform name"); return 1; }
            else if (rest[i] == "--assembly-options" && i + 1 < rest.Count) assemblyOptionsPath = rest[++i];
            else if (rest[i] == "--assembly-options") { Console.Error.WriteLine("ilemit: --assembly-options requires a JSON file path"); return 1; }
            else if (rest[i] == "--reference-assembly" && i + 1 < rest.Count) referenceAssemblyPath = rest[++i];
            else if (rest[i] == "--reference-assembly") { Console.Error.WriteLine("ilemit: --reference-assembly requires a DLL path"); return 1; }
            else if (rest[i] == "--portable-pdb" && i + 1 < rest.Count) portablePdbPath = rest[++i];
            else if (rest[i] == "--portable-pdb") { Console.Error.WriteLine("ilemit: --portable-pdb requires a PDB path"); return 1; }
            else if (rest[i] == "--jit-debugging")
            {
                if (i + 1 >= rest.Count || !bool.TryParse(rest[++i], out var enabled))
                {
                    Console.Error.WriteLine("ilemit: --jit-debugging requires true or false");
                    return 1;
                }
                jitDebugging = enabled;
            }
            else if (rest[i] == "--ref") { Console.Error.WriteLine("ilemit: --ref was replaced by --runtime-refs"); return 1; }
            else if (rest[i] == "--build-stdlib=metadata") mode = Emitter.BuildStdlibMode.Metadata;
            else if (rest[i] == "--build-stdlib=runtime") mode = Emitter.BuildStdlibMode.Runtime;
            else bir.Add(rest[i]);
        }
        if (!compileRefsSeen)
        {
            Console.Error.WriteLine("ilemit: --compile-refs is required; target metadata must not be inferred from the compiler host runtime");
            return 1;
        }
        // #84 Phase 1: give ilemit a diagnostic boundary. On any failure, print a clean one-line
        // `ilemit: <Type>.<method>: <message>` naming the declaration being emitted instead of a raw stack trace.
        // ILEMIT_TRACE enables pass breadcrumbs and keeps the full stack for debugging.
        var trace = Environment.GetEnvironmentVariable("ILEMIT_TRACE") != null;
        try
        {
            var files = new List<(string, CirFileDeclaration)>();
            foreach (var path in bir)
            {
                try { files.Add((path, CirFileCodec.Read(path))); }
                catch (Exception ex) { throw new InvalidDataException($"Cannot read CIR '{path}': {ex.Message}", ex); }
            }
            EmitCore(files, new IlEmitOptions
            {
                OutputDirectory = outDir, AssemblyName = asmName, CompileReferences = compileRefs,
                RuntimeReferences = runtimeRefs, TargetRid = targetRid, RidGraphPath = ridGraphPath,
                TargetFrameworkMoniker = targetFrameworkMoniker, TargetPlatform = targetPlatform,
                SupportedOsPlatform = supportedOsPlatform, AssemblyOptionsPath = assemblyOptionsPath,
                ReferenceAssemblyPath = referenceAssemblyPath, PortablePdbPath = portablePdbPath,
                JitDebugging = jitDebugging, Trace = trace, Diagnostic = WriteDiagnostic,
            }, mode);
            return 0;
        }
        catch (Exception ex)
        {
            if (trace) throw;
            Console.Error.WriteLine($"ilemit: {ex.Message}");
            return 1;
        }
    }

    static void WriteDiagnostic(IlEmitDiagnostic diagnostic)
    {
        if (diagnostic.Kind == IlEmitDiagnosticKind.Progress) Console.Out.WriteLine(diagnostic.Message);
        else
        {
            Console.Error.WriteLine(diagnostic.Message);
            if (diagnostic.Kind == IlEmitDiagnosticKind.Trace) Console.Error.Flush();
        }
    }

    // Multiple CIR files can target the SAME file class — a Kotlin multiplatform `expect`/`actual` split (the common
    // `_Comparisons.kt` and the platform `_ComparisonsClr.kt` both compile to `kotlin.comparisons._ComparisonsKt`).
    // Emitting them as separate files made the 2nd `DefineType` collide, silently dropping one file's methods (the
    // platform's inline primitive overloads `maxOf(int,int)` etc.). Merge same-file-class inputs into ONE so every
    // overload lands in the single emitted type. (Inline funcs are normal callable methods on CLR; metadata is stripped.)
    internal static List<CirFileDeclaration> MergeByFileClass(List<CirFileDeclaration> files,
        Dictionary<CirFileDeclaration, List<CirFileDeclaration>> mergedFrom)
    {
        var indices = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new List<CirFileDeclaration>();
        foreach (var file in files)
        {
            if (file.FileClass.Length > 0 && indices.TryGetValue(file.FileClass, out var index))
            {
                var first = result[index];
                var merged = first with {
                    DefinitionKey = first.DefinitionKey.HasValue ? first.DefinitionKey : file.DefinitionKey,
                    Methods = [.. first.Methods, .. file.Methods], Fields = [.. first.Fields, .. file.Fields],
                    Properties = Append(first.Properties, file.Properties), Types = [.. first.Types, .. file.Types],
                    AssemblyAttrs = Append(first.AssemblyAttrs, file.AssemblyAttrs),
                    LinkedResources = Append(first.LinkedResources, file.LinkedResources),
                    DefinitionReferences = Append(first.DefinitionReferences, file.DefinitionReferences),
                    Attrs = Append(first.Attrs, file.Attrs),
                };
                // Members keep their object identity; only the facade container is replaced.
                if (mergedFrom != null)
                {
                    if (!mergedFrom.Remove(first, out var originals)) originals = [first];
                    originals.Add(file);
                    mergedFrom.Add(merged, originals);
                }
                result[index] = merged;
            }
            else
            {
                if (file.FileClass.Length > 0) indices.Add(file.FileClass, result.Count);
                result.Add(file); // Empty-name synthetic containers are independent and retain input order.
            }
        }
        return result;
    }

    static DotKt.Cir.OptionalField<T[]> Append<T>(DotKt.Cir.OptionalField<T[]> first, DotKt.Cir.OptionalField<T[]> next)
        => !next.HasValue || next.Value.Length == 0 ? first
            : DotKt.Cir.OptionalField<T[]>.Of(first.HasValue ? [.. first.Value, .. next.Value] : next.Value);
}


// #84 Phase 1: a failure during body emission, tagged with WHICH declaration (`Type.method [node]`) was being
// emitted. Both CLI and hosted callers get the breadcrumb without having to extract private exception fields.
sealed class CirEmitException : Exception
{
    public CirEmitException(string decl, string message, Exception inner) : base($"{decl}: {message}", inner) { }
}

sealed partial class Emitter
{
    readonly string _outDir;
    readonly string _asmName;
    readonly string _targetFrameworkMoniker;
    readonly string _targetPlatform;
    readonly string _supportedOsPlatform;
    readonly ResourceSectionBuilder _nativeResources;
    readonly IReadOnlyList<SdkAssemblyOptions.ManagedResource> _managedResources;
    readonly IReadOnlyDictionary<string, string> _assemblyMetadata;
    readonly AssemblyVersions _versions;
    readonly IReadOnlyList<string> _friendAssemblies;
    readonly bool? _jitDebugging;
    readonly string _referenceAssemblyPath;
    readonly bool _stubBodies;
    // #335/#336: the exact compile-reference MetadataLoadContext is the sole source of external metadata identity.
    readonly TargetReferenceUniverse _target;
    Type Bcl(string fullName) => _target.CoreType(fullName);
    // bir2cir's RoundtripMetadata supplies ordinary CIR attrs/type-decls, including runtime declaration linkage and
    // representation associations. CompleteMetadata selectively filters compile-time-only carriers in runtime builds
    // while retaining user annotations. ilemit stamps the supplied CIR attrs without build-mode metadata policy.
    readonly Dictionary<string, TypeInfo> _types = new();
    readonly Dictionary<string, TypeInfo> _emittedMetadataTypes = new(StringComparer.Ordinal);
    ModuleBuilder _mod;

    // Crash localizer: Reflection.Emit can hard-CRASH the process (access violation, 0xC0000005) — uncatchable — on a
    // pathological reference (e.g. a WinRT/COM projection type) rather than throwing. With ILEMIT_TRACE set, each pass
    // step prints (flushed) to stderr, so the LAST line before the crash names the culprit type/method.
    readonly Action<IlEmitDiagnostic> _diagnostic;
    readonly bool _trace;
    void T(string message) { if (_trace) _diagnostic?.Invoke(new(IlEmitDiagnosticKind.Trace, "[ilemit] " + message)); }

    // #84 Phase 1 diagnostic breadcrumb: the declaration (and current node kind) being emitted, so a throw deep in
    // resolution surfaces as `ilemit: <Type>.<method> [node]: <message>`. Set at EmitMethodBody/EmitCtorBody head,
    // refined per node in EmitStmt/EmitExpr. This is pure error-path plumbing and does not affect valid emission.
    string _ctxType;
    string _ctxMethod;
    string _ctxNode;
    // #112 Phase 2: the decl's originating `File.kt:line` (from the CIR decl's `pos`), prefixed onto the breadcrumb so
    // an emit throw reads `ilemit: File.kt:42: Foo.bar [node]: <message>`. Without a source position, the
    // original input label provides context even if its file class was merged with another input.
    string _ctxPos;
    object _ctxDefinition;
    IReadOnlyList<(string OutputName, CirFileDeclaration Model)> _inputs;
    internal string CurrentDecl
    {
        get
        {
            var source = _ctxPos ?? OriginalInputName();
            return (string.IsNullOrEmpty(source) ? "" : source + ": ")
                + (_ctxType ?? "?") + "." + (_ctxMethod ?? "?") + (_ctxNode != null ? " [" + _ctxNode + "]" : "");
        }
    }

    string OriginalInputName()
    {
        foreach (var (name, file) in _inputs)
        {
            if (Contains(file)) return name;
            foreach (var type in file.Types)
                if (Contains(type)) return name;
        }
        return null;

        bool Contains(ICirContainer container) => _ctxDefinition switch
        {
            CirMethod method => container.DeclaredMethods.Any(item => ReferenceEquals(item, method)),
            CirConstructor ctor => container.DeclaredConstructors.Any(item => ReferenceEquals(item, ctor)),
            CirField field => container.DeclaredFields.Any(item => ReferenceEquals(item, field)),
            _ => false,
        };
    }

    static string PosOf(CirSourcePosition position)
        => position == null ? null : Path.GetFileName(position.F)
            + (position.L.HasValue && position.L.Value >= 0 ? ":" + position.L.Value : "");

    // per-method context
    MethodBodyIL _il;
    Type[] _argTypes = [];
    int _argOffset;
    readonly Dictionary<int, LocalBuilder> _locals = new();
    readonly record struct LocalMethodDefinition(TypeInfo Owner, DotKt.Cir.CirMethod Declaration, MethodBuilder Builder);
    readonly Dictionary<int, LocalMethodDefinition> _localMethodDefinitions = new();
    readonly record struct LocalFieldDefinition(TypeInfo Owner, FieldBuilder Builder);
    readonly Dictionary<int, LocalFieldDefinition> _localFieldDefinitions = new();
    readonly Dictionary<MethodInfo, Type[]> _mparams = new();   // declared param types per method (for call-site boxing)
    // Reflection.Emit represents a MethodDef anchored on a constructed TypeBuilder owner as a new MethodInfo whose
    // public surface cannot recover the originating unbaked MethodBuilder. Preserve that one-to-one token-construction
    // relationship when AnchorMethod creates it; generic MethodSpec emission must never rediscover the declaration by
    // name/arity after the exact CIR signature has already selected it.
    readonly Dictionary<MethodInfo, MethodInfo> _anchoredMethodDefinitions =
        new(ReferenceEqualityComparer.Instance);
    // Active return epilogues: a CIR return inside stores to its result local and leaves to the end label.
    // Loop/CFG transfer opcodes are supplied by CIR, not inferred from this stack.
    readonly Stack<(LocalBuilder result, Label end)> _tryStack = new();
    // Active physical loop anchors, keyed only by the exact CIR-authored identity.
    readonly List<(int id, Label cont, Label brk)> _loops = new();
    // CFG block-IR labels: `label`/`goto`/`brIf` (E-0.5). Forward references need every label defined up-front,
    // so EmitMethodBody/EmitCtorBody prescans the whole body. id -> IL Label. See docs/bir-cir-spec.md.
    Dictionary<int, Label> _cfgLabels;
    Type _methodRetType;
    TypeInfo _curTi;   // the TypeInfo whose method/ctor body is being emitted (for a synthesized-event accessor's backing field)
    // CIR declares the complete physical frame, including any captured outer slots. Names are metadata labels,
    // not identities: two source declarations may legitimately contribute identically named parameters.
    IReadOnlyList<GenericTypeParameterBuilder> EffectiveTps(TypeInfo ti) => ti.TypeParams;
    IReadOnlyList<GenericTypeParameterBuilder> _curTypeParams;
    IReadOnlyList<GenericTypeParameterBuilder> _curMethodParams;

    // The stdlib self-build mode, from `--build-stdlib` (mirrors bir2cir's BuildStdlibMode; separate assembly).
    public enum BuildStdlibMode { App, Metadata, Runtime }

    public Emitter(string outDir, string asmName, TargetReferenceUniverse target,
        BuildStdlibMode mode = BuildStdlibMode.App, string targetFrameworkMoniker = null,
        string targetPlatform = null, string supportedOsPlatform = null, ResourceSectionBuilder nativeResources = null,
        AssemblyVersions versions = null, bool? jitDebugging = null, string referenceAssemblyPath = null,
        string portablePdbPath = null, bool deterministic = false,
        IReadOnlyList<SdkAssemblyOptions.ManagedResource> managedResources = null,
        IReadOnlyDictionary<string, string> assemblyMetadata = null, Action<IlEmitDiagnostic> diagnostic = null,
        bool trace = false, IReadOnlyList<string> friendAssemblies = null)
    {
        _outDir = outDir; _asmName = asmName; _target = target;
        NativeSignatures = new(nominal: NativeSignatureLeaf);
        _targetFrameworkMoniker = string.IsNullOrWhiteSpace(targetFrameworkMoniker) ? null : targetFrameworkMoniker;
        _targetPlatform = string.IsNullOrWhiteSpace(targetPlatform) ? null : targetPlatform;
        _supportedOsPlatform = string.IsNullOrWhiteSpace(supportedOsPlatform) ? null : supportedOsPlatform;
        _nativeResources = nativeResources;
        _managedResources = managedResources;
        _assemblyMetadata = assemblyMetadata;
        _versions = versions;
        _friendAssemblies = friendAssemblies;
        _jitDebugging = jitDebugging;
        _referenceAssemblyPath = referenceAssemblyPath;
        _stubBodies = referenceAssemblyPath != null || mode == BuildStdlibMode.Metadata;
        _portablePdbPath = portablePdbPath;
        _deterministic = deterministic;
        _diagnostic = diagnostic;
        _trace = trace;
        _methodRetType = Bcl("System.Void");
        _stdlibAssembly = mode != BuildStdlibMode.App;       // both the metadata and runtime twins are stdlib artifacts
    }

    // A call to a generic method `fun <T> id(x:T)` carries `typeArgs` -> instantiate it (MakeGenericMethod).
    // `retType`/`paramTypes` give the SUBSTITUTED (concrete) signature, since the instantiation's own reflection
    // still reports `!!0` (and throws pre-bake) — needed so value args to `object`/concrete params get boxed.
    readonly bool _stdlibAssembly;

}
