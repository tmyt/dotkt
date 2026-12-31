using DotKt.Build;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

static class LiveEdits
{
    public static async Task Check(CompilerSession compiler, string path, string original)
    {
        string Code(string label, int amount) => original +
            $$"""

            fun marker() = "{{label}}"
            fun caption(i: Int): () -> String = { "count=" + i }
            fun forward(i: Int): Int = addOne(i)
            fun addOne(i: Int) = i + 1
            fun addTwo(i: Int) = i + 2
            fun choose(): (Int) -> Int = ::addOne
            fun selected(i: Int) = choose()(i)
            inline fun applyValue(block: () -> Int) = block()
            fun guarded(i: Int) = applyValue { i }
            fun counter(start: Int): () -> Int {
                val a = intArrayOf(start)
                val b = intArrayOf(start)
                return { a[0]++; a[0] }
            }
            fun amount(choice: Int): Int {
                try {
                    if (choice < 0) throw System.InvalidOperationException("retained")
                    if (choice == 0) return System.Math.Abs({{amount}})
                    return System.Math.Abs(choice)
                } catch (_: System.InvalidOperationException) {
                    return 42
                }
            }
            """ + "\n";

        long next = 10;
        async Task<CompilationResult> Compile(string text)
        {
            File.WriteAllText(path, text);
            return await compiler.CompileAsync(compiler.Capture(next++));
        }

        async Task<CompilationArtifacts> Build(string text)
        {
            var result = await Compile(text);
            return result.Artifacts ?? throw new Exception(string.Join("\n", result.Diagnostics));
        }

        // The two source sites below produce two loads in total, but neither
        // maps to exactly one load. Matching a multiset of values is unsound.
        string Sites(string text, string numbers) => original + "\n" + $$"""
            inline fun twice(block: () -> Unit) { block(); block() }
            fun occurrences() {
                twice { println("{{text}}") }
                return
                println("{{text}}")
            }
            {{numbers}}
            """ + "\n";
        const string literals = "fun wide() = 1L; fun single() = 1.5f; fun precise() = 1.0; fun digits() = 1_000";
        using (var sites = await Build(Sites("A", literals)))
        using (var check = new EditSession(sites.AssemblyPath, sites.Image))
        {
            using var duplicate = await Build(Sites("B", literals));
            if (check.Prepare(duplicate.AssemblyPath, duplicate.Image) is not RestartRequired)
                throw new Exception("Aliased a duplicated literal with an eliminated source occurrence.");
            using var spelling = await Build(Sites("A", literals.Replace("1_000", "1000")));
            if (check.Prepare(spelling.AssemblyPath, spelling.Image) is not NoChange)
                throw new Exception("Spelling alone must not change an emitted constant.");
            using var numeric = await Build(Sites("A", literals.Replace('1', '2')));
            if (check.Prepare(numeric.AssemblyPath, numeric.Image) is not PendingUpdate { Methods.Length: 4 })
                throw new Exception("Direct numeric loads must not require CLR-formatted Kotlin source.");
        }

        using var first = await Build(Code("first", 1));
        using var edits = new EditSession(first.AssemblyPath, first.Image);
        using var input = File.OpenRead(first.AssemblyPath);
        var live = AssemblyLoadContext.Default.LoadFromStream(input);
        using var baseline = new PEReader(File.OpenRead(first.AssemblyPath));
        var metadata = new DeltaMetadataCheck(baseline);
        if (edits.Prepare(first.AssemblyPath, first.Image) is not NoChange)
            throw new Exception("Fresh baseline not recognized.");
        using (var mixed = await Build(Code("other", 999) + "fun extra() = 1\n"))
        {
            if (edits.Prepare(mixed.AssemblyPath, mixed.Image) is not RestartRequired || edits.Generation != 0)
                throw new Exception("Partially accepted an unsupported save.");
        }

        var large = new string('語', 18_000);
        var samples = new[] { (large, 1000), ("編集", 2), (large, 1024), ("first", 1) };
        const int generations = 16;
        int expected = 0;
        for (int edit = 0; edit < generations; edit++)
        {
            var (label, amount) = samples[edit % samples.Length];
            if (expected == 1 && (await Compile("fun broken(")).Status != CompilationStatus.CompilationError)
                throw new Exception("Expected a failed edit.");
            using var output = await Build(Code(label, amount));
            var preparation = edits.Prepare(output.AssemblyPath, output.Image);
            if (preparation is not PendingUpdate delta)
                throw new Exception($"Expected a complete literal edit: {preparation}.");
            if (expected == 0)
            {
                edits.Complete(delta, applied: false);
                if (edits.Generation != 0) throw new Exception("Advanced without acknowledgement.");
                delta = (PendingUpdate)edits.Prepare(output.AssemblyPath, output.Image);
            }
            metadata.Check(delta, expected + 1, label, amount > 8);
            MetadataUpdater.ApplyUpdate(live, delta.Metadata.AsSpan(), delta.IL.AsSpan(), []);
            edits.Complete(delta, applied: true);
            object? Invoke(string name, params object[] arguments) =>
                live.ManifestModule.ResolveMethod(metadata.Tokens[name])!.Invoke(null, arguments);
            if (edits.Generation != ++expected || !Equals(Invoke("marker"), label) ||
                !Equals(Invoke("amount", 0), amount) || !Equals(Invoke("amount", 7), 7) ||
                !Equals(Invoke("amount", -1), 42))
                throw new Exception($"Incorrect runtime values at generation {expected}.");
            if (expected is 1 or generations)
            {
                using var resaved = await Build(Code(label, amount));
                if (edits.Prepare(resaved.AssemblyPath, resaved.Image) is not NoChange || edits.Generation != expected)
                    throw new Exception("An unchanged save after acknowledgement consumed a generation.");
            }
        }
        object? Call(string name, int value) => live.ManifestModule.ResolveMethod(metadata.Tokens[name])!.Invoke(null, [value]);
        var click = (Delegate)Call("counter", 41)!;
        var caption = (Delegate)Call("caption", 42)!;
        var originalCode = Code("first", 1);
        var changedCode = originalCode.Replace("a[0]++", "val step = if (a[0] >= 42) System.Math.Max(2, 1) else 1; a[0] += step")
            .Replace("\"count=\" + i", "\"total=\" + i").Replace("::addOne", "::addTwo")
            .Replace("applyValue { i }", "applyValue { try { throw System.FormatException() } catch (_: System.FormatException) { i + 5 } }");
        if (!Equals(click.DynamicInvoke(), 42) || !Equals(caption.DynamicInvoke(), "count=42"))
            throw new Exception("Unexpected callback baseline.");
        using (var swapped = await Build(changedCode.Replace("a[0]", "b[0]")))
            if (edits.Prepare(swapped.AssemblyPath, swapped.Image with { DefinitionUses = [] }) is not RestartRequired ||
                edits.Generation != expected)
                throw new Exception("Accepted a different capture without proof of its live creator.");
        if ((await Compile("fun broken(")).Status != CompilationStatus.CompilationError)
            throw new Exception("Expected a failed edit before repairing the callback.");
        foreach (var (source, value, prefix) in new[] { (changedCode, 44, "total="), (originalCode, 45, "count="), (changedCode, 47, "total=") })
        {
            using var output = await Build(source);
            var preparation = edits.Prepare(output.AssemblyPath, output.Image);
            if (preparation is not PendingUpdate delta) throw new Exception($"Expected a callback update: {preparation}");
            using var provider = MetadataReaderProvider.FromMetadataImage(delta.Metadata);
            var rows = provider.GetMetadataReader().GetEditAndContinueMapEntries().ToArray();
            // The first edit introduces a new external call, locals and a catch
            // type. Undo and redo must reuse the committed references.
            foreach (var kind in new[] { HandleKind.MemberReference, HandleKind.StandaloneSignature, HandleKind.TypeReference })
                if (rows.Any(h => h.Kind == kind) != (expected == generations))
                    throw new Exception($"Unexpected {kind} allocation at generation {delta.Generation}.");
            MetadataUpdater.ApplyUpdate(live, delta.Metadata.AsSpan(), delta.IL.AsSpan(), []);
            edits.Complete(delta, applied: true);
            if (edits.Generation != ++expected || !Equals(click.DynamicInvoke(), value) ||
                !Equals(Call("selected", 1), source == originalCode ? 2 : 3) ||
                !Equals(Call("guarded", 1), source == originalCode ? 1 : 6) ||
                !Equals(caption.DynamicInvoke(), prefix + 42) ||
                !Equals(((Delegate)Call("caption", value)!).DynamicInvoke(), prefix + value))
                throw new Exception("Wrong target, callback state or helper after a body edit.");
        }

        // Wrap the same returned expression, then edit its value through the
        // retained closure before unwrapping it in the same live module.
        const string returned = "{ \"total=\" + i }";
        var wrapped = changedCode.Replace("= " + returned, "{ return " + returned + " }")
            .Replace(": Int = addOne(i)", ": Int { return addOne(i) }");
        foreach (var (source, prefix) in new[] { (wrapped, "total="),
            (wrapped.Replace("return " + returned, "forward(i); return " + returned), "total="),
            (wrapped.Replace("total=", "updated="), "updated="), (changedCode.Replace("total=", "updated="), "updated=") })
        {
            using var output = await Build(source);
            var preparation = edits.Prepare(output.AssemblyPath, output.Image);
            if (preparation is PendingUpdate delta)
            {
                MetadataUpdater.ApplyUpdate(live, delta.Metadata.AsSpan(), delta.IL.AsSpan(), []);
                edits.Complete(delta, applied: true);
                expected++;
            }
            else if (preparation is not NoChange) throw new Exception($"Expected a return body edit: {preparation}");
            if (edits.Generation != expected || !Equals(Call("forward", 41), 42) ||
                !Equals(caption.DynamicInvoke(), prefix + 42) ||
                !Equals(((Delegate)Call("caption", 43)!).DynamicInvoke(), prefix + 43))
                throw new Exception("Wrong caption target after rewriting its return body.");
        }
        File.WriteAllText(path, original);
        Console.WriteLine("Consecutive CoreCLR edits, refusal, discard and recovery: PASS");
    }

