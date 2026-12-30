using System.Collections.Concurrent;
using System.Text;
using DotKt.Build;

static class ReuseOutputs
{
    internal static async Task Check(string plan, string opaquePlan, string application)
    {
        var app = Path.GetFullPath(application);
        var appSource = Path.Combine(app, "App.kt");
        var inlineSource = Path.Combine(app, "common", "Greeting.kt");
        var constructorSource = Path.Combine(app, "Constructor.kt");
        var fixedInput = Path.Combine(app, "Generated.kt.in");
        var originalApp = File.ReadAllBytes(appSource);
        var originalInline = File.ReadAllBytes(inlineSource);
        var originalFixed = File.ReadAllBytes(fixedInput);
        var inputStamp = File.GetLastWriteTimeUtc(fixedInput);
        var intermediate = Path.Combine(app, "obj", "Debug", "net10.0");
        using var cancelled = new CancellationTokenSource();
        CompilationArtifacts? survivingLease = null;
        long revision = 0;
        try
        {
            var options = new CompilerSessionOptions { ReuseIdenticalOutputs = true, TraceInvalidation = true };
            await using (var session = new CompilerSession(plan, options))
            {
                var first = await Compile(session, CompilationStatus.Success, reuse: false);
                using var firstLease = first.Artifacts!;
                EqualFile(firstLease.AssemblyPath, Path.Combine(intermediate, "App.dll"));
                EqualFile(firstLease.ReferencePath!, Path.Combine(intermediate, "refint", "App.dll"));
                EqualFile(firstLease.PdbPath!, Path.Combine(intermediate, "App.pdb"));
                var originalCir = Cir(firstLease);

                // Caller-owned files are writable, and losing the original lease is
                // not a valid reason to publish its damaged or deleted outputs.
                File.WriteAllText(firstLease.AssemblyPath, "modified by consumer");
                File.Delete(Directory.GetFiles(firstLease.CirDirectory!).First());

                var repeated = await Compile(session, CompilationStatus.Success, reuse: true);
                using var repeatedLease = repeated.Artifacts!;
                Require(firstLease.AssemblyPath != repeatedLease.AssemblyPath, "A hit aliased the caller's lease.");
                Require(File.ReadAllText(firstLease.AssemblyPath) == "modified by consumer", "Cache rewrote a previous lease.");
                Require(first.Diagnostics.SequenceEqual(repeated.Diagnostics), "A hit changed compiler diagnostics.");
                Require(firstLease.Image.ModuleVersionId == repeatedLease.Image.ModuleVersionId, "A hit lost edit provenance.");
                EqualFile(repeatedLease.AssemblyPath, Path.Combine(intermediate, "App.dll"));
                EqualFile(repeatedLease.ReferencePath!, Path.Combine(intermediate, "refint", "App.dll"));
                EqualFile(repeatedLease.PdbPath!, Path.Combine(intermediate, "App.pdb"));
                Require(Cir(repeatedLease).SequenceEqual(originalCir), "A hit lost or changed CIR exports.");
                Require(repeated.Invalidation?.DirtySources.IsEmpty == true, "An identical result had dirty sources.");

                var stale = session.Capture(++revision);
                var sourceStamp = File.GetLastWriteTimeUtc(appSource);
                var sourceText = System.Text.Encoding.UTF8.GetString(originalApp);
                File.WriteAllText(appSource, sourceText.Contains("\r\n", StringComparison.Ordinal)
                    ? sourceText.Replace("\r\n", "\n") : sourceText.Replace("\n", "\r\n"));
                File.SetLastWriteTimeUtc(appSource, sourceStamp);
                // Submit directly against the populated cache. A stale request
                // would already evict it and mask a logical-text-only key.
                var byteEdit = await Compile(session, CompilationStatus.Success, reuse: false);
                using (byteEdit.Artifacts)
                    Require(byteEdit.Invalidation?.ChangedSources.SequenceEqual([appSource]) == true,
                        "The trace lost a byte-only source edit.");
                var superseded = await session.CompileAsync(stale);
                Require(superseded.Status == CompilationStatus.Superseded && superseded.Artifacts == null &&
                    !superseded.ReusedIdenticalInputs, "A stale source snapshot yielded an output.");
                var inlineText = System.Text.Encoding.UTF8.GetString(originalInline);
                File.WriteAllText(inlineSource, inlineText.Replace("n + 2", "n + 4", StringComparison.Ordinal));
                var edited = await Compile(session, CompilationStatus.Success, reuse: false);
                using (var editedLease = edited.Artifacts!)
                {
                    var trace = edited.Invalidation ?? throw new InvalidOperationException("The full build has no trace.");
                    Require(trace.DirtySources.Length == 4 && trace.ObservedInlineDependents.Contains(appSource)
                        && trace.ObservedInlineDependents.Contains(constructorSource),
                        $"A selected inline body did not report its cross-file consumer; changed: " +
                        $"{string.Join(", ", trace.ChangedSources)}; observed: {string.Join(", ", trace.ObservedInlineDependents)}.");
                    Require(!File.ReadAllBytes(editedLease.AssemblyPath).SequenceEqual(File.ReadAllBytes(repeatedLease.AssemblyPath)),
                        "An inline body edit left the old module in place.");
                }
                File.AppendAllText(appSource, "\nfun invalidReuse(): String = 42\n");
                var failure = await Compile(session, CompilationStatus.CompilationError, reuse: false);
                Require(failure.Diagnostics.Any(d => d.Code == "RETURN_TYPE_MISMATCH"), "Expected a Kotlin diagnostic.");
                File.WriteAllBytes(appSource, originalApp);
                File.WriteAllBytes(inlineSource, originalInline);
                var recovered = await Compile(session, CompilationStatus.Success, reuse: false);
                using (recovered.Artifacts)
                    EqualFile(recovered.Artifacts!.AssemblyPath, repeatedLease.AssemblyPath);

                cancelled.Cancel();
                try
                {
                    using var unexpected = (await session.CompileAsync(session.Capture(++revision), cancelled.Token)).Artifacts;
                    throw new InvalidOperationException("A cancelled identical request returned an output.");
                }
                catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }

                survivingLease = (await Compile(session, CompilationStatus.Success, reuse: true)).Artifacts!;
                var replacement = System.Text.Encoding.UTF8.GetBytes(
                    System.Text.Encoding.UTF8.GetString(originalFixed).Replace("/generated", "/different", StringComparison.Ordinal));
                Require(replacement.Length == originalFixed.Length, "Fixture must preserve the fixed input's length.");
                File.WriteAllBytes(fixedInput, replacement);
                File.SetLastWriteTimeUtc(fixedInput, inputStamp);
                await Compile(session, CompilationStatus.PlanChanged, reuse: false);
                File.WriteAllBytes(fixedInput, originalFixed);
                File.SetLastWriteTimeUtc(fixedInput, inputStamp);
                await Compile(session, CompilationStatus.PlanChanged, reuse: false);
            }

            EqualFile(survivingLease.AssemblyPath, Path.Combine(intermediate, "App.dll"));
            await using var opaque = new CompilerSession(opaquePlan, options);
            using var ignored1 = (await Compile(opaque, CompilationStatus.Success, reuse: false)).Artifacts!;
            using var ignored2 = (await Compile(opaque, CompilationStatus.Success, reuse: false)).Artifacts!;
        }
        finally
        {
            survivingLease?.Dispose();
            File.WriteAllBytes(appSource, originalApp);
            File.WriteAllBytes(inlineSource, originalInline);
            File.WriteAllBytes(fixedInput, originalFixed);
            File.SetLastWriteTimeUtc(fixedInput, inputStamp);
        }

