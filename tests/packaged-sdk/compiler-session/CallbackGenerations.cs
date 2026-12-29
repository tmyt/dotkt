using DotKt.Build;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

public static class CallbackGenerations
{
    public static async Task Check(CompilerSession compiler, string path, string original)
    {
        const string initial = "clicks + primary[0]";
        string Source(string expression, int siblingOffset) => original + "\n" + $$"""
            private val callbackSubscriptions = ArrayList<() -> Int>()
            fun callbackSubscriptionCount(): Int = callbackSubscriptions.size

            private fun callbackPair(first: () -> Int, second: () -> Int): Array<() -> Int> {
                callbackSubscriptions.add(first)
                return arrayOf(first, second)
            }

            fun callbackFactory(primary: IntArray, secondary: IntArray): () -> (() -> Array<() -> Int>) = {
                {
                    var clicks = 0
                    callbackPair({ clicks++; {{expression}} }, { clicks + {{siblingOffset}} })
                }
            }

            fun capturedCallback(primary: IntArray, secondary: IntArray, count: IntArray): () -> Int {
                val child: () -> Int = { run { ++count[0] + {{(expression == initial ? 5 : 20)}} } }
                return { child() + {{(expression == initial ? "primary" : "secondary")}}[0] }
            }
            """ + "\n";

        int revision = 200;
        async Task<CompilationArtifacts> Compile(string expression, int siblingOffset = 0)
        {
            File.WriteAllText(path, Source(expression, siblingOffset));
            var output = await compiler.CompileAsync(compiler.Capture(revision++));
            return output.Artifacts ?? throw new InvalidOperationException(string.Join('\n', output.Diagnostics));
        }

        try
        {
            using var baseline = await Compile(initial);
            using var session = new EditSession(baseline.AssemblyPath, baseline.Image);
            using var pe = new PEReader(File.OpenRead(baseline.AssemblyPath));
            var metadata = pe.GetMetadataReader();
            var factoryRow = metadata.MethodDefinitions.Single(h => metadata.GetString(metadata.GetMethodDefinition(h).Name) == "callbackFactory");
            int factoryToken = MetadataTokens.GetToken(factoryRow);
            var context = new AssemblyLoadContext(nameof(CallbackGenerations), isCollectible: false);
            using var image = File.OpenRead(baseline.AssemblyPath);
            var app = context.LoadFromStream(image);
            var factory = app.ManifestModule.ResolveMethod(factoryToken)!;
            var primary = new[] { 10 };
            var secondary = new[] { 100 };
            var count = new[] { 0 };
            var captured = app.ManifestModule.ResolveMethod(MetadataTokens.GetToken(metadata.MethodDefinitions.Single(
                h => metadata.GetString(metadata.GetMethodDefinition(h).Name) == "capturedCallback")))!;
            var subscriptionCount = app.ManifestModule.ResolveMethod(MetadataTokens.GetToken(metadata.MethodDefinitions.Single(
                h => metadata.GetString(metadata.GetMethodDefinition(h).Name) == "callbackSubscriptionCount")))!;
            int subscribed = 0;
            Delegate CaptureChild() => (Delegate)captured.Invoke(null, [primary, secondary, count])!;
            Delegate Make() => (Delegate)factory.Invoke(null, [primary, secondary])!;
            static Delegate Open(Delegate outer) => (Delegate)outer.DynamicInvoke()!;
            Delegate[] Pair(Delegate creator)
            {
                var pair = ((Array)creator.DynamicInvoke()!).Cast<Delegate>().ToArray();
                Require(Equals(subscriptionCount.Invoke(null, []), ++subscribed), "A creator duplicated a subscription.");
                return pair;
            }
            var oldestOuter = Make();
            var oldestCreator = Open(oldestOuter);
            var oldest = Pair(oldestCreator);
            var capturesOldChild = CaptureChild();
            Expect(oldest, 11, 1);
            Require(Equals(capturesOldChild.DynamicInvoke(), 16), "Unexpected initial captured callback.");

            var addedRows = new HashSet<int>();
            async Task Save(string expression, bool refuseFirst = false, int siblingOffset = 0)
            {
                using var next = await Compile(expression, siblingOffset);
                if (refuseFirst)
                {
                    var lackingCreator = next.Image with { DefinitionUses = [] };
                    var refusal = session.Prepare(next.AssemblyPath, lackingCreator);
                    Require(refusal is RestartRequired && session.Generation == 0,
                        "An update missing the emitted creator proof changed the live generation.");
                    Expect(oldest, 12, 2);
                }
                var result = session.Prepare(next.AssemblyPath, next.Image);
                if (result is not PendingUpdate update)
                    throw new InvalidOperationException($"Callback capture edit to '{expression}' was refused: {result}");
                if (refuseFirst)
                {
                    session.Complete(update, applied: false);
                    var retry = session.Prepare(next.AssemblyPath, next.Image);
                    Require(session.Generation == 0 && retry is PendingUpdate pending &&
                        update.RecreatedCallbacks.SequenceEqual(pending.RecreatedCallbacks),
                        "Discarding a prepared recreation changed the acknowledged callback plan.");
                    update = (PendingUpdate)retry;
                }
                Require(update.Methods.Contains(factoryToken) == (siblingOffset == 0),
                    "Recreation did not stop at the first stable live creator.");
                using var provider = MetadataReaderProvider.FromMetadataImage(update.Metadata);
                var delta = provider.GetMetadataReader();
                var freshRows = delta.GetEditAndContinueMapEntries()
                    .Where(h => h.Kind is HandleKind.TypeDefinition or HandleKind.FieldDefinition)
                    .Where(h => MetadataTokens.TryGetTableIndex(h.Kind, out var table) &&
                        MetadataTokens.GetRowNumber(h) > metadata.GetTableRowCount(table))
                    .Select(MetadataTokens.GetToken);
                foreach (int row in freshRows)
                    Require(addedRows.Add(row), $"A retired live row 0x{row:x8} was used a second time.");
                MetadataUpdater.ApplyUpdate(app, update.Metadata.AsSpan(), update.IL.AsSpan(), []);
                session.Complete(update, applied: true);
                Require(Equals(subscriptionCount.Invoke(null, []), subscribed), "Applying an update replayed a subscription.");
            }

            await Save("clicks + secondary[0]", refuseFirst: true);
            var swappedOuter = Make();
            var swapped = Pair(Open(swappedOuter));
            Expect(swapped, 101, 1);
            Require(swapped[1].Method.MetadataToken == oldest[1].Method.MetadataToken,
                "An unchanged sibling that shares the right cell was duplicated.");
            Expect(oldest, 13, 3);
            Expect(Pair(Open(oldestOuter)), 11, 1);
            Require(Equals(capturesOldChild.DynamicInvoke(), 17) && Equals(CaptureChild().DynamicInvoke(), 123),
                "The escaped parent lost the implementation of the callback it captured.");

            await Save("clicks + primary[0] + secondary[0]");
            Expect(Pair(Open(Make())), 111, 1);
            Expect(swapped, 102, 2);
            Expect(Pair(Open(swappedOuter)), 101, 1);

            await Save("clicks");
            var lifted = Pair(Open(Make()));
            Expect(lifted, 1, 1);
            Expect(Pair(oldestCreator), 11, 1);

            await Save(initial);
            Expect(Pair(Open(Make())), 11, 1);
            Expect(lifted, 2, 2);
            await Save("clicks + 2 * secondary[0]");
            var latest = Make();
            Expect(Pair(Open(latest)), 201, 1);
            Expect(oldest, 14, 4);
            // The sibling was shared when the old outer closure was retired.
            // Changing it in a later save must not patch that escaped route.
            await Save("clicks + 2 * secondary[0]", siblingOffset: 50);
            Expect(Pair(Open(latest)), 201, 51);
            Expect(Pair(Open(oldestOuter)), 11, 1);
            Expect(oldest, 15, 5);
            Require(addedRows.Count != 0, "No fresh closure rows were observed.");
        }
        finally { File.WriteAllText(path, original); }

        Console.WriteLine("Callback capture generations and escaped nested factories: PASS");
    }

    static void Expect(Delegate[] pair, int first, int second) =>
        Require(pair.Length == 2 && Equals(pair[0].DynamicInvoke(), first) && Equals(pair[1].DynamicInvoke(), second),
            "A callback observed the wrong generation or a detached mutable cell.");

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
