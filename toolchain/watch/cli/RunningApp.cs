using System.Diagnostics;
using DotKt.Build;

namespace DotKt.Watch;

internal sealed class RunningApp : IDisposable
{
    readonly Process process;
    readonly UpdateChannel channel;
    readonly EditSession edits;
    Generation running;

    internal RunningApp(CompilationArtifacts initial, string directory, string hook, string[] args)
    {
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

        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, WorkingDirectory = directory };
        start.ArgumentList.Add(image);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment[Protocol.PriorModifiable] = Environment.GetEnvironmentVariable("DOTNET_MODIFIABLE_ASSEMBLIES");
        start.Environment[Protocol.PriorHooks] = Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS");
        start.Environment["DOTNET_MODIFIABLE_ASSEMBLIES"] = "debug";
        start.Environment["DOTNET_STARTUP_HOOKS"] = start.Environment.TryGetValue("DOTNET_STARTUP_HOOKS", out var hooks) && !string.IsNullOrEmpty(hooks)
            ? hooks + Path.PathSeparator + hook : hook;
        start.Environment[Protocol.SessionKey] = session.ToString("N");
        try { process = Process.Start(start)!; }
        catch { edits.Dispose(); channel.Dispose(); throw; }
    }


    internal async Task<int> WaitForExitAsync()
    {
        await process.WaitForExitAsync().ConfigureAwait(false);
        return process.ExitCode;
    }

    internal async Task Connect(CancellationToken stop)
    {
        var reply = await channel.Exchange(new(Command.Query, running), stop);
        if (reply.Status != Status.Ready || reply.Current != running)
            throw new InvalidOperationException(reply.Diagnostic ?? "Unexpected running generation.");
        Console.Error.WriteLine($"watch: ready pid={process.Id}");
    }

    internal async Task Update(CompilationArtifacts candidate, SourceRevision revision,
        Func<CancellationToken, bool> isPlanCurrent, CancellationToken stop)
    {
        var result = edits.Prepare(candidate.AssemblyPath, candidate.Image);
        if (result is not PendingUpdate change)
        {
            Console.Error.WriteLine(result is RestartRequired restart
                ? $"watch: restart required: {restart.Reason}" : "watch: unchanged");
            return;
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
            return;
        }
        var receipt = await channel.Exchange(request, stop);
        if (receipt is { Status: Status.Rejected, Notification: Notification.None } && receipt.Current == previous)
        {
            // The agent explicitly refused before Apply, and its complete
            // generation identity still matches our last acknowledgement.
            edits.Complete(change, applied: false);
            Console.Error.WriteLine($"watch: update rejected: {receipt.Diagnostic ?? "The runtime refused the update."}");
            return;
        }
        if (receipt.Status != Status.Applied || receipt.Current != next)
            throw new InvalidOperationException(receipt.Diagnostic ?? "No positive acknowledgement.");

        edits.Complete(change, true);
        running = next;
        Console.Error.WriteLine($"watch: applied generation={change.Generation}");
        var notification = await channel.Exchange(new(Command.Notify, next), stop);
        if (notification.Current != next || notification.Status != Status.Applied ||
            notification.Notification == Notification.None)
            throw new InvalidOperationException("Code was applied, but notification status is unknown.");
        Console.Error.WriteLine($"watch: notification={notification.Notification} {notification.Diagnostic}");
    }

    public void Dispose()
    {
        channel.Dispose();
        edits.Dispose();
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }
        finally { process.Dispose(); }
    }
}
