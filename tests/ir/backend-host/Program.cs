using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text;
using DotKt.Bir;
using DotKt.Cir;

var (birDirectory, compileList, runtimeList, output, emitter, framework) =
    (args[0], args[1], args[2], Path.GetFullPath(args[3]), args[4], args[5]);
var checkAccessHelperRepeat = args is [_, _, _, _, _, _, "--check-access-helper-repeat"];
var inputs = Directory.GetFiles(birDirectory, checkAccessHelperRepeat ? "*.bir.json" : "*.bir.msgpack").Order(StringComparer.Ordinal)
    .Select(BirBuffer.Read).ToArray();
var compileRefs = File.ReadAllLines(compileList);
var runtimeRefs = File.ReadAllLines(runtimeList);
var loweringOptions = new BirLoweringOptions {
    CompileReferences = compileRefs, TargetRuntime = BirTargetRuntime.FromFrameworkMoniker(framework),
    MaxDegreeOfParallelism = checkAccessHelperRepeat ? 1 : null,
};
var lowered = Bir2Cir.Lower(inputs, loweringOptions);
var integer = new TypeNode.Fqn("System.Int32");

CirConstant Literal(int value) => new() { Type = integer, Value = new AttributeArgument.Int32Value(value) };
CirFileDeclaration Synthetic(string type, ICirExpression value, bool implementationOnly = false) => new() {
    FileClass = "", Methods = [], Fields = [],
    Types = [new() {
        Name = type, Kind = CirTypeKind.Class, Vis = "public", ImplementationOnly = implementationOnly,
        Methods = new CirMethod[] { new() {
            Name = "Value", Vis = "public", Static = true, Override = false, Virtual = false, Params = [], Ret = integer,
            Body = new ICirStatement[] { new CirReturn { Value = OptionalField<ICirExpression>.Of(value) } },
        } },
    }],
};

const string name = "HostedProbe";
var host = Path.Combine(output, "host");
var cli = Path.Combine(output, "cli");
var cliInputs = Path.Combine(output, "cli-inputs");
Directory.CreateDirectory(cliInputs);
var diagnostics = new List<IlEmitDiagnostic>();
var manifest = Path.Combine(output, "assembly-options.json");
File.WriteAllText(manifest, """{"outputType":"Exe","deterministic":true,"assemblyMetadata":{"Emission":"host parity"}}""");
var options = new IlEmitOptions {
    AssemblyName = name, OutputDirectory = host, CompileReferences = compileRefs, RuntimeReferences = runtimeRefs,
    TargetFrameworkMoniker = framework, JitDebugging = true, AssemblyOptionsPath = manifest,
    ReferenceAssemblyPath = Path.Combine(host, "ref", name + ".dll"),
    PortablePdbPath = Path.Combine(host, name + ".pdb"), Diagnostic = diagnostics.Add,
};

(string OutputName, CirFileDeclaration Model)[] synthetic = [
    ("synthetic", Synthetic("HostedPublic", Literal(17))),
    ("synthetic", Synthetic("HostedImplementation", Literal(25), implementationOnly: true))];
(string OutputName, CirFileDeclaration Model)[] files = [.. lowered, .. synthetic];
string[] artifacts = [name + ".dll", Path.Combine("ref", name + ".dll"), name + ".pdb"];

// Fail writing the PDB after processing valid input and opening the reference universe.
var blocker = Path.Combine(output, "not-a-directory");
File.WriteAllText(blocker, "blocked PDB output");
var badOptions = options with {
    OutputDirectory = Path.Combine(output, "failed"), ReferenceAssemblyPath = null,
    PortablePdbPath = Path.Combine(blocker, name + ".pdb"), Diagnostic = null,
};
IOException? failure = null;
try { IlEmit.Emit(files, badOptions); }
catch (IOException ex) when (ex.Message.Contains(blocker, StringComparison.Ordinal)) { failure = ex; }
Require(failure != null, "Hosted emission did not identify the blocked PDB output path.");
IlEmit.Emit(files, options);

