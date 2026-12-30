using DotKt.Build;

namespace DotKt.Watch;

// Only the host chooses verbosity. The service retains the complete diagnostic
// stream, including the reference snapshot replayed on each request.
internal sealed class WatchOutput(TextWriter output, bool detailed)
{
    internal void Diagnostics(CompilationResult result)
    {
        foreach (var d in result.Diagnostics)
        {
            if (d.Severity == "TRACE" && !detailed) continue;
            var location = d.File == null ? "" : $"{d.File}({d.Line},{d.Column}): ";
            var code = string.IsNullOrEmpty(d.Code) ? "" : " " + d.Code;
            output.WriteLine($"{location}{d.Severity}{code}: {d.Message}");
        }
    }

    internal void Applied(int generation, IEnumerable<StateRecreation> scopes, string graph = "")
    {
        output.WriteLine("DotKt: Kotlin changes applied.");
        if (detailed) output.WriteLine($"watch: applied generation={generation}{graph}");
        foreach (var scope in scopes)
        {
            var file = Path.GetFileName(scope.Document);
            var location = scope.Line is { } line ? $"{file}:{line}" : file;
            output.WriteLine($"DotKt: UI state may reset at {location}.");
            if (detailed)
            {
                var boundary = scope.Line == null ? $"{file} scope {scope.Scope}" : location;
                output.WriteLine($"watch: state recreation requested: {boundary}: {scope.Reason}");
            }
        }
    }

    internal void Notified(Receipt receipt, bool adapter)
    {
        if (detailed) output.WriteLine($"watch: notification={receipt.Notification} {receipt.Diagnostic}");
        switch (receipt.Notification)
        {
            case Notification.Delivered:
            case Notification.NoHandlers or Notification.CacheCleared when !adapter:
                break;
            case Notification.NoHandlers or Notification.CacheCleared:
                output.WriteLine("DotKt: No application update handler ran. The UI may not refresh.");
                break;
            case Notification.Failed:
                output.WriteLine($"DotKt: Update notification failed. {receipt.Diagnostic}");
                break;
            default:
                throw new InvalidOperationException("Code was applied, but notification status is unknown.");
        }
    }
}
