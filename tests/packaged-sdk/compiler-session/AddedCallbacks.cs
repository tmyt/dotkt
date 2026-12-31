using DotKt.Build;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

public static class AddedCallbacks
{
    internal static string Source(string original, int? increment, bool recreateFactory = false,
        string firstLabelExpression = "\"first\"") => original + "\n" + $$"""
        private val labelState = intArrayOf(0)
        private var labelEdits = 0
        fun readLabelState(): IntArray = labelState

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

            fun layout(rows: IntArray, content: () -> Unit) {
                content()
                check(snapshot().size == rows.size)
            }

            fun snapshot(): Array<HotReloadButton> {
                val head = checkNotNull(first)
                val tail = second
                return if (tail == null) arrayOf(head) else arrayOf(head, tail)
            }
        }

        private fun rowValue(value: Int): Int = value

        fun exerciseAction(state: IntArray): Any? {
            var kept: Any? = null
        {{(increment == null ? "" : "    val record: (String) -> Unit = { state[0] += it.length }\n" +
            "    System.Array.ConvertAll<String, Unit>(arrayOf(\"next\"), record)\n" +
            (increment == 2 ? "    System.Array.ConvertAll<String, Unit>(arrayOf(\"m\", \"ore\"), record)\n" : "") +
            "    val supply: (String) -> Array<String> = { arrayOf(it, state[0].toString()) }\n" +
            "    kept = System.Linq.Enumerable.Select<String, Array<String>>(System.Linq.Enumerable.Repeat<String>(\"kept\", 1), supply)\n")}}    return kept
        }

        private fun <T> keepValue(value: T): T = value
        fun callKeep(seed: Int) {
            keepValue(seed)
        }

        fun buttonWithAction(state: IntArray): HotReloadButton {
            val reuse: () -> Int = { state[0]++; state[0] }
            val board = HotReloadButtons()
            board.add(action = reuse, content = { "click" })
            return board.snapshot().single()
        }

        fun installHotReloadButtons(state: IntArray, board: HotReloadButtons) =
            board.layout(intArrayOf({{(increment == null ? "1" : "1, 1")}})) {
                board.add({ ++state[0] }, { {{firstLabelExpression}} })
        {{(increment is int step ? "        var clicks = 0\n        board.add({ clicks++; state[0] += " + step + "; state[0] + clicks }, { \"next\" })\n" : "")}}    }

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

        private fun bind(board: HotReloadButtons, slot: Boolean, callback: () -> Int) =
            board.add(callback, { "boolean" })
        private fun bind(board: HotReloadButtons, slot: Int, callback: () -> Int) =
            board.add(callback, { "integer" })

        fun shiftedCallbacks(state: IntArray): Array<HotReloadButton> {
            val board = HotReloadButtons()
            bind(board, 1, { state[0] += 1; state[0] })
            return board.snapshot()
        }

        fun hotReloadReferenceTarget(): Int = 71
        fun retainedHotReloadReference(): () -> Int = ::hotReloadReferenceTarget
        fun retainedHotReloadBoundReference(button: HotReloadButton): () -> Int = button::click
        fun invokeHotReloadReference(callback: () -> Int): Int = callback()
        """ + "\n";

