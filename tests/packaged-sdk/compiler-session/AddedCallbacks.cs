using DotKt.Build;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

public static class AddedCallbacks
{
    internal static string Source(string original, int? increment, bool recreateFactory = false) => original + "\n" + $$"""
        class HotReloadButton(private val action: () -> Int, private val content: () -> String) {
            fun click(): Int = action()
            fun label(): String = content()
        }

        class HotReloadButtons {
            private var first: HotReloadButton? = null
            private var second: HotReloadButton? = null

            fun add(action: () -> Int, content: () -> String) {
                val button = HotReloadButton(action, content)
                if (first == null) first = button
                else {
                    check(second == null)
                    second = button
                }
            }

            fun snapshot(): Array<HotReloadButton> {
                val head = checkNotNull(first)
                val tail = second
                return if (tail == null) arrayOf(head) else arrayOf(head, tail)
            }
        }

        fun installHotReloadButtons(state: IntArray, board: HotReloadButtons) {
            board.add({ state[0]++; state[0] }, { "first" })
        {{(increment is int step ? "    board.add({ state[0] += " + step + "; state[0] }, { \"next\" })\n" : "")}}}

        fun buildHotReloadButtons(state: IntArray): Array<HotReloadButton> {
            val board = HotReloadButtons()
            installHotReloadButtons(state, board)
            return board.snapshot()
        }

        fun makeHotReloadInstaller(primary: IntArray, secondary: IntArray): (HotReloadButtons) -> Unit = { board ->
            board.add({ primary[0]++; primary[0] }, { "factory-first" })
        {{(recreateFactory ? "    board.add({ secondary[0] += 4; secondary[0] }, { \"factory-next\" })\n" : "")}}}

        fun buildFromHotReloadInstaller(install: (HotReloadButtons) -> Unit): Array<HotReloadButton> {
            val board = HotReloadButtons()
            install(board)
            return board.snapshot()
        }
        """ + "\n";

    public static async Task Check(CompilerSession compiler, string path, string original)
    {
        int revision = 100;
        async Task<CompilationArtifacts> Compile(int? increment, bool recreateFactory = false)
        {
            File.WriteAllText(path, Source(original, increment, recreateFactory));
            var output = await compiler.CompileAsync(compiler.Capture(revision++));
            return output.Artifacts ?? throw new InvalidOperationException(
                $"Callback fixture compilation failed ({output.Status}): {string.Join('\n', output.Diagnostics)}");
        }

        try
        {
            using var baseline = await Compile(null);
            using var edits = new EditSession(baseline.AssemblyPath, baseline.Image);
            // LiveEdits keeps a different App.dll loaded in the default context.
            // Never load the candidate implementation in either context.
            var context = new AssemblyLoadContext(nameof(AddedCallbacks), isCollectible: false);
            using var input = File.OpenRead(baseline.AssemblyPath);
            var app = context.LoadFromStream(input);
            using var image = new PEReader(File.OpenRead(baseline.AssemblyPath));
            var md = image.GetMetadataReader();
            MethodInfo Entry(string name) => (MethodInfo)app.ManifestModule.ResolveMethod(MetadataTokens.GetToken(
                md.MethodDefinitions.Single(h => md.GetString(md.GetMethodDefinition(h).Name) == name)))!;
            var build = Entry("buildHotReloadButtons");
            int install = Entry("installHotReloadButtons").MetadataToken;
            var makeInstaller = Entry("makeHotReloadInstaller");
            var buildFromInstaller = Entry("buildFromHotReloadInstaller");
            object[] Build(int[] state) => (object[])build.Invoke(null, [state])!;
            var existing = new[] { 7 };
            var first = Build(existing).Single();
            var click = first.GetType().GetMethod("click")!;
            var label = first.GetType().GetMethod("label")!;
            void Invoke(object button, string text, int value)
            {
                Require(Equals(label.Invoke(button, null), text) && Equals(click.Invoke(button, null), value),
                    $"Generation {edits.Generation}: expected '{text}' callback to return {value}.");
            }

            async Task Apply(int? increment, bool added, bool replacesInstall, bool recreateFactory = false)
            {
                using var output = await Compile(increment, recreateFactory);
                var preparation = edits.Prepare(output.AssemblyPath, output.Image);
                if (preparation is not PendingUpdate update)
                    throw new InvalidOperationException($"Callback edit after generation {edits.Generation}: {preparation}.");
                using var metadata = MetadataReaderProvider.FromMetadataImage(update.Metadata);
                var reader = metadata.GetMetadataReader();
                Require(update.Generation == edits.Generation + 1 && update.Methods.Contains(install) == replacesInstall &&
                    update.Methods.Contains(makeInstaller.MetadataToken) == recreateFactory &&
                    (reader.TypeDefinitions.Count > 0) == added, $"Unexpected definition allocation at generation {update.Generation}.");
                MetadataUpdater.ApplyUpdate(app, update.Metadata.AsSpan(), update.IL.AsSpan(), []);
                edits.Complete(update, applied: true);
            }

            Invoke(first, "first", 8);
            await Apply(2, added: true, replacesInstall: true);
            var afterAddition = Build(existing);
            Require(afterAddition.Length == 2, "Adding a callback did not yield two buttons.");
            var retained = afterAddition[1];
            Invoke(first, "first", 9);
            Invoke(retained, "next", 11);
            var independent = new[] { 40 };
            Invoke(Build(independent)[1], "next", 42);
            Require(existing[0] == 11 && independent[0] == 42, "Callbacks did not keep independent state.");

            await Apply(3, added: false, replacesInstall: false);
            Invoke(retained, "next", 14);
            Invoke(Build(independent)[1], "next", 45);
            Invoke(first, "first", 15);

            await Apply(null, added: false, replacesInstall: true);
            Invoke(Build(existing).Single(), "first", 16);
            Invoke(retained, "next", 19);

            await Apply(5, added: true, replacesInstall: true);
            var readded = Build(existing);
            Require(readded.Length == 2, "Re-adding the callback duplicated a button.");
            Invoke(readded[1], "next", 24);
            Invoke(retained, "next", 27); // A retained, detached callback still uses its old definition.
            Invoke(first, "first", 28);
            Invoke(Build(independent)[1], "next", 50);
            Require(existing[0] == 28 && independent[0] == 50, "Final callback state is incorrect.");

            // Appending one statement makes the outer installer capture secondary as well as primary.
            // Its old instance must still run the old body after the factory starts creating the new type.
            var primary = new[] { 100 };
            var secondary = new[] { 25 };
            object MakeInstaller() => makeInstaller.Invoke(null, [primary, secondary])!;
            object[] BuildFrom(object installer) => (object[])buildFromInstaller.Invoke(null, [installer])!;
            var oldInstaller = MakeInstaller();
            Invoke(BuildFrom(oldInstaller).Single(), "factory-first", 101);
            await Apply(5, added: true, replacesInstall: false, recreateFactory: true);
            var fresh = BuildFrom(MakeInstaller());
            Require(fresh.Length == 2, "The recreated installer did not create the new callback.");
            Invoke(fresh[0], "factory-first", 102);
            Invoke(fresh[1], "factory-next", 29);
            Invoke(fresh[1], "factory-next", 33);
            Invoke(BuildFrom(oldInstaller).Single(), "factory-first", 103);
            Require(primary[0] == 103 && secondary[0] == 33, "The old and new installer captured the wrong state.");
        }
        finally { File.WriteAllText(path, original); }

        Console.WriteLine("Live callback addition, edit, removal, re-addition and changed parent captures: PASS");
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
