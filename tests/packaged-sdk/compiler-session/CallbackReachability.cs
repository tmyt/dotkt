using DotKt.Build;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

internal static class CallbackReachability
{
    internal static async Task Check(CompilerSession compiler, string path, string original)
    {
        long revision = 300;
        async Task<CompilationArtifacts> Compile(string setup, string call, string capture, int value, int marker = 1)
        {
            File.WriteAllText(path, original + "\n" + $$"""
                fun escapeFactory(primary: IntArray, secondary: IntArray): () -> Int {
                    {{setup.Replace("VALUE", value.ToString(System.Globalization.CultureInfo.InvariantCulture))}}
                    return { {{call}} + {{capture}}[0] }
                }
                fun escapeMarker() = {{marker}}
                """ + "\n");
            var result = await compiler.CompileAsync(compiler.Capture(revision++));
            return result.Artifacts ?? throw new InvalidOperationException(string.Join('\n', result.Diagnostics));
        }

        async Task CheckPath(string name, string setup, string call, bool opaque, bool sharedHelper)
        {
            using var baseline = await Compile(setup, call, "primary", 5);
            using var edits = new EditSession(baseline.AssemblyPath, baseline.Image);
            using var image = new PEReader(File.OpenRead(baseline.AssemblyPath));
            using var stream = File.OpenRead(baseline.AssemblyPath);
            var app = new AssemblyLoadContext(name, isCollectible: false).LoadFromStream(stream);
            var metadata = image.GetMetadataReader();
            var row = metadata.MethodDefinitions.Single(h =>
                metadata.GetString(metadata.GetMethodDefinition(h).Name) == "escapeFactory");
            var factory = app.ManifestModule.ResolveMethod(MetadataTokens.GetToken(row))!;
            Delegate Make() => (Delegate)factory.Invoke(null, [new[] { 10 }, new[] { 100 }])!;
            var escaped = Make();
            Require(Equals(escaped.DynamicInvoke(), 15), name + ": initial callback");

            void Apply(PendingUpdate update)
            {
                MetadataUpdater.ApplyUpdate(app, update.Metadata.AsSpan(), update.IL.AsSpan(), []);
                edits.Complete(update, applied: true);
            }

            using var swap = await Compile(setup, call, "secondary", 5);
            var result = edits.Prepare(swap.AssemblyPath, swap.Image);
            if (opaque)
            {
                Require(result is RestartRequired refusal && refusal.Reason.Contains("capture storage", StringComparison.Ordinal) &&
                    edits.Generation == 0 && Equals(escaped.DynamicInvoke(), 15),
                    name + ": recreation accepted without a proved child dependency");
                using var recovery = await Compile(setup, call, "primary", 5, marker: 2);
                var repaired = edits.Prepare(recovery.AssemblyPath, recovery.Image);
                Require(repaired is PendingUpdate, name + ": refusal prevented an independent update: " + repaired);
                Apply((PendingUpdate)repaired);
                return;
            }
            Require(result is PendingUpdate, name + ": proved outer recreation was refused: " + result);
            Apply((PendingUpdate)result);
            using var edit = await Compile(setup, call, "secondary", 20);
            result = edits.Prepare(edit.AssemblyPath, edit.Image);
            if (sharedHelper)
            {
                Require(result is RestartRequired refusal && refusal.Reason.Contains("escaped", StringComparison.Ordinal) &&
                    edits.Generation == 1 && Equals(escaped.DynamicInvoke(), 15),
                    name + ": shared creator was patched despite the escaped route");
            }
            else
            {
                Require(result is PendingUpdate update && !update.RecreatedCallbacks.IsEmpty,
                    name + ": protected implementation was not versioned and reported: " + result);
                Apply((PendingUpdate)result);
                Require(Equals(escaped.DynamicInvoke(), 15) && Equals(Make().DynamicInvoke(), 120),
                    name + ": escaped callback observed a newer child");
            }
        }

        try
        {
            await CheckPath("opaque", """
                val child: () -> Int = { VALUE }
                fun opaqueSource(callback: () -> Int): () -> Int = callback
                val alias = opaqueSource(child)
                val wrapper: () -> Int = { alias() }
                """, "wrapper()", opaque: true, sharedHelper: false);
            await CheckPath("widened", "val child: Any = { VALUE }", "(child as () -> Int)()", opaque: false, sharedHelper: false);
            await CheckPath("container", "val children = arrayOf<() -> Int>({ VALUE })", "children[0]()",
                opaque: true, sharedHelper: false);
            await CheckPath("hoisted", "fun child(): () -> Int = { VALUE }", "child()()", opaque: false, sharedHelper: true);
            await CheckPath("local body", "fun child(): Int = VALUE", "child()", opaque: false, sharedHelper: true);
        }
        finally { File.WriteAllText(path, original); }

        Console.WriteLine("Escaped callback reachability through opaque, widened and hoisted paths: PASS");
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
