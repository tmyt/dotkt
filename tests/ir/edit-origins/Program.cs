using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Build;

var root = Path.GetFullPath(args[0]);
var references = File.ReadAllLines(args[1]);
var runtime = File.ReadAllLines(args[2]);
const string module = "EditTest";
using var lowering = Bir2Cir.CreateSession(new BirLoweringOptions {
    AssemblyName = module, CompileReferences = references, TargetRuntime = BirTargetRuntime.FromFrameworkMoniker(args[3]),
});

var original = Compile("before", reverse: false);
using var pe = new PEReader(File.OpenRead(Path.Combine(root, "before", module + ".dll")));
var reader = pe.GetMetadataReader();
var baseline = Cached(original, reader);
Require(Cached(original with { HasUnlinkedAdapters = true }, reader).HasUnlinkedAdapters,
    "The initial generation must keep incomplete adapter linkage.");
var next = Compile("after", reverse: true);
using var editedPe = new PEReader(File.OpenRead(Path.Combine(root, "after", module + ".dll")));
var editedReader = editedPe.GetMetadataReader();
var changes = baseline.Match(next, out var reason) ?? throw new Exception(reason);
Require(changes.ChangedCandidateMethods.Count == 4, "Expected an overload, a closure, a spliced argument and a moved body.");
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
CheckMaterializedCarrier(baseline, next, changes);
Require(changes.CandidateToPrevious.Any(pair => pair.Value == first && pair.Key != first &&
    baseline.Definitions.Values.Contains(pair.Key)), "Fixture must move the selected method to another definition's old row.");
// Both classes have a field with the same name and type. Reversing the emitted types moves their rows.
var movedOwners = new HashSet<string>();
foreach (var (origin, current) in next.Definitions)
{
    if (origin is not { Role: "property-field", Kind: BirDefinitionOriginKind.Declaration }) continue;
    var prior = baseline.Definitions[origin];
    var owner = editedReader.GetFieldDefinition((FieldDefinitionHandle)MetadataTokens.EntityHandle(current)).GetDeclaringType();
    var oldOwner = reader.GetFieldDefinition((FieldDefinitionHandle)MetadataTokens.EntityHandle(prior)).GetDeclaringType();
    Require(changes.CandidateToPrevious[current] == prior &&
        changes.CandidateToPrevious[MetadataTokens.GetToken(owner)] == MetadataTokens.GetToken(oldOwner),
        "A property field did not retain its declaring type across PDB reload.");
    if (current != prior) movedOwners.Add(reader.GetString(reader.GetTypeDefinition(oldOwner).Name));
}
Require(movedOwners.IsSupersetOf(["Root", "Moving"]), "Both same-named fields must move to new rows.");
Require(baseline.Definitions.Keys.Any(e => e.Kind == BirDefinitionOriginKind.LocalFunction), "No local function.");
Require(baseline.Definitions.Keys.Any(e => e.Kind == BirDefinitionOriginKind.GeneratedMethod &&
    e.GeneratedRole == "ExistentialSlot"), "No selected generic projection.");

var document = next.Documents.Single();
string Owner(string value) => document.Literals.Single(l => l.Value == value).OwnerPath;
foreach (var text in new[] { "duplicate", "storage copy" })
    Require(!next.BodyOwners.ContainsKey((document.Path, Owner(text))), $"Only part of {text} would be edited.");
Require(next.NonUniqueBodies.TryGetValue((document.Path, Owner("duplicate")), out var placements) &&
    placements.Length > 1, "The source must retain all the materializations, not pick the first one.");
var moved = next.BodyOwners[(document.Path, Owner("moved body"))];
Require(moved.GeneratedRole == "KotlinBase", "Selected a forwarding slot instead of the moved body.");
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
CheckOrderedRegions(document);
CheckGroupedCreator(next, document);
CheckStateBoundaries(baseline, next);
Require(baseline.Match(next with { HasUnlinkedAdapters = true }, out _) == null &&
    (baseline with { HasUnlinkedAdapters = true }).Match(next, out _) == null,
    "Incomplete generated adapter links on either side must prevent matching.");
Require(baseline.Match(next with { HasUnprovedOrderedUses = true }, out _) == null,
    "A candidate with an unproved region must not fall through to otherwise valid edits.");
Require((baseline with { HasUnprovedOrderedUses = true }).Match(next, out _) == null,
    "An unproved baseline region may get registrations from an otherwise editable document.");
Console.WriteLine("Edit correspondence: overloads, local, projection, inline arguments, materialized carriers and sibling closures passed.");

