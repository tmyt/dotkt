using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;

namespace DotKt.Watch;

// One reader owns all requests, including recovery queries. A new connection
// cannot observe the interval between ApplyUpdate returning and recording it.
internal sealed class UpdateTarget(Assembly target, Guid session)
{
    Receipt current = new(new(session, target.ManifestModule.ModuleVersionId, 0, Guid.Empty), Status.Ready);
    int[]? changedTypes;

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
            case Command.Query:
                return current;
            case Command.Notify:
                if (id != live || current.Status != Status.Applied) return Reject("No such applied update.");
                if (current.Notification != Notification.None) return current;
                try
                {
                    var types = changedTypes?.Select(t => target.ManifestModule.ResolveType(t)).Distinct().ToArray();
                    current = current with { Notification = UpdateHandlers.Notify(types) };
                }
                catch (Exception error)
                {
                    current = current with { Notification = Notification.Failed, Diagnostic = error.Message };
                }
                return current;
            case Command.Apply:
                if (id == live && current.Status == Status.Applied) return current;
                if (id.Number != live.Number + 1 || id.EncId == Guid.Empty ||
                    current is { Status: Status.Applied, Notification: Notification.None })
                    return Reject("Complete the current generation before applying its successor.");
                if (request.Metadata == null || request.IL == null) return Reject("Incomplete delta.");
                try
                {
                    using var provider = MetadataReaderProvider.FromMetadataImage([.. request.Metadata]);
                    var reader = provider.GetMetadataReader();
                    var module = reader.GetModuleDefinition();
                    if (module.Generation != id.Number || reader.GetGuid(module.Mvid) != live.Module ||
                        reader.GetGuid(module.GenerationId) != id.EncId || reader.GetGuid(module.BaseGenerationId) != live.EncId)
                        return Reject("Delta does not extend the running module.");
                    if (RuntimeCapabilities.Rejection(reader) is { } reason) return Reject(reason);
                }
                catch (BadImageFormatException)
                {
                    return Reject("Invalid delta metadata.");
                }

                try
                {
                    MetadataUpdater.ApplyUpdate(target, request.Metadata, request.IL, []);
                }
                catch (Exception ex)
                {
                    // After entering the runtime there is no rollback guarantee.
                    return current = new(live, Status.Unknown, Diagnostic: ex.Message);
                }
                changedTypes = request.ChangedTypes;
                return current = new(id, Status.Applied);
            default:
                return Reject("Unknown update operation.");
        }

        Receipt Reject(string reason) => new(live, Status.Rejected, Diagnostic: reason);
    }
}
