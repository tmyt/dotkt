using DotKt.Build;
using DotKt.Watch;
using System.Runtime.InteropServices;

var temporary = args is ["--sdk-temporary", ..];
var sdk = temporary || args is ["--sdk", ..];
if (sdk) args = args[1..];
var isolatePlugins = args is ["--no-reuse-compiler-plugins", ..];
if (isolatePlugins || args is ["--reuse-compiler-plugins", ..]) args = args[1..];
if (args.Length < 2 || args[0].StartsWith("--", StringComparison.Ordinal))
{
    Console.Error.WriteLine("Usage: DotKt.Watch [--sdk] [--no-reuse-compiler-plugins] <DotKtWatchPrepare plan> <update agent> [application arguments...]");
    return 2;
}
using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; shutdown.Cancel(); };
using var terminate = OperatingSystem.IsWindows() ? null :
    PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal => { signal.Cancel = true; shutdown.Cancel(); });
var plan = Path.GetFullPath(args[0]);
var hook = Path.GetFullPath(args[1]);
var launch = Path.Combine(Path.GetDirectoryName(plan)!, "run");
var output = new WatchOutput(Console.Error, Environment.GetEnvironmentVariable("DOTKT_WATCH_VERBOSE") == "1");
try
{
    return await Run(shutdown.Token);
}
catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { return 0; }
catch (Exception error)
{
    Console.Error.WriteLine($"watch: {error.Message}");
    return 1;
}
finally
{
    // Only the run protocol transfers ownership of a fresh SDK launch.
    // IDE launches and caller-supplied plan directories remain caller-owned.
    var directory = new FileInfo(plan).Directory!;
    if (temporary && directory.Parent?.Name == "dotkt-watch" &&
        Guid.TryParseExact(directory.Name, "D", out _) && Path.GetFileName(plan) == "plan.json")
    {
        try { directory.Delete(recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"watch: cannot remove temporary launch; run dotnet clean after exit: {e.Message}");
        }
    }
}

async Task<int> Run(CancellationToken stop)
{
    if (!Directory.Exists(launch) || !File.Exists(hook))
        throw new InvalidOperationException("Prepare a private launch with DotKtWatchPrepare and supply the built update agent.");
    if (hook.Contains(Path.PathSeparator))
        throw new InvalidOperationException("Provide distinct startup hook files with no path-list separator.");
    using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
    var template = new PlanInputs(plan);
    await using var compiler = template.Plan.WatchProject == null
        ? new CompilerSession(template, reuseCompilerPlugins: !isolatePlugins, log: Console.Error.WriteLine) : null;
    await using var graph = compiler == null ? new ProjectCompiler(template, !isolatePlugins, output) : null;
    using var watcher = new SourceWatcher(template.Plan.WatchSources.Concat(graph?.LibraryTriggers ?? []));
    var developmentHook = template.Plan.Adapter?.StartupHook;
    if (developmentHook is null && template.Plan.CompilerPlugins.Count != 0)
        Console.Error.WriteLine("watch: compiler plugins are active without a registered Hot Reload adapter; no UI refresh or structural edits.");
    if (developmentHook is not null &&
        (!File.Exists(developmentHook) || developmentHook.Contains(Path.PathSeparator) ||
         string.Equals(developmentHook, hook, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
        throw new InvalidOperationException("Provide distinct startup hook files with no path-list separator.");
    using var first = graph == null
        ? await NextBuild(compiler!, watcher, null, stop, initial: true) : await Next(null, stop);
    var hooks = developmentHook == null ? hook : developmentHook + Path.PathSeparator + hook;
    using var app = new RunningApp(first.Artifacts, launch, hooks, args[2..], graph?.Library,
        sdk ? Environment.CurrentDirectory : launch, sdk ? Environment.ProcessPath : null, output, developmentHook != null);
    var exit = app.WaitForExitAsync();
    var updates = Watch(first.Revision, lifetime.Token);
    await Task.WhenAny(exit, updates);
    if (exit.IsCompleted)
    {
        await lifetime.CancelAsync();
        try { await updates; } catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }
    else
    {
        try { await updates; }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            // A plan change or an unknown receipt freezes updates, not the app.
            Console.Error.WriteLine($"watch: updates stopped: {e.Message} Restart explicitly to resume.");
        }
    }
    return await exit.WaitAsync(stop);

    async Task<Build> Next(SourceRevision? previous, CancellationToken token)
    {
        if (graph == null) return await NextBuild(compiler!, watcher, previous, token);
        var (output, source) = await graph.Next(watcher, token);
        return new(source, output);
    }

    async Task Watch(SourceRevision? previous, CancellationToken token)
    {
        await app.Connect(token);
        compiler?.StartPreparingReferences(token);
        while (true)
        {
            using var built = await Next(previous, token);
            previous = built.Revision;
            if (graph != null)
                await app.UpdateProjects(graph, built.Artifacts, token);
            else if (!await app.TryUpdate(built.Artifacts, previous, compiler!.IsPlanCurrent, token))
                previous = null; // The save still needs a fresh candidate, even if only an excluded input raced it.
        }
    }
}

async Task<Build> NextBuild(CompilerSession compiler, SourceWatcher watcher, SourceRevision? previous, CancellationToken stop,
    bool initial = false)
{
    // Watch contents, not timestamps or editor rename events. Only SDK-selected files
    // participate. One serialized build at a time; a newer save supersedes its output.
    long revision = previous?.Number + 1 ?? 0;
    long? unavailableSince = null;
    while (true)
    {
        stop.ThrowIfCancellationRequested();
        if (previous != null)
            await watcher.WaitForChange(previous.WatchSourcesCurrent, stop);
        previous = null;
        SourceRevision snapshot;
        try
        {
            snapshot = compiler.Capture(revision++, includeSourceChecksums: initial);
            unavailableSince = null;
            await Task.Delay(80, stop);
            if (!snapshot.IsCurrent()) continue;
        }
        catch (IOException ex)
        {
            // An atomic save may temporarily remove or exclusively open a file.
            unavailableSince ??= Environment.TickCount64;
            if (Environment.TickCount64 - unavailableSince > 2000)
                throw new IOException($"Selected source unavailable; prepare a new plan. {ex.Message}", ex);
            await Task.Delay(100, stop);
            continue;
        }
        previous = snapshot;
        if (initial && compiler.OpenInitialGeneration(snapshot, stop) is { } built)
        {
            Console.Error.WriteLine("watch: loaded Debug generation from DLL and Portable PDB");
            return new(snapshot, built);
        }
        initial = false;
        var result = await compiler.CompileAsync(snapshot, stop);
        if (result.Status == CompilationStatus.Superseded) { previous = null; continue; }
        output.Diagnostics(result);
        if (result.Status is CompilationStatus.CompilationError or CompilationStatus.CompilerFailure)
        {
            Console.Error.WriteLine("watch: compilation failed; waiting for a new save");
            continue;
        }
        if (result.Artifacts is null) throw new InvalidOperationException(result.Status.ToString());
        return new(snapshot, result.Artifacts);
    }
}

sealed record Build(SourceRevision Revision, CompilationArtifacts Artifacts) : IDisposable
{
    public void Dispose() => Artifacts.Dispose();
}
