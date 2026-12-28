using DotKt.Build;
using DotKt.Watch;
using System.Runtime.InteropServices;

string? developmentHook = null;
bool reusePlugins = false;
while (args.Length > 0)
{
    if (args[0] == "--reuse-compiler-plugins" && !reusePlugins)
    {
        reusePlugins = true;
        args = args[1..];
    }
    else if (args[0] == "--startup-hook" && args.Length > 1 && developmentHook == null)
    {
        developmentHook = Path.GetFullPath(args[1]);
        args = args[2..];
    }
    else break;
}
if (args.Length < 2 || args[0].StartsWith("--", StringComparison.Ordinal))
{
    Console.Error.WriteLine("Usage: DotKt.Watch [--startup-hook <path>] [--reuse-compiler-plugins] <DotKtWatchPrepare plan> <update agent> [application arguments...]");
    return 2;
}
using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; shutdown.Cancel(); };
using var terminate = OperatingSystem.IsWindows() ? null :
    PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal => { signal.Cancel = true; shutdown.Cancel(); });
var plan = Path.GetFullPath(args[0]);
var hook = Path.GetFullPath(args[1]);
var launch = Path.Combine(Path.GetDirectoryName(plan)!, "run");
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

async Task<int> Run(CancellationToken stop)
{
    if (!Directory.Exists(launch) || !File.Exists(hook))
        throw new InvalidOperationException("Prepare a private launch with DotKtWatchPrepare and supply the built update agent.");
    if (hook.Contains(Path.PathSeparator) || developmentHook is not null &&
        (!File.Exists(developmentHook) || developmentHook.Contains(Path.PathSeparator) || developmentHook == hook))
        throw new InvalidOperationException("Provide distinct startup hook files with no path-list separator.");
    using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
    await using var compiler = new CompilerSession(plan, reuseCompilerPlugins: reusePlugins, log: Console.Error.WriteLine);
    using var first = await NextBuild(compiler, null, stop);
    var hooks = developmentHook == null ? hook : developmentHook + Path.PathSeparator + hook;
    using var app = new RunningApp(first.Artifacts, launch, hooks, args[2..]);
    var exit = app.WaitForExitAsync();
    var updates = Watch(compiler, app, first.Revision, lifetime.Token);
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
}

static async Task Watch(CompilerSession compiler, RunningApp app, SourceRevision previous, CancellationToken stop)
{
    await app.Connect(stop);
    while (true)
    {
        using var built = await NextBuild(compiler, previous, stop);
        previous = built.Revision;
        await app.Update(built.Artifacts, previous, compiler.IsPlanCurrent, stop);
    }
}

static async Task<Build> NextBuild(CompilerSession compiler, SourceRevision? previous, CancellationToken stop)
{
    // Watch contents, not timestamps or editor rename events. Only SDK-selected files
    // participate. One serialized build at a time; a newer save supersedes its output.
    long revision = previous?.Number + 1 ?? 0;
    long? unavailableSince = null;
    while (true)
    {
        stop.ThrowIfCancellationRequested();
        SourceRevision snapshot;
        try
        {
            if (previous != null)
            {
                await Task.Delay(100, stop);
                if (previous.IsCurrent()) continue;
            }
            snapshot = compiler.Capture(revision++);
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
        var result = await compiler.CompileAsync(snapshot, stop);
        if (result.Status == CompilationStatus.Superseded) { previous = null; continue; }
        foreach (var d in result.Diagnostics)
            Console.Error.WriteLine($"{d.File}({d.Line},{d.Column}): {d.Severity} {d.Code}: {d.Message}");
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