    public static async Task Check(CompilerSession compiler, string path, string original)
    {
        int revision = 100;
        async Task<CompilationArtifacts> Compile(string source)
        {
            File.WriteAllText(path, source);
            var output = await compiler.CompileAsync(compiler.Capture(revision++));
            return output.Artifacts ?? throw new InvalidOperationException(
                $"Callback fixture compilation failed ({output.Status}): {string.Join('\n', output.Diagnostics)}");
        }

        try
        {
            var initial = Source(original, null);
            using var baseline = await Compile(initial);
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
            var exercise = Entry("exerciseAction");
            var liveTypes = new HashSet<int>();
            IEnumerable<string[]>? escaped = null;
            bool adaptersInstalled = false;
            int install = Entry("installHotReloadButtons").MetadataToken;
            var makeInstaller = Entry("makeHotReloadInstaller");
            var buildFromInstaller = Entry("buildFromHotReloadInstaller");
            Require(makeInstaller.ReturnType == buildFromInstaller.GetParameters().Single().ParameterType
                && makeInstaller.ReturnType.GetGenericTypeDefinition() == typeof(Action<>),
                "The installer must cross both .NET entries with the same delegate type.");
            // Edits replace the Kotlin factory, not the .NET adapter. Follow
            // the direct call recorded by the emitter in this generation.
            var factoryBody = baseline.Image.DefinitionUses.Single(use => use.Body == makeInstaller.MetadataToken
                && use.OpCode == System.Reflection.Emit.OpCodes.Call.Value).Definition;
            object[] Build(int[] state) => (object[])build.Invoke(null, [state])!;
            var existing = new[] { 7 };
            var first = Build(existing).Single();
            var click = first.GetType().GetMethod("click")!;
            var label = first.GetType().GetMethod("label")!;
            var readLabelState = Entry("readLabelState");
            var labelState = (int[])readLabelState.Invoke(null, null)!;
            void Invoke(object button, string text, int value)
            {
                Require(Equals(label.Invoke(button, null), text) && Equals(click.Invoke(button, null), value),
                    $"Generation {edits.Generation}: expected '{text}' callback to return {value}.");
            }

            async Task Apply(int? increment, bool added, bool replacesInstall, bool recreateFactory = false,
                string? source = null)
            {
                using var output = await Compile(source ?? Source(original, increment, recreateFactory));
                var preparation = edits.Prepare(output.AssemblyPath, output.Image);
                if (preparation is not PendingUpdate update)
                    throw new InvalidOperationException($"Callback edit after generation {edits.Generation}: {preparation}.");
                using var metadata = MetadataReaderProvider.FromMetadataImage(update.Metadata);
                var reader = metadata.GetMetadataReader();
                var rows = reader.GetEditAndContinueMapEntries().ToArray();
                foreach (var row in rows.Where(h => h.Kind == HandleKind.TypeDefinition))
                    Require(liveTypes.Add(MetadataTokens.GetToken(row)), "Reused a retired type token.");
                bool introduced = increment != null && !adaptersInstalled;
                Require(rows.Any(h => h.Kind == HandleKind.InterfaceImplementation) == introduced,
                    "A published array callback must introduce its interface exactly once per live family.");
                adaptersInstalled = increment != null;
                Require(update.Generation == edits.Generation + 1 && update.Methods.Contains(install) == replacesInstall &&
                    update.Methods.Contains(factoryBody) == recreateFactory &&
                    (reader.TypeDefinitions.Count > 0) == added, $"Unexpected definition allocation at generation {update.Generation}.");
                MetadataUpdater.ApplyUpdate(app, update.Metadata.AsSpan(), update.IL.AsSpan(), []);
                edits.Complete(update, applied: true);
                // Two callers share a template on first use; dropping one must
                // not retire it. The deferred projection outlives both callers.
                int[] state = [0];
                var projection = (IEnumerable<string[]>?)exercise.Invoke(null, [state]);
                int expected = increment switch { null => 0, 2 => 8, _ => 4 };
                Require(state[0] == expected && (projection == null) == (increment == null),
                    "Incorrect live callback adaptation.");
                if (projection != null)
                    Require(projection.Single().SequenceEqual(["kept", expected.ToString()]), "Wrong published callback result.");
                escaped ??= projection;
                if (escaped != null)
                    Require(escaped.Single().SequenceEqual(["kept", "8"]), "Detached adapter lost its original state.");
            }

            Invoke(first, "first", 8);
            var shifted = Entry("shiftedCallbacks");
            var shiftState = new[] { 0 };
            object[] Shifted() => (object[])shifted.Invoke(null, [shiftState])!;
            var survivor = Shifted().Single();
            var independentMethod = Entry("hotReloadReferenceTarget");
            const string anchor = "bind(board, 1, { state[0] += 1; state[0] })";
            string Insert(int amount) => initial.Replace(anchor,
                "bind(board, true, { state[0] += 100; state[0] })\n    " +
                anchor.Replace("+= 1", $"-= -{amount}")).Replace("Int = 71", $"Int = 70 + {amount + 1}");
            await Apply(null, added: true, replacesInstall: false, source: Insert(2));
            var pair = Shifted();
            const string booleanCall = "bind(board, true, { state[0] += 100; state[0] })";
            var integerCall = anchor.Replace("+= 1", "-= -2");
            using (var swapped = await Compile(Insert(2).Replace(booleanCall + "\n    " + integerCall,
                    integerCall + "\n    " + booleanCall)))
                Require(edits.Prepare(swapped.AssemblyPath, swapped.Image) is RestartRequired,
                    "Reordered overloads crossed surviving callback identities.");
            Invoke(survivor, "integer", 2);
            Invoke(pair[0], "boolean", 102);
            Invoke(pair[1], "integer", 104);
            Require(Equals(independentMethod.Invoke(null, null), 73), "The independent edit was lost.");
            await Apply(null, added: false, replacesInstall: false, source: initial);
            Invoke(survivor, "integer", 105);
            Require(Equals(independentMethod.Invoke(null, null), 71), "Undo left a method on the wrong generation.");
            await Apply(null, added: true, replacesInstall: false, source: Insert(3));
            Invoke(pair[1], "integer", 108);
            Invoke(pair[0], "boolean", 208);
            await Apply(null, added: false, replacesInstall: false, source: initial);

            var buttonWithAction = Entry("buttonWithAction");
            int[] count = [42];
            object CurrentButton() => buttonWithAction.Invoke(null, [count])!;
            var originalButton = CurrentButton();
            var direct = initial.Replace("action = reuse", "action = { state[0] += 3; state[0] }");
            using (var replacement = await Compile(direct))
            {
                // The call is followed by another statement. The plain compiler may
                // replace its handler, but a plugin can retain positional state.
                foreach (var policy in new[] { StructuralEditPolicy.Unsupported, StructuralEditPolicy.Grouped })
                {
                    using var session = new EditSession(baseline.AssemblyPath, baseline.Image with { StructuralEdits = policy });
                    Require(session.Prepare(replacement.AssemblyPath, replacement.Image with { StructuralEdits = policy })
                        is RestartRequired, $"A non-terminal handler was accepted under {policy}.");
                }
            }
            using (var changedType = await Compile(initial.Replace("keepValue(seed)", "keepValue({ seed })")))
                Require(edits.Prepare(changedType.AssemblyPath, changedType.Image) is RestartRequired,
                    "Changing the type of a generic argument was treated as a handler replacement.");
            // Both changes have distinct, selected implementations.
            await Apply(null, added: true, replacesInstall: false, source: direct.Replace("\"click\"", "\"changed\"")
                .Replace("return board.snapshot().single()", "board.snapshot()\n    return board.snapshot().single()"));
            var newButton = CurrentButton();
            Invoke(newButton, "changed", 45);
            Invoke(originalButton, "changed", 46);
            await Apply(null, added: false, replacesInstall: false);
            Invoke(CurrentButton(), "click", 47);
            Invoke(newButton, "click", 50);
            int beforeRefusal = edits.Generation;
            // Either of two identical callbacks could have been retained.
            // A semicolon must not turn this into an apparent tail insertion.
            const string statement = "board.add({ ++state[0] }, { \"first\" })";
            using (var ambiguous = await Compile(initial.Replace(statement, statement + "\n    state[0]++; " + statement)))
                Require(edits.Prepare(ambiguous.AssemblyPath, ambiguous.Image) is RestartRequired && edits.Generation == beforeRefusal,
                    "An ambiguous callback edit was accepted.");
            // A prepended button could be mistaken for the retained button.
            // Even a different label on each cannot establish which one survived.
            var lookalikes = initial.Replace("board.layout(intArrayOf(1))", "board.layout(intArrayOf(1, 1))")
                .Replace(statement, statement.Replace("\"first\"", "\"left\"") + "\n        " +
                    statement.Replace("\"first\"", "\"right\""));
            void RefuseBothWays(CompilationArtifacts a, CompilationArtifacts b)
            {
                using var forward = new EditSession(a.AssemblyPath, a.Image);
                using var backward = new EditSession(b.AssemblyPath, b.Image);
                Require(forward.Prepare(b.AssemblyPath, b.Image) is RestartRequired &&
                    backward.Prepare(a.AssemblyPath, a.Image) is RestartRequired,
                    "An ambiguous callback addition or removal was accepted.");
            }
            using (var ambiguous = await Compile(lookalikes))
                RefuseBothWays(baseline, ambiguous);
            // An unrelated last statement must not hide the old button in the middle.
            using (var moved = await Compile(lookalikes.Replace("\"right\" })", "\"first\" }); state[0]++")))
                RefuseBothWays(baseline, moved);
            // The captured iteration variable has no tracked declaration. A changed
            // literal alone is not evidence that the callback kept its environment.
            var loop = initial.Replace(statement, "for (x in state) { board.add({ x + 1 }, { \"first\" }) }");
            using (var before = await Compile(loop))
            using (var after = await Compile(loop.Replace("x + 1", "x + 2").Replace("\"first\" }) }", "\"first\" }); state[0]++ }")))
                RefuseBothWays(before, after);
            using (var hidden = await Compile(Source(original, 2).Replace("intArrayOf(1, 1)", "intArrayOf(rowValue(1), 1)")))
                Require(edits.Prepare(hidden.AssemblyPath, hidden.Image) is RestartRequired && edits.Generation == beforeRefusal,
                    "The row change masked a new invocation before the retained content.");
            var moreCaptures = initial.Replace("fun shiftedCallbacks(state: IntArray)", "fun shiftedCallbacks(state: IntArray, extra: IntArray)");
            using (var before = await Compile(moreCaptures))
            using (var after = await Compile(moreCaptures.Replace(anchor,
                anchor.Replace("state[0] += 1", "state[0] += 1; extra[0]++") + "\n    " + anchor.Replace("+= 1", "+= 100"))))
                RefuseBothWays(before, after);
            var plainReference = Entry("retainedHotReloadReference").Invoke(null, null);
            var boundReference = Entry("retainedHotReloadBoundReference").Invoke(null, [Build(new[] { 60 }).Single()]);
            var invokeReference = Entry("invokeHotReloadReference");
            // The new label body must address the storage allocated before any edit.
            await Apply(2, added: true, replacesInstall: true,
                source: Source(original, 2, firstLabelExpression: "labelState[0] = ++labelEdits; \"edited:\" + labelState[0]")
                    .Replace("++state[0]", "state[0]++"));
            Require(Equals(invokeReference.Invoke(null, [plainReference]), 71),
                "Earlier callback insertion disturbed an unrelated callable reference.");
            // The reference still targets the original button and its counter, but
            // the edited action now increments after reading that counter.
            Require(Equals(invokeReference.Invoke(null, [boundReference]), 60) &&
                Equals(invokeReference.Invoke(null, [boundReference]), 61),
                "The bound reference lost its original target or did not use the new action.");
            var afterAddition = Build(existing);
            Require(afterAddition.Length == 2, "Adding a callback did not yield two buttons.");
            var retained = afterAddition[1];
            // The same pre-existing button now returns the value before incrementing.
            Invoke(first, "edited:1", 8);
            Require(ReferenceEquals(readLabelState.Invoke(null, null), labelState) && labelState[0] == 1,
                "A replaced callback did not update the original top-level storage.");
            // The new local is a fresh cell per installation, shared by
            // calls to that button and retained through an in-place edit.
            Invoke(retained, "next", 12);
            var independent = new[] { 40 };
            Invoke(Build(independent)[1], "next", 43);
            Require(existing[0] == 11 && independent[0] == 42, "Callbacks did not keep independent state.");

            await Apply(3, added: false, replacesInstall: false,
                source: Source(original, 3, firstLabelExpression: "labelState[0] = ++labelEdits; \" revised: \".trim() + labelState[0]"));
            Invoke(retained, "next", 16);
            Invoke(Build(independent)[1], "next", 46);
            Invoke(first, "revised:2", 15);
            Require(labelState[0] == 2, "A later callback save did not keep the updated storage.");

            await Apply(null, added: false, replacesInstall: true);
            Invoke(Build(existing).Single(), "first", 16);
            Require(Equals(label.Invoke(first, null), "first"), "Undo did not restore the retained label callback.");
            Invoke(retained, "next", 22);

            await Apply(5, added: true, replacesInstall: true);
            var readded = Build(existing);
            Require(readded.Length == 2, "Re-adding the callback duplicated a button.");
            Invoke(readded[1], "next", 25);
            Invoke(retained, "next", 31); // A detached callback keeps its old code and cell.
            Invoke(first, "first", 28);
            Invoke(Build(independent)[1], "next", 51);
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
