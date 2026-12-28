using System.Collections.Concurrent;
using androidx.compose.runtime;
using DotKt.Watch;

namespace ComposeWatchProbe;

public sealed class HostDispatcher
{
    private readonly ConcurrentQueue<Action> queue = new();
    private readonly int owner = Environment.CurrentManagedThreadId;
    public int Pending => queue.Count;
    public bool FailQueue { get; set; }
    public bool RunInline { get; set; }

    private static Func<Recomposer, Action<Action>, IDisposable>? Connect =>
        AppContext.GetData("DotKt.Watch.Compose.Attach") as Func<Recomposer, Action<Action>, IDisposable>;

    public IDisposable Attach(Recomposer recomposer) => Connect?.Invoke(recomposer, action =>
    {
        if (FailQueue) throw new InvalidOperationException("Probe dispatcher rejected the request.");
        if (RunInline) action();
        else queue.Enqueue(action);
    }) ?? Empty.Instance;

    private sealed class Empty : IDisposable
    {
        public static readonly Empty Instance = new();
        public void Dispose() { }
    }

    public void Drain()
    {
        if (owner != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Probe dispatcher was drained on the wrong thread.");
        while (queue.TryDequeue(out var action)) action();
    }

    public static void NotifyOnWorker()
    {
        var result = Task.Run(() => UpdateHandlers.Notify(null)).GetAwaiter().GetResult();
        // Other assemblies can have handlers even without the optional hook.
        if (Connect != null && result != Notification.Delivered)
            throw new InvalidOperationException($"Unexpected notification: {result}");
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
