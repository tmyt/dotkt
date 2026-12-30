using System.Diagnostics;
using DotKt.Build;

namespace DotKt.Watch;

internal sealed partial class RunningApp : IDisposable
{
    readonly Process process;
    readonly UpdateChannel channel;
    readonly EditSession edits;
    readonly WatchOutput output;
    readonly bool adapter;
    Generation running;

    internal RunningApp(CompilationArtifacts initial, string directory, string hook, string[] args,
        CompilationArtifacts? library, string workingDirectory, string? dotnet, WatchOutput output, bool adapter)
    {
        this.output = output;
        this.adapter = adapter;
        var image = Path.Combine(directory, Path.GetFileName(initial.AssemblyPath));
        var application = Path.Combine(directory, Path.GetFileNameWithoutExtension(initial.AssemblyPath));
        if (!File.Exists(application + ".deps.json") || !File.Exists(application + ".runtimeconfig.json"))
            throw new InvalidOperationException("The private launch is missing SDK runtime manifests. Prepare it with DotKtWatchPrepare.");
        File.Copy(initial.AssemblyPath, image);
        if (initial.PdbPath is { } pdb) File.Copy(pdb, Path.Combine(directory, Path.GetFileName(pdb)));
        edits = new(image, initial.Image);
        var session = Guid.NewGuid();
        running = new(session, edits.ModuleId, 0, Guid.Empty);
        channel = new(session);
        var start = new ProcessStartInfo(dotnet ?? "dotnet") { UseShellExecute = false, WorkingDirectory = workingDirectory };
        start.ArgumentList.Add(image);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment[Protocol.PriorModifiable] = Environment.GetEnvironmentVariable("DOTNET_MODIFIABLE_ASSEMBLIES");
        start.Environment[Protocol.PriorHooks] = Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS");
        start.Environment["DOTNET_MODIFIABLE_ASSEMBLIES"] = "debug";
        start.Environment["DOTNET_STARTUP_HOOKS"] = start.Environment.TryGetValue("DOTNET_STARTUP_HOOKS", out var hooks) && !string.IsNullOrEmpty(hooks)
            ? hooks + Path.PathSeparator + hook : hook;
        start.Environment[Protocol.SessionKey] = session.ToString("N");
        try
        {
            if (library != null) StageLibrary(directory, library);
            process = Process.Start(start)!;
        }
        catch { dependency?.Dispose(); edits.Dispose(); channel.Dispose(); throw; }
    }

    internal async Task<int> WaitForExitAsync()
    {
        await process.WaitForExitAsync().ConfigureAwait(false);
        return process.ExitCode;
    }

    internal async Task Connect(CancellationToken stop)
    {
        var query = dependency == null ? new Request(Command.Query, running) :
            new Request(Command.Bind, running, Members: [new(Command.Query, libraryGeneration)], LibraryPath: libraryPath);
        Receipt reply;
        try { reply = await channel.Exchange(query, stop); }
        catch (EndOfStreamException) when (query.Command == Command.Query)
        {
            // A short-lived app may finish before replying to the initial
            // read-only query. Reconnect once; process exit cancels the wait.
            // Never retry a Bind or Apply on this path.
            reply = await channel.Exchange(query, stop);
        }
        if (reply.Status != Status.Ready || reply.Current != running ||
            dependency != null && !Confirmed(reply, libraryGeneration, appGeneration))
            throw new InvalidOperationException(reply.Diagnostic ?? "Unexpected running generation.");
        Console.Error.WriteLine($"watch: ready pid={process.Id}");
    }

    // False only when this request was superseded before sending and must be rebuilt.
    internal async Task<bool> TryUpdate(CompilationArtifacts candidate, SourceRevision revision,
        Func<CancellationToken, bool> isPlanCurrent, CancellationToken stop)
    {
        var result = edits.Prepare(candidate.AssemblyPath, candidate.Image);
        if (result is not PendingUpdate change)
        {
            Console.Error.WriteLine(result is RestartRequired restart
                ? $"watch: restart required: {restart.Reason}" : "watch: unchanged");
            return true;
        }
        var previous = running;
        var next = new Generation(previous.Session, change.ModuleId, change.Generation, change.EncId);
        var request = new Request(Command.Apply, next, change.Metadata.ToArray(), change.IL.ToArray(),
            change.ChangedTypes.ToArray());
        if (!isPlanCurrent(stop))
        {
            edits.Complete(change, applied: false);
            throw new InvalidOperationException("PlanChanged");
        }
        if (!revision.IsCurrent())
        {
            edits.Complete(change, false);
            return false;
        }
        var receipt = await channel.Exchange(request, stop);
        if (receipt is { Status: Status.Rejected, Notification: Notification.None } && receipt.Current == previous)
        {
            // The agent explicitly refused before Apply, and its complete
            // generation identity still matches our last acknowledgement.
            edits.Complete(change, applied: false);
            Console.Error.WriteLine($"watch: update rejected: {receipt.Diagnostic ?? "The runtime refused the update."}");
            return true;
        }
        if (receipt.Status != Status.Applied || receipt.Current != next)
            throw new InvalidOperationException(receipt.Diagnostic ?? "No positive acknowledgement.");

        edits.Complete(change, true);
        running = next;
        output.Applied(change.Generation, change.RecreatedState);
        await Notify(stop);
        return true;
    }

    // Both launch modes have committed their acknowledged update before this
    // exchange. A missing notification receipt must not imply a failed Apply.
    async Task Notify(CancellationToken stop)
    {
        Receipt receipt;
        try { receipt = await channel.Exchange(new(Command.Notify, running), stop); }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            throw new InvalidOperationException($"Code was applied, but notification status is unknown. {e.Message}", e);
        }
        if (receipt.Current != running || receipt.Status != Status.Applied ||
            dependency != null && !Confirmed(receipt, libraryGeneration, appGeneration))
            throw new InvalidOperationException("Code was applied, but notification status is unknown.");
        output.Notified(receipt, adapter);
    }

    public void Dispose()
    {
        channel.Dispose();
        dependency?.Dispose();
        edits.Dispose();
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }
        finally { process.Dispose(); }
    }
}
