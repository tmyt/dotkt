using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotKt.Build;

var root = Path.GetFullPath(args[0]);
var references = File.ReadAllLines(args[1]);
var runtime = File.ReadAllLines(args[2]);
const string module = "EditTest";
using var lowering = Bir2Cir.CreateSession(new BirLoweringOptions {
    AssemblyName = module, CompileReferences = references, TargetRuntime = BirTargetRuntime.FromFrameworkMoniker(args[3]),
});

var baseline = Compile("before", reverse: false);
var next = Compile("after", reverse: true);
var changes = baseline.Match(next, out var reason) ?? throw new Exception(reason);
Require(changes.ChangedCandidateMethods.Count == 4, "Expected an overload, a closure, a spliced argument and a moved body.");
using var pe = new PEReader(File.OpenRead(Path.Combine(root, "before", module + ".dll")));
var reader = pe.GetMetadataReader();
Require(changes.PreviousModule == reader.GetGuid(reader.GetModuleDefinition().Mvid), "Not the implementation MVID.");

int Selected(string text)
{
    var doc = next.Documents.Single();
    var literal = doc.Literals.Single(l => l.Value == text);
    var origin = next.BodyOwners[(doc.Path, literal.OwnerPath)];
    var edited = next.Definitions[origin];
    Require(changes.ChangedCandidateMethods.Contains(edited), $"No update for {text}.");
    return changes.CandidateToPrevious[edited];
}

var first = Selected("changed overload");
var sibling = Selected("updated ");
var inlined = Selected("changed argument");
foreach (var dependency in runtime) System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(dependency);
var live = System.Reflection.Assembly.LoadFrom(Path.Combine(root, "before", module + ".dll")).ManifestModule;
Require((string)live.ResolveMethod(first)!.Invoke(null, ["text"])! == "first", "Wrong overload.");
var closure = live.ResolveMethod(sibling)!;
var receiver = Activator.CreateInstance(closure.DeclaringType!, 42);
Require((string)closure.Invoke(receiver, [])! == "A 42", "Wrong sibling closure.");
Require((string)live.ResolveMethod(inlined)!.Invoke(null, [])! == "inline argument", "Did not follow the splice.");
Require(changes.CandidateToPrevious.Any(pair => pair.Value == first && pair.Key != first &&
    baseline.Definitions.Values.Contains(pair.Key)), "Fixture must move the selected method to another definition's old row.");
Require(baseline.Definitions.Keys.Any(e => e.Kind == BirDefinitionOriginKind.LocalFunction), "No local function.");
Require(baseline.Definitions.Keys.Any(e => e.Kind == BirDefinitionOriginKind.GeneratedMethod &&
    e.GeneratedRole == "ExistentialSlot"), "No selected generic projection.");

var document = next.Documents.Single();
string Owner(string value) => document.Literals.Single(l => l.Value == value).OwnerPath;
foreach (var text in new[] { "duplicate", "storage copy" })
    Require(!next.BodyOwners.ContainsKey((document.Path, Owner(text))), $"Only part of {text} would be edited.");
var moved = next.BodyOwners[(document.Path, Owner("moved body"))];
Require(moved.GeneratedRole == "ConstraintEntry", "Selected the facade instead of the moved body.");
Selected("moved body");
var forwarder = next.Definitions.Single(d => d.Key.GeneratedRole == "ExistentialForwarder" && d.Key.Path == Owner("echo"));
Require(!changes.ChangedCandidateMethods.Contains(forwarder.Value), "An unchanged generated method was selected.");
var bridgeToken = changes.CandidateToPrevious[forwarder.Value];
var open = live.ResolveMethod(bridgeToken)!.DeclaringType!;
var box = open.MakeGenericType(open.GetGenericArguments().Select(_ => typeof(string)).ToArray());
var bridge = box.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly).Single(m => m.MetadataToken == bridgeToken);
var oldOutput = Console.Out;
using var output = new StringWriter();
try
{
    Console.SetOut(output);
    var value = bridge.Invoke(Activator.CreateInstance(box, "instance"), ["argument"]);
    Require((string)value! == "argument", "Forwarder did not invoke the selected implementation.");
}
finally { Console.SetOut(oldOutput); }
Require(output.ToString().Trim() == "echo", "Lost the external call in the bridge target.");
var path = document.Literals.Single(l => l.Value == "updated ").OwnerPath;
var missing = next with { BodyOwners = next.BodyOwners.Remove((document.Path, path)) };
Require(baseline.Match(missing, out _) == null, "A mixed edit with a missing link must not partially match.");
Console.WriteLine("Edit correspondence: overloads, local, projection, inline argument and sibling closures passed.");

EditImage Compile(string key, bool reverse)
{
    var inputs = Directory.GetFiles(Path.Combine(root, key + "-bir"), "*.bir.msgpack").Select(BirBuffer.Read).ToArray();
    var batch = KotcEditOrigins.Bind(Path.Combine(root, key + ".json"), inputs);
    var links = new EditLinks(batch);
    var files = lowering.LowerWithOrigins(inputs, links.Lowered);
    // Change physical order only. The MethodDef at the candidate RID belongs
    // to another source definition in the loaded assembly.
    if (reverse)
        files = files.Select(f => (f.OutputName, f.Model with { Methods = f.Model.Methods.Reverse().ToArray() })).ToArray();

    var directory = Path.Combine(root, key);
    IlEmit.Emit(files, new IlEmitOptions {
        AssemblyName = module, OutputDirectory = directory, CompileReferences = references,
        RuntimeReferences = runtime, TargetFrameworkMoniker = args[3], Library = true, JitDebugging = true,
        ReferenceAssemblyPath = Path.Combine(directory, "ref", module + ".dll"),
        ImplementationDefinitions = links.Emitted,
    });
    return links.Image ?? throw new Exception("Missing implementation report.");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
