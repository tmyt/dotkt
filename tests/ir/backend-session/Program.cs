using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text.Json;
using DotKt.Build;

const string AssemblyName = "SessionClient";
const string Provider = "SessionProvider.dll";
var (root, stdlib, framework) = (args[0], args[1], args[2]);
var reference = Path.Combine(root, "active", Provider);
Directory.CreateDirectory(Path.GetDirectoryName(reference)!);
File.Copy(Path.Combine(root, "first", Provider), reference, overwrite: true);

var resource = Path.Combine(root, "resource.txt");
File.WriteAllText(resource, "backend session resource");
var options = Path.Combine(root, "client-options.json");
File.WriteAllText(options, JsonSerializer.Serialize(new
{
    outputType = "Library",
    deterministic = true,
    managedResources = new[] { new { name = "session.resource", path = resource, isPublic = true } },
}));
var satellite = WriteSatellite(root);
var unreadable = Path.Combine(root, "UnreadableCopyLocal.dll");
File.WriteAllBytes(unreadable, [0]);
var compileReferences = File.ReadAllLines(Path.Combine(root, "references.txt")).Append(satellite).Append(reference).ToArray();
var runtimeReferences = new[] { stdlib, satellite, unreadable, reference };
var plan = new BackendPlan(compileReferences, runtimeReferences, AssemblyName, Release: true,
    ReflectionRestricted: true, framework, TargetPlatform: null, SupportedOsPlatform: null, TargetRid: null,
    RidGraphPath: null, options, JitDebugging: true);
var a = Path.Combine(root, "A", "A.bir.msgpack");
var b = Path.Combine(root, "B", "B.bir.msgpack");
var broken = Path.Combine(root, "failure", "PInvokeUnsupportedType.bir.msgpack");

var missing = Path.Combine(root, "not-a-reference.dll");
var failedSetupReports = new List<BackendDiagnostic>();
try
{
    HostedBackend.Run(new(plan with { CompileReferences = [satellite, missing] }, Module("failed-setup", a)), diagnostic =>
    {
        failedSetupReports.Add(diagnostic);
        throw new InvalidOperationException("failure reporting the earlier reference notice");
    }, default);
    throw new Exception("The backend ignored a missing compile reference.");
}
catch (ArgumentException ex) when (ex.Message.Contains(missing, StringComparison.Ordinal)) { }
Require(failedSetupReports.Count == 1 && SnapshotDiagnostic(failedSetupReports[0]),
    "Preparation diagnostics were not delivered once before propagating the setup failure.");

var freshA = Module("fresh-A", a);
var fresh = new List<BackendDiagnostic>();
HostedBackend.Run(new(plan, freshA), fresh.Add, default);
RequireSuccess(fresh);
Require(fresh.Single(d => d.Message.StartsWith("ilemit runtime: skipping satellite reference ", StringComparison.Ordinal))
    .Kind == BackendDiagnosticKind.Trace, "A routine emitter reference skip must remain a trace.");
Require(fresh.Single(d => d.Message.StartsWith("ilemit runtime: skipping unreadable copy-local reference ",
    StringComparison.Ordinal)).Kind == BackendDiagnosticKind.Information,
    "An unreadable copy-local reference notice must remain visible without escalating to a build warning.");

