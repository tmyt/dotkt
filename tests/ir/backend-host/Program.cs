using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text;
using DotKt.Bir;
using DotKt.Cir;

if (args is ["--physical-rejections", var directory, var references])
{
    PhysicalRejections.Verify(directory, references);
    return;
}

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
CirMethod ValueMethod(ICirExpression value, params CirParameter[] parameters) => new() {
    Name = "Value", Vis = "public", Static = true, Override = false, Virtual = false, Params = parameters, Ret = integer,
    Body = new ICirStatement[] { new CirReturn { Value = OptionalField<ICirExpression>.Of(value) } },
};
CirFileDeclaration Synthetic(string type, ICirExpression value, bool implementationOnly = false) => new() {
    FileClass = "", Methods = [], Fields = [],
    Types = [new() {
        Name = type, Kind = CirTypeKind.Class, Vis = "public", Generated = true, ImplementationOnly = implementationOnly,
        Methods = new CirMethod[] { ValueMethod(value) },
        Ctors = new CirConstructor[] { new() { Vis = "public", Params = [], Body = [] } },
        Fields = new CirField[] { new() { Name = "Storage", Type = integer, Static = true, Init = OptionalField<ICirExpression>.Of(value) } },
    }],
};

const string name = "HostedProbe";
var host = Path.Combine(output, "host");
var cli = Path.Combine(output, "cli");
var cliInputs = Path.Combine(output, "cli-inputs");
Directory.CreateDirectory(cliInputs);
var diagnostics = new List<IlEmitDiagnostic>();
var reports = new List<(Guid Mvid, IReadOnlyList<(object Declaration, int MetadataToken)> Rows)>();
var manifest = Path.Combine(output, "assembly-options.json");
File.WriteAllText(manifest, """{"outputType":"Exe","deterministic":true,"assemblyMetadata":{"Emission":"host parity"}}""");
var options = new IlEmitOptions {
    AssemblyName = name, OutputDirectory = host, CompileReferences = compileRefs, RuntimeReferences = runtimeRefs,
    TargetFrameworkMoniker = framework, JitDebugging = true, AssemblyOptionsPath = manifest,
    ReferenceAssemblyPath = Path.Combine(host, "ref", name + ".dll"),
    PortablePdbPath = Path.Combine(host, name + ".pdb"), Diagnostic = diagnostics.Add,
    ImplementationDefinitions = (mvid, rows) => reports.Add((mvid, rows)),
};

var publicFile = Synthetic("HostedPublic", Literal(17));
var implementationFile = Synthetic("HostedImplementation", Literal(25), implementationOnly: true);
var facade1 = new CirFileDeclaration { FileClass = "HostedFacade", Methods = [ValueMethod(Literal(31))], Fields = [], Types = [] };
var facade2 = new CirFileDeclaration { FileClass = facade1.FileClass, Methods = [ValueMethod(Literal(37), new CirParameter { Type = integer })], Fields = [], Types = [] };
var enumEntry = new CirEnumEntry { Name = "First", Ordinal = 0 };
var enumType = new CirTypeDeclaration { Name = "HostedEnum", Kind = CirTypeKind.Enum, Entries = new[] { enumEntry } };
var enumFile = new CirFileDeclaration { FileClass = "", Methods = [], Fields = [], Types = [enumType] };
(string OutputName, CirFileDeclaration Model)[] synthetic = [
    ("synthetic", publicFile), ("synthetic", implementationFile), ("synthetic", enumFile),
    ("first", facade1), ("second", facade2)];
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
Require(reports.Count == 0, "Hosted emission reported definition rows before publishing the implementation PE.");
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
var implementationMetadata = pe.GetMetadataReader();
var (mvid, rows) = reports.Single();
Require(mvid == implementationMetadata.GetGuid(implementationMetadata.GetModuleDefinition().Mvid) &&
    mvid != metadata.GetGuid(metadata.GetModuleDefinition().Mvid), "Reported MVID does not identify the finalized implementation image.");
int Token(object declaration) => rows.Single(row => ReferenceEquals(row.Declaration, declaration)).MetadataToken;
foreach (var file in new[] { publicFile, implementationFile })
{
    var type = file.Types.Single();
    var emitted = runtime.GetType(type.Name, throwOnError: true)!;
    Require(Token(type) == emitted.MetadataToken && Token(type.Methods.Value.Single()) == emitted.GetMethod("Value")!.MetadataToken &&
        Token(type.Ctors.Value.Single()) == emitted.GetConstructor(Type.EmptyTypes)!.MetadataToken &&
        Token(type.Fields.Value.Single()) == emitted.GetField("Storage")!.MetadataToken,
        $"Wrong definition relations for {type.Name}.");
    Require(!rows.Any(row => row.MetadataToken == emitted.TypeInitializer!.MetadataToken || ReferenceEquals(row.Declaration, file)),
        "An emitter-only type initializer or unmaterialized file class was attributed to a CIR declaration.");
}
var emittedEnum = runtime.GetType(enumType.Name, throwOnError: true)!;
Require(Token(enumType) == emittedEnum.MetadataToken && Token(enumEntry) == emittedEnum.GetField(enumEntry.Name)!.MetadataToken,
    "Wrong enum definition relations.");
var emittedFacade = runtime.GetType(facade1.FileClass, throwOnError: true)!;
Require(Token(facade1) == emittedFacade.MetadataToken && Token(facade2) == emittedFacade.MetadataToken &&
    Token(facade1.Methods.Single()) == emittedFacade.GetMethod("Value", Type.EmptyTypes)!.MetadataToken &&
    Token(facade2.Methods.Single()) == emittedFacade.GetMethod("Value", [typeof(int)])!.MetadataToken,
    "Shared facade emission lost an input or confused its same-named overloads.");
var (entryFile, entryMethod) = lowered.SelectMany(file => file.Model.Methods.Where(method => method.EntryPoint.OrDefault())
    .Select(method => (file.Model, method))).Single();
var entryDefinition = implementationMetadata.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(Token(entryMethod)));
Require(MetadataTokens.GetToken(entryDefinition.GetDeclaringType()) == Token(entryFile) &&
    implementationMetadata.GetString(entryDefinition.Name) == entryMethod.Name &&
    !rows.Any(row => row.MetadataToken == pe.PEHeaders.CorHeader!.EntryPointTokenOrRelativeVirtualAddress),
    "Application entry declaration did not point to the emitted method, or the CLR startup wrapper was attributed to CIR.");

using var symbols = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(options.PortablePdbPath!));
var pdb = symbols.GetMetadataReader();
var codeView = pe.ReadDebugDirectory().Single(row => row.Type == DebugDirectoryEntryType.CodeView);
var id = new BlobContentId(pdb.DebugMetadataHeader!.Id);
Require(pe.ReadCodeViewDebugDirectoryData(codeView).Guid == id.Guid && codeView.Stamp == id.Stamp &&
    pdb.MethodDebugInformation.Any(handle => pdb.GetMethodDebugInformation(handle).GetSequencePoints().Any(point => !point.IsHidden)),
    "The hosted DLL and Portable PDB do not share an identity or lack Kotlin source points.");
Console.WriteLine("Hosted emission: deterministic DLL/ref/PDB, CLI diagnostics, failure recovery and implementation definition relations passed.");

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
    Console.WriteLine("Hosted access helpers: standalone and A/B/A DLL/ref/PDB agree with reused and fresh sessions (decoder limits 4 and 1).");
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