        Console.WriteLine("Identical-output reuse, generation, private leases, diagnostics and shadow invalidation: PASS");

        async Task<CompilationResult> Compile(CompilerSession session, CompilationStatus status, bool reuse)
        {
            var result = await session.CompileAsync(session.Capture(++revision));
            if (result.Revision == revision && result.Status == status && result.ReusedIdenticalInputs == reuse &&
                (result.Artifacts != null) == (status == CompilationStatus.Success))
                return result;
            result.Artifacts?.Dispose();
            throw new InvalidOperationException($"Revision {revision}: wanted {status}, reuse {reuse}; " +
                $"got {result.Status}, reuse {result.ReusedIdenticalInputs}.\n{string.Join('\n', result.Diagnostics)}");
        }
    }

    internal static async Task CheckDeclaredPlugin(string plan, string source, string fixedInput, string isolatedPlan)
    {
        var original = File.ReadAllBytes(source);
        var input = File.ReadAllBytes(fixedInput);
        var sourceStamp = File.GetLastWriteTimeUtc(source);
        var inputStamp = File.GetLastWriteTimeUtc(fixedInput);
        var (processes, log) = TrackPluginProcesses();
        try
        {
            await using var session = new CompilerSession(plan, new CompilerSessionOptions { ReuseIdenticalOutputs = true }, log: log);
            // Start a save without waiting for restored-launch preparation. Only actual
            // requests may run the plugin, and they must compile the new revision.
            session.StartPreparingReferences();
            File.AppendAllText(source, "\nfun firstSave() = 1\n");
            using var first = (await CompilePlugin(session, 1, CompilationStatus.Success)).Artifacts!;
            using var repeated = (await CompilePlugin(session, 2, CompilationStatus.Success)).Artifacts!;

            File.AppendAllText(source, "\nfun workerReuseProbe(): String = 42\n");
            var failure = await CompilePlugin(session, 3, CompilationStatus.CompilationError);
            Require(failure.Diagnostics.Any(d => d.Code == "RETURN_TYPE_MISMATCH"), "Expected a Kotlin diagnostic with the plugin present.");
            File.WriteAllText(source, Encoding.UTF8.GetString(original) + "\nfun workerReuseProbe(): String = \"edited\"\n");
            using var edited = (await CompilePlugin(session, 4, CompilationStatus.Success)).Artifacts!;
            Require(!File.ReadAllBytes(first.AssemblyPath).SequenceEqual(File.ReadAllBytes(edited.AssemblyPath)),
                "The recovered compile produced the old plugin output after a source edit.");

            File.AppendAllText(fixedInput, "different plugin configuration\n");
            await CompilePlugin(session, 5, CompilationStatus.PlanChanged);
        }
        finally
        {
            File.WriteAllBytes(source, original);
            File.SetLastWriteTimeUtc(source, sourceStamp);
            File.WriteAllBytes(fixedInput, input);
            File.SetLastWriteTimeUtc(fixedInput, inputStamp);
        }
        Require(processes.Count == 3 && processes.Distinct().Count() == 1,
            $"Declared plugin did not run in the same JVM for all successful requests: {string.Join(", ", processes)}.");

        await CheckIsolatedPlugin(isolatedPlan, fixedInput);
        Console.WriteLine("Declared compiler plugin: worker reuse, diagnostic recovery, tracked inputs and explicit isolation: PASS");
    }

    internal static async Task CheckOpaqueResponse(string plan)
    {
        await CheckIsolatedPlugin(plan, null);
        Console.WriteLine("Opaque compiler response: output replay and worker reuse refused: PASS");
    }

    static async Task CheckIsolatedPlugin(string plan, string? fixedInput)
    {
        var opaque = fixedInput == null;
        var (processes, log) = TrackPluginProcesses();
        var deferred = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var session = new CompilerSession(plan, new CompilerSessionOptions { ReuseIdenticalOutputs = true }, log: line =>
        {
            if (line.StartsWith("Reference preparation deferred:", StringComparison.Ordinal))
            {
                deferred.TrySetResult();
                throw new IOException("The host closed its log.");
            }
            log(line);
        }))
        {
            if (fixedInput != null)
            {
                // Observe real background work without racing a timer. A transient read
                // failure and even a broken log sink must leave foreground retry usable.
                using var locked = File.Open(fixedInput, FileMode.Open, FileAccess.Read, FileShare.None);
                session.StartPreparingReferences();
                await deferred.Task.WaitAsync(TimeSpan.FromMinutes(1));
            }
            for (var revision = 1; revision <= 2; revision++)
            {
                using var artifacts = (await CompilePlugin(session, revision, CompilationStatus.Success)).Artifacts!;
                if (opaque)
                    Require(artifacts.Image.StructuralEdits == StructuralEditPolicy.Unsupported,
                        "The opaque response allowed structural edits.");
            }
        }
        Require(processes.Count == 2 && processes.Distinct().Count() == 2,
            $"{(opaque ? "Opaque" : "Explicitly isolated")} plugin requests did not run in fresh JVMs: {string.Join(", ", processes)}.");
    }

    static async Task<CompilationResult> CompilePlugin(CompilerSession session, int revision, CompilationStatus status)
    {
        var result = await session.CompileAsync(session.Capture(revision));
        if (result.Status == status && !result.ReusedIdenticalInputs &&
            (result.Artifacts != null) == (status == CompilationStatus.Success)) return result;
        result.Artifacts?.Dispose();
        throw new InvalidOperationException($"Plugin request {revision}: expected {status} without output replay, got " +
            $"{result.Status}, reuse {result.ReusedIdenticalInputs}.\n{string.Join('\n', result.Diagnostics)}");
    }

    static (ConcurrentQueue<string> Processes, Action<string> Log) TrackPluginProcesses()
    {
        const string marker = "dotkt fixture IR pass pid=";
        var processes = new ConcurrentQueue<string>();
        return (processes, line =>
        {
            if (line.StartsWith(marker, StringComparison.Ordinal)) processes.Enqueue(line[marker.Length..]);
        });
    }

    static string[] Cir(CompilationArtifacts artifacts) => Directory.GetFiles(artifacts.CirDirectory!)
        .Order(StringComparer.Ordinal).Select(File.ReadAllText).ToArray();
    static void EqualFile(string a, string b) =>
        Require(File.ReadAllBytes(a).SequenceEqual(File.ReadAllBytes(b)), $"Outputs differ: '{a}', '{b}'.");
    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