var warmA = WithExport(Module("warm-A", a), "json");
var first = new List<BackendDiagnostic>();
using (var session = HostedBackend.OpenSession(plan))
{
    // Both lowering and the fresh per-request emitter must use the ordered lists from session opening.
    compileReferences[^1] = runtimeReferences[^1] = missing;
    var original = new InvalidOperationException("first callback failure");
    var reports = 0;
    try
    {
        session.Run(Module("report-failure", a), diagnostic =>
        {
            Require(SnapshotDiagnostic(diagnostic), "Expected a reference notice before module lowering.");
            throw ++reports == 1 ? original : new InvalidOperationException("unwinding re-entered the callback");
        }, default);
        throw new Exception("The backend swallowed its caller's exception.");
    }
    catch (InvalidOperationException ex) when (ReferenceEquals(ex, original)) { }
    Require(reports == 1, "The backend called a failed reporter again with another buffered notice.");

    session.Run(warmA, first.Add, default);
    compileReferences[^1] = runtimeReferences[^1] = reference;
    RequireSuccess(first);
    Require(File.ReadAllLines(warmA.CirOutputsManifest!).Any(path => path.EndsWith("A.cir.json") && File.Exists(path)),
        "Explicit CIR export lost the module.");
    EqualOutputs(freshA, warmA);
    CheckExecution(warmA, "first:1", "FirstSelection");
    var firstCount = first.Count;

    var failed = Module("failed", b, broken);
    var failure = new List<BackendDiagnostic>();
    session.Run(failed, failure.Add, default);
    var error = failure.Single(d => d.Kind == BackendDiagnosticKind.Error);
    Require(error.Code == "DOTKTPINVOKE001" && Path.GetFileName(error.File) == "PInvokeUnsupportedType.kt"
        && error.Line > 0 && error.Column > 0, "The failed request lost its typed lowering diagnostic.");
    Require(!File.Exists(Implementation(failed)), "A failed module emitted an image.");

    var canceled = Module("canceled", b);
    var canceledDiagnostics = new List<BackendDiagnostic>();
    using (var cancellation = new CancellationTokenSource())
    {
        try
        {
            session.Run(canceled, diagnostic =>
            {
                canceledDiagnostics.Add(diagnostic);
                // The enum warning is produced after transforming the module, not during snapshot replay.
                if (EnumWarning(diagnostic)) cancellation.Cancel();
            }, cancellation.Token);
            throw new Exception("The backend ignored cancellation from the current request's diagnostic callback.");
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancellation.Token) { }
    }
    RequireSuccess(canceledDiagnostics, enumWarnings: 1);
    Require(!File.Exists(Implementation(canceled)), "A canceled module emitted an image.");

    var warmB = Module("warm-B", b) with { PortablePdbPath = null };
    var second = new List<BackendDiagnostic>();
    session.Run(warmB, second.Add, default);
    RequireSuccess(second, enumWarnings: 1);
    CheckExecution(warmB, "first:2", "FirstSelection");
    Require(!File.Exists(Path.Combine(warmB.OutputDirectory, AssemblyName + ".pdb")),
        "The backend emitted an unrequested PDB.");
    Require(!File.ReadAllBytes(Implementation(warmA)).SequenceEqual(File.ReadAllBytes(Implementation(warmB))),
        "The new module emitted the previous module's declarations.");
    var freshB = Module("fresh-B", b) with { PortablePdbPath = null };
    var freshBReports = new List<BackendDiagnostic>();
    HostedBackend.Run(new(plan, freshB), freshBReports.Add, default);
    RequireSuccess(freshBReports, enumWarnings: 1);
    EqualOutputs(freshB, warmB);
    Require(Normalized(freshBReports, freshB).SequenceEqual(Normalized(second, warmB)),
        "Fresh and warm B diagnostics differ.");

    var repeatA = Module("repeat-A", a);
    var repeat = new List<BackendDiagnostic>();
    session.Run(repeatA, repeat.Add, default);
    RequireSuccess(repeat);
    EqualOutputs(freshA, repeatA);
    Require(Normalized(fresh, freshA).SequenceEqual(Normalized(first, warmA))
        && Normalized(fresh, freshA).SequenceEqual(Normalized(repeat, repeatA)) && first.Count == firstCount,
        "Fresh and repeated diagnostics differ, or an earlier request received another request's diagnostics.");

    var empty = WithExport(warmB with { BirInputs = [] }, "msgpack");
    var emptyDiagnostics = new List<BackendDiagnostic>();
    session.Run(empty, emptyDiagnostics.Add, default);
    Require(emptyDiagnostics.All(d => d.Kind != BackendDiagnosticKind.Error && !SnapshotDiagnostic(d) && !EnumWarning(d)),
        "An empty module performed lowering or reported a stale diagnostic.");
    Require(File.ReadAllLines(empty.CirOutputsManifest!).Length == 0, "Empty input exported the previous module.");
    CheckExecution(empty, expected: null);
    using var referenceImage = new PEReader(File.OpenRead(empty.ReferenceAssemblyPath!));
    var metadata = referenceImage.GetMetadataReader();
    Require(!metadata.MethodDefinitions.Any(handle => metadata.GetString(metadata.GetMethodDefinition(handle).Name) == "answer"),
        "Empty input did not replace the previous reference assembly.");
}