// Only the independent CLI comparison uses files. The hosted images were
// emitted directly from the objects returned by Lower and the synthetic CIR.
var cliFiles = files.Select((file, index) => {
    var input = Path.Combine(cliInputs, $"{index}.cir.msgpack");
    CirFileCodec.Write(input, file.Model, CirFileFormat.MessagePack);
    return input;
}).ToArray();

var cliOptions = options with {
    OutputDirectory = cli, ReferenceAssemblyPath = Path.Combine(cli, "ref", name + ".dll"),
    PortablePdbPath = Path.Combine(cli, name + ".pdb"),
};
var success = RunCli(cliOptions, cliFiles);
Require(success.Code == 0, success.Error);
Require(diagnostics.Count(d => d.Kind == IlEmitDiagnosticKind.Progress) == 2,
    "Hosted emission did not report the implementation and reference image.");
Require(Normalized(success.Output, cli) == string.Join('\n', diagnostics.Where(d => d.Kind == IlEmitDiagnosticKind.Progress)
    .Select(d => Normalized(d.Message, host))), "CLI and host progress diagnostics differ.");
Require(Normalized(success.Error, cli) == string.Join('\n', diagnostics.Where(d => d.Kind != IlEmitDiagnosticKind.Progress)
    .Select(d => Normalized(d.Message, host))), "CLI and host reference diagnostics differ.");
foreach (var relative in artifacts)
    Require(File.ReadAllBytes(Path.Combine(host, relative)).SequenceEqual(File.ReadAllBytes(Path.Combine(cli, relative))),
        $"Deterministic CLI and host outputs differ: {relative}");

var cliFailure = RunCli(badOptions, cliFiles);
Require(cliFailure.Code == 1 && Normalized(cliFailure.Error).EndsWith($"ilemit: {failure!.Message}", StringComparison.Ordinal),
    $"CLI did not report the same emission failure: {cliFailure.Error}");

var image = Path.Combine(host, name + ".dll");
var runtime = AssemblyLoadContext.Default.LoadFromAssemblyPath(image);
Require((int)runtime.GetType("HostedPublic", true)!.GetMethod("Value")!.Invoke(null, null)! == 17 &&
    (int)runtime.GetType("HostedImplementation", true)!.GetMethod("Value")!.Invoke(null, null)! == 25,
    "The synthetic declarations were not independently emitted.");
using var reference = new PEReader(File.OpenRead(options.ReferenceAssemblyPath!));
var metadata = reference.GetMetadataReader();
var typeNames = metadata.TypeDefinitions.Select(handle => metadata.GetString(metadata.GetTypeDefinition(handle).Name)).ToArray();
Require(typeNames.Contains("HostedPublic") && !typeNames.Contains("HostedImplementation") &&
    metadata.ManifestResources.Any(handle => metadata.GetString(metadata.GetManifestResource(handle).Name) == "DotKt.KotlinMetadata"),
    "The reference image lost a published declaration or Kotlin metadata, or retained the implementation-only type.");

using var pe = new PEReader(File.OpenRead(image));
using var symbols = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(options.PortablePdbPath!));
var pdb = symbols.GetMetadataReader();
var codeView = pe.ReadDebugDirectory().Single(row => row.Type == DebugDirectoryEntryType.CodeView);
var id = new BlobContentId(pdb.DebugMetadataHeader!.Id);
Require(pe.ReadCodeViewDebugDirectoryData(codeView).Guid == id.Guid && codeView.Stamp == id.Stamp &&
    pdb.MethodDebugInformation.Any(handle => pdb.GetMethodDebugInformation(handle).GetSequencePoints().Any(point => !point.IsHidden)),
    "The hosted DLL and Portable PDB do not share an identity or lack Kotlin source points.");
Console.WriteLine("Hosted emission: deterministic DLL/ref/PDB and CLI diagnostics match; failure recovery and synthetic declarations passed.");

