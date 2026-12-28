using DotKt.Build;
using System.Reflection.Metadata;
using System.Runtime.Loader;

static class LiveEdits
{
    public static async Task Check(CompilerSession compiler, string path, string original)
    {
        string Code(string label, int amount) => original +
            $"\nfun marker() = \"{label}\"\nfun amount(): Int = {amount}\n";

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

        using var first = await Build(Code("first", 1));
        using var edits = new EditSession(first.AssemblyPath, first.Image);
        using var input = File.OpenRead(first.AssemblyPath);
        var live = AssemblyLoadContext.Default.LoadFromStream(input);
        if (edits.Prepare(first.AssemblyPath, first.Image) is not NoChange)
            throw new Exception("Fresh baseline not recognized.");
        using (var mixed = await Build(Code("other", 999) + "fun extra() = 1\n"))
        {
            if (edits.Prepare(mixed.AssemblyPath, mixed.Image) is not RestartRequired || edits.Generation != 0)
                throw new Exception("Partially accepted an unsupported save.");
        }

        var large = new string('語', 18_000);
        int expected = 0;
        foreach (var (label, amount) in new[] { (large, 1000), ("編集", 2), (large, 1024), ("first", 1) })
        {
            if (expected == 1 && (await Compile("fun broken(")).Status != CompilationStatus.CompilationError)
                throw new Exception("Expected a failed edit.");
            using var output = await Build(Code(label, amount));
            if (edits.Prepare(output.AssemblyPath, output.Image) is not PendingUpdate delta)
                throw new Exception("Expected a complete literal edit.");
            if (expected == 0)
            {
                edits.Complete(delta, applied: false);
                if (edits.Generation != 0) throw new Exception("Advanced without acknowledgement.");
                delta = (PendingUpdate)edits.Prepare(output.AssemblyPath, output.Image);
            }
            MetadataUpdater.ApplyUpdate(live, delta.Metadata.AsSpan(), delta.IL.AsSpan(), []);
            edits.Complete(delta, applied: true);
            var results = delta.Methods.Select(token => live.ManifestModule.ResolveMethod(token)!.Invoke(null, null)).ToArray();
            if (edits.Generation != ++expected || results.Length != 2 || !results.Contains(label) || !results.Contains(amount))
                throw new Exception($"Incorrect runtime values at generation {expected}.");
        }
        File.WriteAllText(path, original);
        Console.WriteLine("Consecutive CoreCLR edits, refusal, discard and recovery: PASS");
    }
}
