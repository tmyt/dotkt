using DotKt.Build;

if (args is ["--project-watch", var graphHost, var graphHook, var graphPlan, var root])
{
    await WatchApp.CheckProjects(graphHost, graphHook, graphPlan, root);
    return;
}

if (args is ["--adapter", var adapterPlan, var destination, var pluginSource, var pluginInput, var isolatedPlan])
{
    await using (var compiler = new CompilerSession(adapterPlan))
    {
        using var image = compiler.OpenInitialGeneration(compiler.Capture(1, includeSourceChecksums: true))
            ?? throw new InvalidOperationException("The adapter's ordinary Debug generation was not available.");
        File.Copy(image.AssemblyPath, destination);
        compiler.StartPreparingReferences(); // Close a restored launch before its first edit.
    }
    await ReuseOutputs.CheckDeclaredPlugin(adapterPlan, pluginSource, pluginInput, isolatedPlan);
    return;
}

if (args is ["--opaque-response", var opaqueResponse])
{
    await ReuseOutputs.CheckOpaqueResponse(opaqueResponse);
    return;
}

if (args is ["--reuse-outputs", var reusablePlan, var opaquePlan, var reuseApp])
{
    await ReuseOutputs.Check(reusablePlan, opaquePlan, reuseApp);
    return;
}

if (args is ["--watch-app", var project, var scratch])
{
    await WatchApp.Check(project, scratch);
    return;
}

if (args is ["--callback-cache", var cachePlan, var cacheSource, .. var dependencies])
{
    foreach (var dependency in dependencies)
        System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(dependency);
    await using var cacheSession = new CompilerSession(cachePlan);
    await CallbackCaches.Check(cacheSession, cacheSource);
    return;
}

var (planPath, application) = (args[0], args[1]);
var intermediate = Path.Combine(application, "obj", "Debug", "net10.0");
var source = Path.Combine(application, "App.kt");
var generatorInput = Path.Combine(application, "Generated.kt.in");
var original = File.ReadAllText(source);
var sdkDll = File.ReadAllBytes(Path.Combine(intermediate, "App.dll"));
var sdkPdb = File.ReadAllBytes(Path.Combine(intermediate, "App.pdb"));
var sdkRef = File.ReadAllBytes(Path.Combine(intermediate, "refint", "App.dll"));

using var startup = new CancellationTokenSource();
var cancelOnLaunch = 1;
await using var session = new CompilerSession(planPath, log: line =>
{
    // Java reports the marker from JDK_JAVA_OPTIONS on startup. Exercise cancellation
    // with a live worker using an observable milestone, not a machine-dependent delay.
    if (line.Contains("dotkt.test.session.cancel", StringComparison.Ordinal) && Interlocked.Exchange(ref cancelOnLaunch, 0) == 1)
        startup.Cancel();
});

