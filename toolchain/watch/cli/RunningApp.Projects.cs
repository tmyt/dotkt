using DotKt.Build;

namespace DotKt.Watch;

internal sealed partial class RunningApp
{
    EditSession? dependency;
    string? libraryPath;
    Generation libraryGeneration, appGeneration;

    void StageLibrary(string directory, CompilationArtifacts library)
    {
        libraryPath = Path.Combine(directory, Path.GetFileName(library.AssemblyPath));
        if (!File.Exists(libraryPath)) throw new InvalidOperationException("Missing SDK copy-local library.");
        // MSBuild may have staged links to ordinary build output. Replace the
        // directory entry instead of modifying the file those links point to.
        Stage(library.AssemblyPath, libraryPath);
        if (library.PdbPath is { } pdb) Stage(pdb, Path.Combine(directory, Path.GetFileName(pdb)));

        static void Stage(string source, string destination)
        {
            var temporary = destination + "." + Guid.NewGuid().ToString("N");
            File.Copy(source, temporary);
            try { File.Move(temporary, destination, overwrite: true); }
            finally { File.Delete(temporary); }
        }
        dependency = new(libraryPath, library.Image);
        libraryGeneration = new(running.Session, dependency.ModuleId, 0, Guid.Empty);
        appGeneration = running;
    }

    static bool Confirmed(Receipt receipt, Generation library, Generation app) =>
        receipt.Members is [var x, var y] && x == library && y == app;

    internal async Task UpdateProjects(ProjectCompiler graph, CompilationArtifacts candidate,
        SourceRevision source, CancellationToken stop)
    {
        var upstream = dependency!.Prepare(graph.Library.AssemblyPath, graph.Library.Image);
        var downstream = edits.Prepare(candidate.AssemblyPath, candidate.Image, upstream is PendingUpdate);
        var changes = new List<Request>();
        var lib = Add(upstream, libraryGeneration);
        var app = Add(downstream, appGeneration);
        if ((upstream as RestartRequired ?? downstream as RestartRequired) is { } refused)
        {
            Complete(false);
            Console.Error.WriteLine($"watch: restart required: {refused.Reason}");
            return;
        }
        if (changes.Count == 0)
        {
            Console.Error.WriteLine("watch: unchanged");
            return;
        }

        var next = running with { Number = running.Number + 1, EncId = Guid.NewGuid() };
        var request = new Request(Command.ApplyGraph, next, Members: [.. changes]);
        if (!graph.Current(stop) || !source.IsCurrent())
        {
            Complete(false);
            return;
        }
        var receipt = await channel.Exchange(request, stop);
        if (receipt.Status == Status.Rejected && receipt.Current == running &&
            Confirmed(receipt, libraryGeneration, appGeneration))
        {
            Complete(false);
            Console.Error.WriteLine($"watch: update rejected: {receipt.Diagnostic}");
            return;
        }
        if (receipt.Status != Status.Applied || receipt.Current != next || !Confirmed(receipt, lib, app))
            throw new InvalidOperationException(receipt.Diagnostic ?? "No positive acknowledgement for the full graph.");
        Complete(true);
        (running, libraryGeneration, appGeneration) = (next, lib, app);
        Console.Error.WriteLine($"watch: applied generation={next.Number} library={lib.Number} application={app.Number}");
        var notification = await channel.Exchange(new(Command.Notify, next), stop);
        if (notification.Status != Status.Applied || notification.Current != next ||
            notification.Notification == Notification.None || !Confirmed(notification, lib, app))
            throw new InvalidOperationException("Project updates applied, but notification status is unknown.");
        Console.Error.WriteLine($"watch: notification={notification.Notification} {notification.Diagnostic}");

        Generation Add(EditResult result, Generation prior)
        {
            if (result is not PendingUpdate change) return prior;
            var generation = new Generation(running.Session, change.ModuleId, change.Generation, change.EncId);
            changes.Add(new(Command.Apply, generation, change.Metadata.ToArray(), change.IL.ToArray(), change.ChangedTypes.ToArray()));
            return generation;
        }

        void Complete(bool applied)
        {
            if (upstream is PendingUpdate first) dependency.Complete(first, applied);
            if (downstream is PendingUpdate second) edits.Complete(second, applied);
        }
    }
}
