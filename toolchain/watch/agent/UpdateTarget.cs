using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.Loader;

namespace DotKt.Watch;

// One reader owns the live vector and generation receipt. Never resolve a
// module again on a later save: another load context can have the same MVID.
internal sealed class UpdateTarget(Assembly target, Guid session)
{
    sealed class Module(Assembly assembly, Guid session)
    {
        internal Assembly Assembly { get; } = assembly;
        internal Generation Current = new(session, assembly.ManifestModule.ModuleVersionId, 0, Guid.Empty);

        internal string? Preflight(Request request)
        {
            var id = request.Update;
            if (request.Command != Command.Apply || request.Metadata == null || request.IL == null)
                return "Incomplete module delta.";
            if (id.Session != Current.Session || id.Module != Current.Module || id.Number != Current.Number + 1 ||
                id.EncId == Guid.Empty) return "Unexpected module generation.";
            try
            {
                using var provider = MetadataReaderProvider.FromMetadataImage([.. request.Metadata]);
                var reader = provider.GetMetadataReader();
                var module = reader.GetModuleDefinition();
                if (module.Generation != id.Number || reader.GetGuid(module.Mvid) != Current.Module ||
                    reader.GetGuid(module.GenerationId) != id.EncId || reader.GetGuid(module.BaseGenerationId) != Current.EncId)
                    return "Delta does not extend the running module.";
                return RuntimeCapabilities.Rejection(reader);
            }
            catch (BadImageFormatException) { return "Invalid delta metadata."; }
        }
    }

    readonly Module entry = new(target, session);
    Module? library;
    Receipt current = new(new(session, target.ManifestModule.ModuleVersionId, 0, Guid.Empty), Status.Ready);
    readonly List<(Module Module, Request Request)> pending = [];

    Generation[]? Members => library == null ? null : [library.Current, entry.Current];

    internal Receipt Handle(Request request)
    {
        var id = request.Update;
        var live = current.Current;
        if (id.Session != live.Session || id.Module != live.Module)
            return Reject("The launched module or session does not match.");
        if (current.Status == Status.Unknown) return current;
        if (!MetadataUpdater.IsSupported || Debugger.IsAttached)
            return current with { Status = Status.Unsupported, Diagnostic = "Hot Reload requires an editable runtime without an attached debugger." };

        switch (request.Command)
        {
            case Command.Bind:
                if (library != null || current.Status != Status.Ready || id != live ||
                    request.Members is not [{ Update: var expected }] || request.LibraryPath is not { } path)
                    return Reject("Unexpected project binding.");
                try
                {
                    var context = AssemblyLoadContext.GetLoadContext(target)!;
                    var assembly = context.LoadFromAssemblyPath(path);
                    var module = new Module(assembly, session);
                    if (module.Current != expected || expected.Module == id.Module ||
                        AssemblyLoadContext.GetLoadContext(assembly) != context || assembly.Location != path)
                        return Reject("The loaded project does not match the staged implementation.");
                    library = module;
                    return current = current with { Members = Members };
                }
                catch (Exception error) { return Reject(error.Message); }
            case Command.Query:
                return current;
            case Command.Notify:
                if (id != live || current.Status != Status.Applied) return Reject("No such applied update.");
                if (current.Notification != Notification.None) return current;
                try
                {
                    var types = pending.Any(p => p.Request.ChangedTypes == null) ? null :
                        pending.SelectMany(p => p.Request.ChangedTypes!.Select(t => p.Module.Assembly.ManifestModule.ResolveType(t)))
                            .Distinct().ToArray();
                    current = current with { Notification = UpdateHandlers.Notify(types) };
                }
                catch (Exception error)
                {
                    current = current with { Notification = Notification.Failed, Diagnostic = error.Message };
                }
                pending.Clear();
                return current;
            case Command.Apply:
            case Command.ApplyGraph:
                if ((request.Command == Command.ApplyGraph) != (library != null)) return Reject("Wrong update mode.");
                if (id == live && current.Status == Status.Applied) return current;
                if (id.Number != live.Number + 1 || id.EncId == Guid.Empty ||
                    current is { Status: Status.Applied, Notification: Notification.None })
                    return Reject("Complete the current generation before applying its successor.");

                var deltas = library == null ? [request] : request.Members;
                if (deltas is not { Length: 1 or 2 }) return Reject("Missing project deltas.");
                var prepared = new List<(Module Module, Request Request)>();
                foreach (var delta in deltas)
                {
                    var module = delta.Update.Module == entry.Current.Module ? entry : library;
                    if (module == null || (prepared.Count != 0 && (prepared[0].Module == entry || module != entry)))
                        return Reject("Expected dependency-first module order.");
                    if (module.Preflight(delta) is { } reason) return Reject(reason);
                    prepared.Add((module, delta));
                }
                foreach (var (module, delta) in prepared)
                {
                    try
                    {
                        MetadataUpdater.ApplyUpdate(module.Assembly, delta.Metadata!, delta.IL!, []);
                        module.Current = delta.Update;
                        pending.Add((module, delta));
                    }
                    catch (Exception ex)
                    {
                        // After entering the runtime there is no rollback guarantee.
                        var detail = string.Join(", ", prepared.Select(p =>
                            $"{p.Request.Update.Module}: {(p.Module == module ? "unknown" :
                                p.Module.Current == p.Request.Update ? "applied" : "not sent")}"));
                        return current = new(live, Status.Unknown, Diagnostic: $"{detail}. {ex.Message}", Members: Members);
                    }
                }
                return current = new(id, Status.Applied, Members: Members);
            default:
                return Reject("Unknown update operation.");
        }

        Receipt Reject(string reason) => new(live, Status.Rejected, Diagnostic: reason, Members: Members);
    }
}