try
{
    var revision = session.Capture(1);
    try
    {
        using var output = (await session.CompileAsync(revision, startup.Token)).Artifacts;
        throw new InvalidOperationException("Expected cancellation during JVM startup.");
    }
    catch (OperationCanceledException) when (startup.IsCancellationRequested) { }

    using var first = await Success(2);
    EqualToCli(first);

    // Rebuilding a referenced project must be possible while the previous
    // compilation's immutable metadata snapshot is still live.
    var dependency = Path.Combine(application, "..", "dependency", "obj", "Debug", "net10.0", "ref", "Dependency.dll");
    using (File.Open(dependency, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }

    var stale = session.Capture(3);
    File.WriteAllText(source, original + "\nfun broken(): String = 42\n");
    await NoArtifacts(stale, CompilationStatus.Superseded);
    var failed = await NoArtifacts(session.Capture(4), CompilationStatus.CompilationError);
    Check(failed.Diagnostics.Any(d => d is { Severity: "ERROR", File: not null, Line: > 0, Column: > 0 }
        && Path.GetFullPath(d.File) == source), "Source failure lost its diagnostic location.");

    File.WriteAllText(source, original.Replace("\"first\"", "\"second\"", StringComparison.Ordinal));
    var changed = await Success(5);
    var changedPath = changed.AssemblyPath;
    using (changed)
    {
        Check(changed.AssemblyPath != first.AssemblyPath, "Requests shared their assembly destination.");
        Check(!File.ReadAllBytes(changed.AssemblyPath).SequenceEqual(sdkDll), "Edited source produced the old assembly.");
        EqualToCli(first);
        Check(File.ReadAllBytes(Path.Combine(intermediate, "App.dll")).SequenceEqual(sdkDll), "Service changed the CLI output.");
    }
    Check(!File.Exists(changedPath) && File.Exists(first.AssemblyPath), "Disposal didn't isolate artifact ownership.");

    File.WriteAllText(source, original);
    using var restored = await Success(6);
    EqualToCli(restored);

    var generated = Path.Combine(intermediate, "Generated.kt");
    var oldGenerated = File.ReadAllText(generated);
    try
    {
        File.WriteAllText(generated, "package second\nfun generated() = \"other\"\nfun main() = println(generated())\n");
        File.WriteAllText(source, original.Replace("generated()", "second.generated()", StringComparison.Ordinal));
        var duplicate = await NoArtifacts(session.Capture(7), CompilationStatus.CompilationError);
        Check(duplicate.Diagnostics.Any(d => d.Message.Contains("multiple entry points", StringComparison.Ordinal)),
            "Expected a recoverable emitter diagnostic.");
    }
    finally
    {
        File.WriteAllText(generated, oldGenerated);
        File.WriteAllText(source, original);
    }
    using var recovered = await Success(8);
    EqualToCli(recovered);

    System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(
        Path.Combine(application, "bin", "Debug", "net10.0", "DotKt.Stdlib.dll"));
    await LiveEdits.Check(session, source, original);
    await AddedCallbacks.Check(session, source, original);
    await CallbackGenerations.Check(session, source, original);
    await CallbackReachability.Check(session, source, original);

    // The declared generator input is fixed for a plan even when its timestamp, path and
    // length are unchanged. The existing Generated.kt snapshot hasn't changed yet.
    var before = File.GetLastWriteTimeUtc(generatorInput);
    var input = File.ReadAllText(generatorInput);
    File.WriteAllText(generatorInput, input.Replace("/generated", "/different", StringComparison.Ordinal));
    File.SetLastWriteTimeUtc(generatorInput, before);
    await NoArtifacts(session.Capture(1000), CompilationStatus.PlanChanged);
}
finally { File.WriteAllText(source, original); }

Console.WriteLine("SDK compilation plan, CLI parity, recovery, cancellation, leases and invalidation: PASS");

async Task<CompilationArtifacts> Success(long number)
{
    var result = await session.CompileAsync(session.Capture(number));
    Check(result.Status == CompilationStatus.Success && result.Revision == number,
        $"Revision {number}: {result.Status}\n{string.Join('\n', result.Diagnostics)}");
    var artifacts = result.Artifacts ?? throw new InvalidOperationException("Successful request has no artifacts.");
    Check(new[] { "App", "Constructor", "Generated", "Greeting" }.All(
        name => File.Exists(Path.Combine(artifacts.CirDirectory!, name + ".cir.json"))),
        "Incomplete common, platform and generated source outputs.");
    return artifacts;
}

async Task<CompilationResult> NoArtifacts(SourceRevision revision, CompilationStatus expected)
{
    var result = await session.CompileAsync(revision);
    using var unexpected = result.Artifacts;
    Check(result.Status == expected && result.Revision == revision.Number && unexpected == null,
        $"Revision {revision.Number}: expected {expected}, got {result.Status}\n{string.Join('\n', result.Diagnostics)}");
    return result;
}

void EqualToCli(CompilationArtifacts artifacts)
{
    Check(File.ReadAllBytes(artifacts.AssemblyPath).SequenceEqual(sdkDll), "Implementation DLL differs from CLI.");
    Check(File.ReadAllBytes(artifacts.PdbPath!).SequenceEqual(sdkPdb), "Portable PDB differs from CLI.");
    Check(File.ReadAllBytes(artifacts.ReferencePath!).SequenceEqual(sdkRef), "Reference DLL differs from CLI.");
}

static void Check(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
}