void CheckMaterializedCarrier(EditImage before, EditImage after, EditCorrespondence match)
{
    var oldType = Carrier(before);
    var newType = Carrier(after);
    Require(oldType != newType && MetadataTokens.EntityHandle(oldType).Kind == HandleKind.TypeDefinition &&
        MetadataTokens.EntityHandle(newType).Kind == HandleKind.TypeDefinition &&
        match.CandidateToPrevious[newType] == oldType,
        "The materialized argument should select its previous physical TypeDef.");
    var type = editedReader.GetTypeDefinition((TypeDefinitionHandle)MetadataTokens.EntityHandle(newType));
    var methods = type.GetMethods().Select(h => MetadataTokens.GetToken(h)).ToArray();
    Require(methods.Length > 0 && !match.ChangedCandidateMethods.Overlaps(methods) &&
        !match.ReplacementMethods.Overlaps(methods), "A type correspondence must not authorize updating its methods.");

    static int Carrier(EditImage image)
    {
        var doc = image.Documents.Single();
        var argument = doc.Literals.Single(l => l.Value == "materialized ").OwnerPath;
        Require(!image.BodyOwners.ContainsKey((doc.Path, argument)),
            "The escaped inline argument must not acquire its own editable body.");
        return image.Definitions.Single(d => d.Key.Document == doc.Path && d.Key.Path == argument &&
            d.Key.Kind == BirDefinitionOriginKind.MaterializedClosureType).Value;
    }
}

static EditImage Cached(EditImage image, MetadataReader implementation)
{
    var records = EditImageFile.Write(image);
    var symbols = new MetadataBuilder();
    foreach (var (parent, kind, value) in records)
        symbols.AddCustomDebugInformation(MetadataTokens.EntityHandle(parent), symbols.GetOrAddGuid(kind),
            symbols.GetOrAddBlob(value));
    var rows = new int[MetadataTokens.TableCount];
    foreach (var table in new[] { TableIndex.Module, TableIndex.TypeDef, TableIndex.MethodDef, TableIndex.Field })
        rows[(int)table] = implementation.GetTableRowCount(table);
    var buffer = new BlobBuilder();
    new PortablePdbBuilder(symbols, [.. rows], default, idProvider: null).Serialize(buffer);
    using var pdb = MetadataReaderProvider.FromPortablePdbImage(buffer.ToImmutableArray());
    var restored = EditImageFile.Read(pdb.GetMetadataReader(), implementation.GetGuid(implementation.GetModuleDefinition().Mvid));
    var replay = EditImageFile.Write(restored);
    Require(records.Count == replay.Count && records.Zip(replay).All(pair =>
        pair.First.Parent == pair.Second.Parent && pair.First.Kind == pair.Second.Kind &&
        pair.First.Value.AsSpan().SequenceEqual(pair.Second.Value)), "Edit records did not round-trip in canonical order.");
    Require(restored.StructuralEdits == StructuralEditPolicy.Unsupported, "Host edit policy leaked into the PDB.");
    return restored;
}

void CheckStateBoundaries(EditImage before, EditImage after)
{
    before = before with { StructuralEdits = StructuralEditPolicy.Grouped };
    after = after with { StructuralEdits = StructuralEditPolicy.Grouped };
    var oldBoundary = Cached(WithBoundary(before, out int oldMethod), reader) with { StructuralEdits = before.StructuralEdits };
    var newBoundary = WithBoundary(after, out int newMethod);
    Require(oldMethod != newMethod, "The retained boundary body must move to another physical row.");
    var preserved = oldBoundary.Match(newBoundary, out var reason) ?? throw new Exception(reason);
    Require(preserved.CandidateToPrevious[newMethod] == oldMethod && preserved.RecreateState.IsEmpty,
        "The retained boundary should follow its body without requiring recreation.");
    const string mismatch = "An existing body gained or lost its state boundary.";
    Require(oldBoundary.Match(after, out reason) is null && reason == mismatch,
        $"A retained body lost its boundary: expected the boundary mismatch, got {reason ?? "success"}.");
    Require(before.Match(newBoundary, out reason) is null && reason == mismatch,
        $"A retained body gained a boundary: expected the boundary mismatch, got {reason ?? "success"}.");

    static EditImage WithBoundary(EditImage image, out int method)
    {
        var doc = image.Documents.Single();
        var literal = doc.Literals.Single(l => l.Value == "1");
        var owner = image.BodyOwners[(doc.Path, literal.OwnerPath)];
        var load = image.LiteralLoads[(doc.Path, literal.Path)];
        method = image.Definitions[owner];
        Require(load.Method == method, "The test boundary must be an emitted load in the selected body.");
        // Project only the adapter's boundary assertion. The method, source
        // correspondence and physical load all come from the compiled fixture.
        return image with { StateBoundaries = image.StateBoundaries.Add((owner.Document, owner.Path), load) };
    }
}