if (checkAccessHelperRepeat)
{
    var implementation = pe.GetMetadataReader();
    var methodNames = implementation.MethodDefinitions.Select(handle => implementation.GetString(implementation.GetMethodDefinition(handle).Name)).ToArray();
    Require(methodNames.Any(method => method.StartsWith("dotkt$unsafe$", StringComparison.Ordinal)) &&
        methodNames.Count(method => method.StartsWith("dotkt$super$", StringComparison.Ordinal)) >= 2 &&
        implementation.TypeDefinitions.Any(handle => implementation.GetString(implementation.GetTypeDefinition(handle).Name)
            .StartsWith("dotkt$unsafe$holder$", StringComparison.Ordinal)), "The hosted probe did not exercise all access helper forms.");
    // B changes a label only. Keep every logical input path and the reference
    // universe fixed, so A must compare byte-for-byte without normalizing names.
    var alternate = inputs.ToArray();
    var edited = Array.FindIndex(alternate, input => Path.GetFileName(input.Name) == "TargetUniverseProbe.bir.json");
    Require(edited >= 0, "The hosted probe could not locate the input to edit.");
    var original = Encoding.UTF8.GetString(alternate[edited].Content.Span);
    var replacement = original.Replace("\"target-universe\"", "\"target-universe-B\"", StringComparison.Ordinal);
    Require(replacement != original, "The alternate module did not change the output label.");
    alternate[edited] = alternate[edited] with { Content = Encoding.UTF8.GetBytes(replacement) };
    foreach (var reuse in new[] { true, false })
    {
        var sessionOptions = loweringOptions with { MaxDegreeOfParallelism = reuse ? 4 : 1 };
        using var shared = reuse ? Bir2Cir.CreateSession(sessionOptions) : null;
        for (var index = 0; index < 3; index++)
        {
            using var fresh = reuse ? null : Bir2Cir.CreateSession(sessionOptions);
            var repeatDir = Path.Combine(output, $"repeat-{(reuse ? "shared" : "fresh")}-{index}");
            var isAlternate = index == 1;
            var module = (shared ?? fresh)!.Lower(isAlternate ? alternate : inputs);
            IlEmit.Emit([.. module, .. synthetic], options with {
                OutputDirectory = repeatDir, ReferenceAssemblyPath = Path.Combine(repeatDir, artifacts[1]),
                PortablePdbPath = Path.Combine(repeatDir, artifacts[2]), Diagnostic = null,
            });
            bool MatchesBaseline(string relative) => File.ReadAllBytes(Path.Combine(host, relative)).SequenceEqual(
                File.ReadAllBytes(Path.Combine(repeatDir, relative)));
            if (isAlternate) Require(!MatchesBaseline(artifacts[0]), "The alternate module emitted the baseline PE.");
            else foreach (var relative in artifacts)
                Require(MatchesBaseline(relative), $"Repeated access helper output differs in {Path.GetFileName(repeatDir)}: {relative}");
        }
    }
    Console.WriteLine("Hosted access helpers: standalone and A/B/A DLL/ref/PDB agree with reused and fresh sessions and serial/parallel decoding.");
}

(int Code, string Output, string Error) RunCli(IlEmitOptions emit, IEnumerable<string> inputs)
{
    var command = new List<string> { emit.OutputDirectory, emit.AssemblyName,
        "--compile-refs", string.Join(';', emit.CompileReferences), "--runtime-refs", string.Join(';', emit.RuntimeReferences),
        "--target-framework-moniker", emit.TargetFrameworkMoniker!, "--jit-debugging", "true",
        "--assembly-options", emit.AssemblyOptionsPath! };
    if (emit.ReferenceAssemblyPath is { } referencePath) command.AddRange(["--reference-assembly", referencePath]);
    if (emit.PortablePdbPath is { } pdbPath) command.AddRange(["--portable-pdb", pdbPath]);
    command.AddRange(inputs);
    var response = Path.Combine(cliInputs, "emit.rsp");
    File.WriteAllLines(response, command.Select(arg => "\"" + arg.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""));
    var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
    start.ArgumentList.Add(emitter);
    start.ArgumentList.Add("@" + response);
    start.Environment.Remove("ILEMIT_TRACE");
    using var process = Process.Start(start)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
}

static string Normalized(string message, string? output = null) =>
    (output == null ? message : message.Replace(output, "<output>", StringComparison.Ordinal))
        .Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
