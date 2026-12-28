using System.Reflection;
using System.Reflection.Metadata;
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
var compileReferences = File.ReadAllLines(Path.Combine(root, "references.txt")).Append(reference).ToArray();
var runtimeReferences = new[] { stdlib, reference };
var plan = new BackendPlan(compileReferences, runtimeReferences, AssemblyName, Release: true,
    ReflectionRestricted: false, framework, TargetPlatform: null, SupportedOsPlatform: null, TargetRid: null,
    RidGraphPath: null, options, JitDebugging: true);
var a = Path.Combine(root, "A", "A.bir.msgpack");
var b = Path.Combine(root, "B", "B.bir.msgpack");
var broken = Path.Combine(root, "failure", "PInvokeUnsupportedType.bir.msgpack");

var freshA = Module("fresh-A", a);
var fresh = new List<BackendDiagnostic>();
HostedBackend.Run(new(plan, freshA), fresh.Add, default);
RequireSuccess(fresh);

var warmA = WithExport(Module("warm-A", a), "json");
var first = new List<BackendDiagnostic>();
using (var session = HostedBackend.OpenSession(plan))
{
    // Both lowering and the fresh per-request emitter must use the ordered lists from session opening.
    compileReferences[^1] = runtimeReferences[^1] = Path.Combine(root, "not-a-reference.dll");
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

    var canceled = Module("canceled", a);
    using (var cancellation = new CancellationTokenSource())
    {
        try
        {
            session.Run(canceled, _ => cancellation.Cancel(), cancellation.Token);
            throw new Exception("The backend ignored cancellation from the current request's diagnostic callback.");
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancellation.Token) { }
    }
    Require(!File.Exists(Implementation(canceled)), "A canceled module emitted an image.");

    var warmB = Module("warm-B", b) with { PortablePdbPath = null };
    var second = new List<BackendDiagnostic>();
    session.Run(warmB, second.Add, default);
    RequireSuccess(second);
    CheckExecution(warmB, "first:2", "FirstSelection");
    Require(!File.Exists(Path.Combine(warmB.OutputDirectory, AssemblyName + ".pdb")),
        "The backend emitted an unrequested PDB.");
    Require(!File.ReadAllBytes(Implementation(warmA)).SequenceEqual(File.ReadAllBytes(Implementation(warmB))),
        "The new module emitted the previous module's declarations.");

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
    Require(emptyDiagnostics.All(d => d.Kind != BackendDiagnosticKind.Error && !SnapshotDiagnostic(d)),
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
    d.Message.StartsWith("bir2cir: ref-reader collapse", StringComparison.Ordinal);

static void RequireSuccess(List<BackendDiagnostic> diagnostics)
{
    Require(diagnostics.All(d => d.Kind != BackendDiagnosticKind.Error),
        string.Join(Environment.NewLine, diagnostics.Select(d => d.Message)));
    Require(diagnostics.Count(SnapshotDiagnostic) == 1, "The fixed reference notice was not replayed once.");
}

static IEnumerable<BackendDiagnostic> Normalized(IEnumerable<BackendDiagnostic> diagnostics, BackendModuleRequest request) =>
    diagnostics.Select(d => d with { Message = d.Message.Replace(request.OutputDirectory, "<output>", StringComparison.Ordinal) });

static void EqualOutputs(BackendModuleRequest baseline, BackendModuleRequest actual)
{
    Equal(Implementation(baseline), Implementation(actual));
    Equal(baseline.ReferenceAssemblyPath!, actual.ReferenceAssemblyPath!);
    Equal(baseline.PortablePdbPath!, actual.PortablePdbPath!);

    static void Equal(string left, string right) => Require(File.ReadAllBytes(left).SequenceEqual(File.ReadAllBytes(right)),
        $"Fresh and warm artifacts differ: {left} and {right}");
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