// The next plan uses the same path but a different producer image and CLR name for the selected Kotlin declaration.
using (File.Open(reference, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
File.Copy(Path.Combine(root, "second", Provider), reference, overwrite: true);
using (var next = HostedBackend.OpenSession(plan))
{
    var nextA = Module("next-A", Path.Combine(root, "next-A-bir", "A.bir.msgpack"));
    var diagnostics = new List<BackendDiagnostic>();
    next.Run(nextA, diagnostics.Add, default);
    RequireSuccess(diagnostics);
    CheckExecution(nextA, "second:1", "SecondSelection");
}
Console.WriteLine("Hosted backend session: DLL/ref/PDB parity, diagnostic isolation, recovery, empty output and reference replacement passed.");

BackendModuleRequest Module(string name, params string[] inputs)
{
    var dir = Path.Combine(root, name);
    return new(inputs, dir, Path.Combine(dir, "ref", AssemblyName + ".dll"),
        Path.Combine(dir, AssemblyName + ".pdb"), null, null, null);
}

static BackendModuleRequest WithExport(BackendModuleRequest module, string format) => module with
{
    CirFormat = format,
    CirExportDirectory = Path.Combine(module.OutputDirectory, "cir"),
    CirOutputsManifest = Path.Combine(module.OutputDirectory, "cir-manifest"),
};

static string Implementation(BackendModuleRequest module) => Path.Combine(module.OutputDirectory, AssemblyName + ".dll");

static bool SnapshotDiagnostic(BackendDiagnostic d) =>
    d.Message.StartsWith("bir2cir: ref-reader collapse", StringComparison.Ordinal) ||
    d.Message.StartsWith("bir2cir: skipping satellite reference SessionProvider.resources.dll", StringComparison.Ordinal);

static bool EnumWarning(BackendDiagnostic d) => d.Code == "DOTKTENUM001";

static void RequireSuccess(List<BackendDiagnostic> diagnostics, int enumWarnings = 0)
{
    Require(diagnostics.All(d => d.Kind != BackendDiagnosticKind.Error),
        string.Join(Environment.NewLine, diagnostics.Select(d => d.Message)));
    var notices = diagnostics.Where(SnapshotDiagnostic).ToArray();
    Require(notices.Length == 2 && notices.Distinct().Count() == 2 && notices.All(d => d.Kind == BackendDiagnosticKind.Trace),
        "Both fixed reference traces must be replayed once.");
    var warnings = diagnostics.Where(EnumWarning).ToArray();
    Require(warnings.Length == enumWarnings && warnings.All(d => d.Kind == BackendDiagnosticKind.Warning),
        $"Expected {enumWarnings} DOTKTENUM001 warning(s) in this request, got {warnings.Length}.");
}

static IEnumerable<BackendDiagnostic> Normalized(IEnumerable<BackendDiagnostic> diagnostics, BackendModuleRequest request) =>
    diagnostics.Select(d => d with { Message = d.Message.Replace(request.OutputDirectory, "<output>", StringComparison.Ordinal) });

static void EqualOutputs(BackendModuleRequest baseline, BackendModuleRequest actual)
{
    Equal(Implementation(baseline), Implementation(actual));
    Equal(baseline.ReferenceAssemblyPath!, actual.ReferenceAssemblyPath!);
    if (baseline.PortablePdbPath != null) Equal(baseline.PortablePdbPath, actual.PortablePdbPath!);

    static void Equal(string left, string right) => Require(File.ReadAllBytes(left).SequenceEqual(File.ReadAllBytes(right)),
        $"Fresh and warm artifacts differ: {left} and {right}");
}

static string WriteSatellite(string directory)
{
    const string name = "SessionProvider.resources";
    var metadata = new MetadataBuilder();
    metadata.AddModule(0, metadata.GetOrAddString(name + ".dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
    metadata.AddAssembly(metadata.GetOrAddString(name), new Version(1, 0, 0, 0), metadata.GetOrAddString("fr"),
        default, default, AssemblyHashAlgorithm.None);
    metadata.AddTypeDefinition(TypeAttributes.NotPublic, default, metadata.GetOrAddString("<Module>"), default,
        MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
    var image = new BlobBuilder();
    new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
        new MetadataRootBuilder(metadata), new BlobBuilder()).Serialize(image);
    var path = Path.Combine(directory, name + ".dll");
    File.WriteAllBytes(path, image.ToArray());
    return path;
}

void CheckExecution(BackendModuleRequest module, string? expected, string? selectedMember = null)
{
    var context = new AssemblyLoadContext("backend session probe", isCollectible: true);
    try
    {
        Load(stdlib);
        var producer = Load(reference);
        if (selectedMember != null)
            Require(producer.GetTypes().SelectMany(type => type.GetMethods(
                BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                .Any(method => method.Name == selectedMember), "The producer did not publish the expected CLR name.");
        var image = Load(Implementation(module));
        var method = image.GetTypes().SelectMany(type => type.GetMethods(
            BindingFlags.Public | BindingFlags.DeclaredOnly | BindingFlags.Static)).SingleOrDefault(m => m.Name == "answer");
        Require(expected == null ? method == null : (string?)method?.Invoke(null, null) == expected,
            $"'{Implementation(module)}' did not invoke the selected producer declaration for '{expected}'.");
        using var payload = image.GetManifestResourceStream("session.resource");
        Require(payload != null && new StreamReader(payload).ReadToEnd() == "backend session resource",
            "The backend lost the managed resource in the fixed emit options.");

        Assembly Load(string path)
        {
            using var file = File.OpenRead(path);
            return context.LoadFromStream(file);
        }
    }
    finally { context.Unload(); }
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
