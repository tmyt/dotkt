using System.Diagnostics;
using DotKt.Build;

namespace DotKt.Watch;

internal sealed class RunningApp : IDisposable
{
    readonly Process process;
    readonly Guid session;
    readonly UpdateChannel channel;
    readonly EditSession edits;

    internal RunningApp(CompilationArtifacts initial, string directory, string hook, string[] args)
    {
        var image = Path.Combine(directory, Path.GetFileName(initial.AssemblyPath));
        var application = Path.Combine(directory, Path.GetFileNameWithoutExtension(initial.AssemblyPath));
        if (!File.Exists(application + ".deps.json") || !File.Exists(application + ".runtimeconfig.json"))
            throw new InvalidOperationException("The private launch is missing SDK runtime manifests. Prepare it with DotKtWatchPrepare.");
        File.Copy(initial.AssemblyPath, image);
        if (initial.PdbPath is { } pdb) File.Copy(pdb, Path.Combine(directory, Path.GetFileName(pdb)));
        edits = new(image, initial.Image);
        session = Guid.NewGuid();
        channel = new(session);

        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, WorkingDirectory = directory };
        start.ArgumentList.Add(image);
        foreach (var arg in args) start.ArgumentList.Add(arg);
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
        var generation = new Generation(session, edits.ModuleId, 0, Guid.Empty);
        var reply = await Exchange(new(Command.Query, generation), stop);
        if (reply.Status != Status.Ready || reply.Current != generation)
            throw new InvalidOperationException(reply.Diagnostic ?? "Unexpected running generation.");
        Console.Error.WriteLine($"watch: ready pid={process.Id}");
    }

    async Task<Receipt> Exchange(Request request, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try { return await channel.Exchange(request, timeout.Token); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            throw new IOException("Runtime did not acknowledge the request.");
        }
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
        var next = new Generation(session, change.ModuleId, change.Generation, change.EncId);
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
        var receipt = await Exchange(request, stop);
        if (receipt.Status != Status.Applied || receipt.Current != next)
            throw new InvalidOperationException(receipt.Diagnostic ?? "No positive acknowledgement.");

        edits.Complete(change, true);
        Console.Error.WriteLine($"watch: applied generation={change.Generation}");
        var notification = await Exchange(new(Command.Notify, next), stop);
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
