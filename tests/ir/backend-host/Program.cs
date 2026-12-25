using System.Reflection;
using DotKt.Cir;

var inputs = Directory.GetFiles(args[0], "*.bir.msgpack").Order(StringComparer.Ordinal)
    .Select(path => new BirBuffer(path, File.ReadAllBytes(path), BirFormat.MessagePackDeflate)).ToArray();
var lowered = Bir2Cir.Lower(inputs, File.ReadAllLines(args[1]));
if (lowered.Count == 0 || typeof(CirFileDeclaration).Assembly.GetName().Name != "DotKt.Ir")
    throw new InvalidOperationException("Lower must return typed CIR from DotKt.Ir.");

// No public Emit entry point yet. Bind the emitter's real typed input directly,
// without serialization or any conversion of the lowering result.
var merge = Assembly.Load("ilemit").GetType("IlEmit", throwOnError: true)!
    .GetMethod("MergeByFileClass", BindingFlags.Static | BindingFlags.NonPublic,
        [typeof(List<CirFileDeclaration>)])!
    .CreateDelegate<Func<List<CirFileDeclaration>, List<CirFileDeclaration>>>();
foreach (var (_, model) in lowered)
    if (!ReferenceEquals(model, merge([model]).Single()))
        throw new InvalidOperationException("ilemit did not accept the exact CIR object returned by Lower.");

Console.WriteLine("Lower and ilemit share typed CIR instances.");
