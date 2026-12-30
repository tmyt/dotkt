using DotKt.Build;
using System.Diagnostics;

namespace DotKt.Watch;

// A graph is deliberately small: one SDK-selected Kotlin producer and its
// executable consumer. Each compiler keeps its own plan and output leases.
internal sealed class ProjectCompiler : IAsyncDisposable
{
    readonly PlanInputs template;
    readonly WatchProject edge;
    readonly CompilerSession library;
    readonly DirectoryInfo projections;
    readonly bool reuseCompilerPlugins;
    CompilerSession? app;
    CompilationArtifacts? upstream;
    SourceRevision? selected;

    internal ProjectCompiler(PlanInputs template, bool reuseCompilerPlugins)
    {
        this.template = template;
        this.reuseCompilerPlugins = reuseCompilerPlugins;
        edge = template.Plan.WatchProject!;
        library = new CompilerSession(new PlanInputs(edge.LibraryPlan).OpenProducer(), reuseCompilerPlugins, log: Console.Error.WriteLine);
        projections = Directory.CreateTempSubdirectory("dotkt-watch-klibs-");
    }

    internal CompilationArtifacts Library => upstream!;
    internal IReadOnlyList<string> LibraryTriggers => library.WatchSources;
    internal bool Current(CancellationToken stop)
    {
        if (!library.IsPlanCurrent(stop) || !app!.IsPlanCurrent(stop))
            throw new InvalidOperationException("PlanChanged");
        if (selected!.IsCurrent() && observed!.IsCurrent()) return true;
        // Include transient save/rename locks. Do not idle on a result that was
        // discarded just before sending it to the agent.
        observed = null;
        return false;
    }

    internal async Task<(CompilationArtifacts Output, SourceRevision Source)> Next(SourceWatcher watcher, CancellationToken stop)
    {
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            if (selected != null && observed != null)
                await watcher.WaitForChange(() => selected.WatchSourcesCurrent() && observed.WatchSourcesCurrent(), stop);
            observed = null;
            if (!library.IsPlanCurrent(stop) || !template.IsCurrent(stop))
                throw new InvalidOperationException("PlanChanged");
            if (selected == null || !selected.IsCurrent())
            {
                var (revision, triggersCurrent) = await Capture(() =>
                {
                    var inputs = library.Capture(++sequence);
                    return (inputs, inputs.ObserveWith(template.Plan.WatchSources));
                }, stop);
                await Task.Delay(80, stop);
                if (!revision.IsCurrent()) continue;
                var result = await library.CompileAsync(revision, stop);
                if (result.Status == CompilationStatus.Superseded) continue;
                if (!Succeeded(result))
                {
                    await watcher.WaitForChange(triggersCurrent, stop);
                    continue;
                }
                await Bind(result.Artifacts!, stop);
                selected = revision;
            }
            var snapshot = await Capture(() => app!.Capture(++sequence), stop);
            await Task.Delay(80, stop);
            if (!snapshot.IsCurrent() || !selected.IsCurrent()) continue;
            var built = await app!.CompileAsync(snapshot, stop);
            if (built.Status == CompilationStatus.Superseded) continue;
            observed = snapshot;
            if (!Succeeded(built)) continue;
            try
            {
                if (Current(stop)) return (built.Artifacts!, snapshot);
            }
            catch
            {
                built.Artifacts!.Dispose();
                throw;
            }
            built.Artifacts!.Dispose();
        }
    }

    long sequence;
    SourceRevision? observed;

    static async Task<T> Capture<T>(Func<T> capture, CancellationToken stop)
    {
        // Give replace-on-save the same grace interval as single-project watch.
        var started = Environment.TickCount64;
        while (true)
        {
            try { return capture(); }
            catch (IOException) when (Environment.TickCount64 - started < 2000) { await Task.Delay(100, stop); }
        }
    }

    static bool Succeeded(CompilationResult result)
    {
        foreach (var diagnostic in result.Diagnostics)
            Console.Error.WriteLine($"{diagnostic.File}({diagnostic.Line},{diagnostic.Column}): {diagnostic.Severity} {diagnostic.Code}: {diagnostic.Message}");
        if (result.Status == CompilationStatus.Success) return true;
        if (result.Status == CompilationStatus.PlanChanged) throw new InvalidOperationException("PlanChanged");
        Console.Error.WriteLine("watch: compilation failed; waiting for a new save");
        return false;
    }

    async Task Bind(CompilationArtifacts candidate, CancellationToken stop)
    {
        // Never reproject into a running worker or into the project's build cache.
        if (app != null) await app.DisposeAsync();
        app = null;
        upstream?.Dispose();
        upstream = candidate;
        var reference = template.ProjectReference(candidate);
        var response = Path.Combine(projections.FullName, "references.rsp");
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        await File.WriteAllLinesAsync(response, edge.ProjectionInputs.Select(p =>
            comparer.Equals(p, edge.CompileSlot) ? reference : p), stop);
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            WorkingDirectory = template.Plan.WorkingDirectory,
            RedirectStandardOutput = true
        };
        foreach (var argument in new[] { edge.Projector, "--out", projections.FullName, "@" + response })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        try
        {
            // Standard output belongs to the running app. dll2klib sends
            // diagnostics to stderr and its progress reports to stdout.
            await process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, stop);
            await process.WaitForExitAsync(stop);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        if (process.ExitCode != 0) throw new InvalidDataException("Could not project the candidate library.");
        app = new CompilerSession(template.WithProjectOutput(candidate, projections.FullName), reuseCompilerPlugins, log: Console.Error.WriteLine);
    }

    public async ValueTask DisposeAsync()
    {
        if (app != null) await app.DisposeAsync();
        upstream?.Dispose();
        await library.DisposeAsync();
        projections.Delete(recursive: true);
    }
}