    private sealed class DeltaMetadataCheck
    {
        readonly PEReader baselineImage;
        readonly MetadataReader baseline;
        readonly Guid mvid;
        readonly string moduleName;
        int strings, blobs, userStrings;
        Guid previousId;
        public Dictionary<string, int> Tokens { get; }

        public DeltaMetadataCheck(PEReader image)
        {
            baselineImage = image;
            baseline = image.GetMetadataReader();
            var module = baseline.GetModuleDefinition();
            mvid = baseline.GetGuid(module.Mvid);
            moduleName = baseline.GetString(module.Name);
            strings = baseline.GetHeapSize(HeapIndex.String);
            blobs = baseline.GetHeapSize(HeapIndex.Blob);
            userStrings = baseline.GetHeapSize(HeapIndex.UserString);
            Tokens = new[] { "marker", "amount", "counter", "caption", "selected", "guarded", "forward" }.ToDictionary(name => name, name =>
                MetadataTokens.GetToken(baseline.MethodDefinitions.Single(handle => baseline.GetString(baseline.GetMethodDefinition(handle).Name) == name)));
        }

        public void Check(PendingUpdate delta, int generation, string label, bool wide)
        {
            using var provider = MetadataReaderProvider.FromMetadataImage(delta.Metadata);
            var reader = provider.GetMetadataReader();
            var module = reader.GetModuleDefinition();
            string Name(StringHandle handle) => reader.GetString(MetadataTokens.StringHandle(MetadataTokens.GetHeapOffset(handle) - strings));
            byte[] Signature(BlobHandle handle) => reader.GetBlobBytes(MetadataTokens.BlobHandle(MetadataTokens.GetHeapOffset(handle) - blobs));
            // GUID slots are directly addressable within each delta's padded heap.
            // The other heaps use the accumulated sizes of the previous images.
            Require(delta.ModuleId == mvid && delta.Generation == generation && module.Generation == generation &&
                reader.GetGuid(module.Mvid) == mvid && reader.GetGuid(module.GenerationId) == delta.EncId &&
                reader.GetGuid(module.BaseGenerationId) == previousId && delta.EncId != previousId && delta.EncId != Guid.Empty &&
                Name(module.Name) == moduleName, "module identity, generation or EncId chain");
            var tokens = new[] { Tokens["marker"], Tokens["amount"] }.Order().ToArray();
            var rows = tokens.Select(MetadataTokens.EntityHandle).ToArray();
            Require(delta.Methods.SequenceEqual(tokens) && reader.GetEditAndContinueMapEntries().SequenceEqual(rows) &&
                reader.GetEditAndContinueLogEntries().Select(entry => (entry.Handle, entry.Operation))
                    .SequenceEqual(rows.Select(row => (row, EditAndContinueOperation.Default))), "EncMap and EncLog");
            Require(reader.MethodDefinitions.Count == rows.Length && reader.GetTableRowCount(TableIndex.Param) == 0,
                "expected only existing MethodDef replacements");

            // Get a safe SRM BlobReader over the standalone IL stream; this wrapper does not rewrite it.
            var wrapper = new MetadataBuilder();
            wrapper.AddModule(0, wrapper.GetOrAddString("IL"), wrapper.GetOrAddGuid(mvid), default, default);
            var ilBlob = wrapper.GetOrAddBlob(delta.IL);
            var bytes = new BlobBuilder();
            new MetadataRootBuilder(wrapper).Serialize(bytes, 0, 0);
            using var ilProvider = MetadataReaderProvider.FromMetadataImage(bytes.ToImmutableArray());
            var stream = ilProvider.GetMetadataReader().GetBlobReader(ilBlob);
            int previousRva = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                var old = baseline.GetMethodDefinition((MethodDefinitionHandle)rows[i]);
                var method = reader.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(i + 1));
                string name = baseline.GetString(old.Name);
                Require(Name(method.Name) == name && Signature(method.Signature).SequenceEqual(baseline.GetBlobBytes(old.Signature)) &&
                    method.Attributes == old.Attributes && method.ImplAttributes == old.ImplAttributes, "method name, signature or flags");
                int rva = method.RelativeVirtualAddress;
                Require(rva > previousRva && rva % 4 == 0 && rva < stream.Length, "aligned IL offset");
                previousRva = rva;
                stream.Offset = rva;
                var originalBody = baselineImage.GetMethodBody(old.RelativeVirtualAddress);
                var body = MethodBodyBlock.Create(stream);
                var originalTokens = TokensIn(originalBody);
                var newTokens = TokensIn(body);
                // A PE can contain several MemberRef rows for exactly the same
                // call. The delta can reuse one, but not change any column.
                bool SameOperand((short Op, int Token) x, (short Op, int Token) y)
                {
                    if (x.Op != y.Op) return false;
                    if (x.Op == OpCodes.Ldstr.Value || x.Token == y.Token) return true;
                    if (MetadataTokens.EntityHandle(x.Token).Kind != HandleKind.MemberReference ||
                        MetadataTokens.EntityHandle(y.Token).Kind != HandleKind.MemberReference) return false;
                    var a = baseline.GetMemberReference((MemberReferenceHandle)MetadataTokens.EntityHandle(x.Token));
                    var b = baseline.GetMemberReference((MemberReferenceHandle)MetadataTokens.EntityHandle(y.Token));
                    return a.Parent == b.Parent && baseline.GetString(a.Name) == baseline.GetString(b.Name) &&
                        baseline.GetBlobBytes(a.Signature).SequenceEqual(baseline.GetBlobBytes(b.Signature));
                }
                Require(originalTokens.Count == newTokens.Count && originalTokens.Zip(newTokens, SameOperand).All(b => b),
                    $"existing reference operands in {name}");
                var actualStrings = newTokens.Where(token => token.Op == OpCodes.Ldstr.Value).Select(token =>
                {
                    int local = (token.Token & 0x00ff_ffff) - userStrings;
                    Require((token.Token >>> 24) == 0x70 && local > 0, "aggregate #US token");
                    return reader.GetUserString(MetadataTokens.UserStringHandle(local));
                }).ToArray();
                var originalStrings = originalTokens.Where(token => token.Op == OpCodes.Ldstr.Value).Select(token =>
                    baseline.GetUserString(MetadataTokens.UserStringHandle(token.Token & 0x00ff_ffff))).ToArray();
                var expectedStrings = name == "marker"
                    ? originalStrings.Select(value => value == "first" ? label : value).ToArray() : originalStrings;
                Require(name != "marker" || originalStrings.Count(value => value == "first") == 1, "one editable marker literal");
                Require(actualStrings.SequenceEqual(expectedStrings), $"exact updated and retained #US values in {name} at generation {generation} " +
                    $"(expected lengths {string.Join(',', expectedStrings.Select(s => s.Length))}, actual {string.Join(',', actualStrings.Select(s => s.Length))})");
                if (name == "amount")
                {
                    Require(originalBody.ExceptionRegions is [{ Kind: ExceptionRegionKind.Catch }] &&
                        body.ExceptionRegions is [{ Kind: ExceptionRegionKind.Catch }] &&
                        originalBody.LocalSignature == body.LocalSignature &&
                        originalBody.ExceptionRegions[0].CatchType == body.ExceptionRegions[0].CatchType &&
                        (!wide || originalBody.ExceptionRegions[0].TryLength != body.ExceptionRegions[0].TryLength), "changed width within a real catch region");
                    Require(newTokens.Any(token => token.Op == OpCodes.Call.Value) && originalStrings.Contains("retained"),
                        "existing call and string in the edited method");
                }
            }
            previousId = delta.EncId;
            strings += reader.GetHeapSize(HeapIndex.String);
            blobs += reader.GetHeapSize(HeapIndex.Blob);
            userStrings += reader.GetHeapSize(HeapIndex.UserString);
        }

        static readonly Dictionary<short, OperandType> Encodings = typeof(OpCodes).GetFields()
            .Select(field => (OpCode)field.GetValue(null)!).ToDictionary(op => op.Value, op => op.OperandType);

        static List<(short Op, int Token)> TokensIn(MethodBodyBlock body)
        {
            var result = new List<(short, int)>();
            var il = body.GetILReader();
            while (il.RemainingBytes > 0)
            {
                short op = il.ReadByte();
                if (op == 0xfe) op = unchecked((short)(0xfe00 | il.ReadByte()));
                switch (Encodings[op])
                {
                    case OperandType.InlineString or OperandType.InlineMethod or OperandType.InlineType or
                         OperandType.InlineField or OperandType.InlineTok or OperandType.InlineSig:
                        result.Add((op, il.ReadInt32()));
                        break;
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar:
                        il.ReadByte(); break;
                    case OperandType.InlineVar: il.ReadInt16(); break;
                    case OperandType.InlineI8 or OperandType.InlineR: il.ReadInt64(); break;
                    case OperandType.InlineSwitch:
                        int count = il.ReadInt32();
                        il.Offset += checked(count * 4);
                        break;
                    default: il.ReadInt32(); break;
                }
            }
            return result;
        }

        static void Require(bool valid, string message)
        {
            if (!valid) throw new Exception($"Invalid live edit metadata: {message}.");
        }
    }
}
