using System.Collections.Concurrent;
using androidx.compose.runtime;
using DotKt.Watch;
using DotKt.Watch.Compose;

namespace ComposeWatchProbe;

public sealed class HostDispatcher
{
    private readonly ConcurrentQueue<Action> queue = new();
    private readonly int owner = Environment.CurrentManagedThreadId;
    public int Pending => queue.Count;
    public bool FailQueue { get; set; }
    public bool RunInline { get; set; }

    public IDisposable Attach(Recomposer recomposer) => ComposeUpdates.Attach(recomposer, action =>
    {
        if (FailQueue) throw new InvalidOperationException("Probe dispatcher rejected the request.");
        if (RunInline) action();
        else queue.Enqueue(action);
    });

    public void Drain()
    {
        if (owner != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Probe dispatcher was drained on the wrong thread.");
        while (queue.TryDequeue(out var action)) action();
    }

    public static void NotifyOnWorker()
    {
        if (Task.Run(() => UpdateHandlers.Notify(null)).GetAwaiter().GetResult() != Notification.Delivered)
            throw new InvalidOperationException("No metadata update handler was found.");
    }

    public static bool NotificationFailed(string reason)
    {
        try { NotifyOnWorker(); return false; }
        catch (AggregateException error)
        {
            return error.Flatten().InnerExceptions.Any(e => e.Message.Contains(reason, StringComparison.Ordinal));
        }
    }
}