static void CheckGroupedCreator(EditImage image, EditDocument document)
{
    var value = document.Literals.Single(l => l.Value == "changed argument");
    var site = value.OwnerPath;
    var creator = image.BodyOwners[(document.Path, site)];
    Require(creator.Path != site && document.Bodies.Any(b => b.OwnerPath == site),
        "The fixture must carry a separately authored region in a retained physical creator.");
    var oldDocument = document with { Bodies = [.. document.Bodies.Select(b => b with { GeneratedIntArguments = [1] })] };
    var shifted = oldDocument with { Bodies = [.. oldDocument.Bodies.Select(b => b.OwnerPath == site
        ? b with { GeneratedIntArguments = [2] } : b)] };
    var before = image with { Documents = [oldDocument], StructuralEdits = StructuralEditPolicy.Grouped };
    var after = before with { Documents = [shifted] };
    // Replacing a method installs the whole expansion even if the edit
    // itself creates no callbacks and the inline source is unchanged.
    var replacement = shifted with { Sha256 = "saved", Bodies = [.. shifted.Bodies.Select(b =>
        b.OwnerPath == creator.Path ? b with { Sha256 = "modified body" } : b)] };
    after = after with { Documents = [replacement] };
    Require(before.Match(after, out _) == null,
        "A physical replacement ignored a changed group inside its inline region.");
    var load = image.LiteralLoads[(document.Path, value.Path)];
    var boundaries = image.StateBoundaries.Add((creator.Document, creator.Path), load);
    var applied = (before with { StateBoundaries = boundaries }).Match(
        after with { StateBoundaries = boundaries }, out var reason) ?? throw new Exception(reason);
    Require(applied.RecreatedCallbacks.IsEmpty && applied.ReplacementMethods.Contains(load.Method) &&
        applied.RecreateState.Keys.Single() == load.Method,
        "An expanded region must recreate only its linked creator's boundary.");
}

static void CheckOrderedRegions(EditDocument document)
{
    var a = new EditOrderedMember("a", "children.kt", "0/1");
    var b = new EditOrderedMember("b", "children.kt", "0/2");
    var c = new EditOrderedMember("c", "children.kt", "0/3");
    EditDocument Layout(string exact, EditOrderedMember[]? members, string parent = "same") =>
        document with { OrderedRegions = new(parent, [new("owner", exact, members)]) };
    var old = Layout("old", [a, b]);
    Require(OrderedRegionEdit.Match(old, Layout("reordered", [b, c, a]), out var selected) && selected == "owner",
        "One attested registration body should permit insertion and movement.");
    Require(OrderedRegionEdit.Match(old, Layout("empty", []), out selected) && selected == "owner",
        "A region can remove all of its registrations.");
    Require(!OrderedRegionEdit.Match(old, Layout("moved", [a, b], "other"), out _), "Changed parent.");
    Require(!OrderedRegionEdit.Match(old, Layout("duplicate", [a, b with { Key = "a" }]), out _), "Duplicate key.");
    Require(!OrderedRegionEdit.Match(old, Layout("rebind", [a with { Declaration = "0/3" }, b]), out _), "Key rebind.");
    Require(!OrderedRegionEdit.Match(old, Layout("rekey", [a with { Key = "d" }, b]), out _), "Changed key.");
    Require(!OrderedRegionEdit.Match(old, Layout("unproved", null), out _), "Missing member proof.");
    Require(!OrderedRegionEdit.Match(old, Layout("old", [a with { Declaration = "0/3" }, b]), out _),
        "Matching syntax does not excuse changed declaration binding.");
}

EditImage Compile(string key, bool reverse)
{
    var inputs = Directory.GetFiles(Path.Combine(root, key + "-bir"), "*.bir.msgpack").Select(BirBuffer.Read).ToArray();
    var batch = KotcEditOrigins.Bind(Path.Combine(root, key + ".json"), inputs);
    var links = new EditLinks(batch);
    var files = lowering.LowerWithOrigins(inputs, links.Lowered);
    // Move both MethodDef and TypeDef rows without changing the source.
    if (reverse)
        files = files.Select(f => (f.OutputName, f.Model with {
            Methods = f.Model.Methods.Reverse().ToArray(), Types = f.Model.Types.Reverse().ToArray(),
        })).ToArray();

    var directory = Path.Combine(root, key);
    IlEmit.Emit(files, new IlEmitOptions {
        AssemblyName = module, OutputDirectory = directory, CompileReferences = references,
        RuntimeReferences = runtime, TargetFrameworkMoniker = args[3], Library = true, JitDebugging = true,
        ReferenceAssemblyPath = Path.Combine(directory, "ref", module + ".dll"),
        ImplementationDefinitions = links.Emitted,
        ImplementationConstant = links.Constant,
        ImplementationUses = links.Uses,
    });
    return links.Image ?? throw new Exception("Missing implementation report.");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
