using androidx.compose.runtime;
using androidx.compose.runtime.tooling;

namespace DotKt.Watch.Compose;

public static class ComposeUpdates
{
    private static readonly object Gate = new();
    private static readonly Dictionary<Recomposer, Registration> Hosts = new(ReferenceEqualityComparer.Instance);
    private static readonly Dictionary<RecomposeScope, ObservedComposition> Scopes = new(ReferenceEqualityComparer.Instance);
    private static bool enabled;

    internal static void Enable()
    {
        lock (Gate) enabled = true;
    }

    /// <summary>Call once on the dispatcher which owns the recomposer, before creating its initial composition.</summary>
    /// <param name="recomposer">The host's recomposer (not a new or replacement composition).</param>
    /// <param name="enqueue">Queue work on that dispatcher, without executing it inline. Throw if queuing fails.</param>
    /// <returns>A subscription to dispose with the recomposer. A non-watch launch does not register an observer.</returns>
    public static IDisposable Attach(Recomposer recomposer, Action<Action> enqueue)
    {
        ArgumentNullException.ThrowIfNull(recomposer);
        ArgumentNullException.ThrowIfNull(enqueue);
        Registration registration;
        lock (Gate)
        {
            if (!enabled) return Inactive.Instance;
            registration = new(recomposer, enqueue);
            if (!Hosts.TryAdd(recomposer, registration))
                throw new InvalidOperationException("The recomposer already has a Compose watch registration.");
        }
        try
        {
            registration.Start();
            return registration;
        }
        catch
        {
            registration.Dispose();
            throw;
        }
    }

    internal static void ScheduleRefresh()
    {
        Registration[] hosts;
        lock (Gate) hosts = Hosts.Values.ToArray();
        List<Exception>? failures = null;
        foreach (var host in hosts)
        {
            try { host.Schedule(); }
            catch (Exception e) { (failures ??= []).Add(e); }
        }
        if (failures is not null) throw new AggregateException("Could not schedule Compose refresh.", failures);
    }

    private sealed class Inactive : IDisposable
    {
        internal static readonly Inactive Instance = new();
        public void Dispose() { }
    }

    private sealed class Registration(Recomposer recomposer, Action<Action> enqueue) :
        IDisposable, CompositionRegistrationObserver
    {
        private readonly Dictionary<ObservableComposition, ObservedComposition> compositions =
            new(ReferenceEqualityComparer.Instance);
        private CompositionObserverHandle? subscription;
        private bool disposed;
        private bool pending;

        internal void Start()
        {
            var handle = CompositionObserverKt.observe(recomposer, this);
            lock (Gate)
            {
                if (!disposed)
                {
                    subscription = handle;
                    return;
                }
            }
            handle.dispose();
        }

        public void onCompositionRegistered(ObservableComposition composition)
        {
            var observed = new ObservedComposition(this);
            lock (Gate)
            {
                if (disposed || compositions.ContainsKey(composition)) return;
                compositions.Add(composition, observed);
            }
            // Never call into Compose or an owning dispatcher while holding Gate.
            var handle = composition.setObserver(observed);
            lock (Gate)
            {
                if (observed.Active)
                {
                    observed.Handle = handle;
                    return;
                }
            }
            handle.dispose();
        }

        public void onCompositionUnregistered(ObservableComposition composition)
        {
            CompositionObserverHandle? handle;
            lock (Gate)
            {
                if (!compositions.Remove(composition, out var observed)) return;
                handle = observed.Stop();
            }
            handle?.dispose();
        }

        internal void Schedule()
        {
            lock (Gate)
            {
                if (disposed || pending || compositions.Count == 0) return;
                pending = true;
            }
            var postingThread = Environment.CurrentManagedThreadId;
            bool posting = true;
            try
            {
                enqueue(() =>
                {
                    if (Environment.CurrentManagedThreadId == postingThread && posting)
                        throw new InvalidOperationException("The Compose dispatcher must enqueue refresh, not run it inline.");
                    Refresh();
                });
            }
            catch
            {
                lock (Gate) pending = false;
                throw;
            }
            finally { posting = false; }
        }

        private void Refresh()
        {
            KeyValuePair<RecomposeScope, ObservedComposition>[] targets;
            lock (Gate)
            {
                pending = false;
                if (disposed) return;
                targets = Scopes.Where(pair => ReferenceEquals(pair.Value.Host, this)).ToArray();
            }
            foreach (var (scope, owner) in targets)
            {
                lock (Gate)
                    if (!Scopes.TryGetValue(scope, out var current) || !ReferenceEquals(current, owner)) continue;
                try { scope.invalidate(); }
                catch (Exception e) { Console.Error.WriteLine($"watch: Compose invalidation failed: {e.Message}"); }
            }
        }

        public void Dispose()
        {
            CompositionObserverHandle? registration;
            CompositionObserverHandle[] handles;
            lock (Gate)
            {
                if (disposed) return;
                disposed = true;
                Hosts.Remove(recomposer);
                registration = subscription;
                subscription = null;
                handles = compositions.Values.Select(composition => composition.Stop())
                    .OfType<CompositionObserverHandle>().ToArray();
                compositions.Clear();
            }
            registration?.dispose();
            foreach (var handle in handles) handle.dispose();
        }
    }

    private sealed class ObservedComposition(Registration host) : CompositionObserver
    {
        private readonly MutableIntState scopeRead = SnapshotIntStateKt.mutableIntStateOf(0);
        internal Registration Host { get; } = host;
        internal bool Active { get; private set; } = true;
        internal CompositionObserverHandle? Handle { get; set; }

        public void onScopeEnter(RecomposeScope scope)
        {
            lock (Gate)
            {
                if (!Active) return;
                Scopes[scope] = this;
            }
            // The observer runs inside composition. A read keeps even a stateless
            // scope restartable without changing user state or invoking user code.
            // The value is never written; metadata updates invalidate live scopes.
            _ = scopeRead.intValue;
        }

        public void onScopeDisposed(RecomposeScope scope)
        {
            lock (Gate)
                if (Scopes.TryGetValue(scope, out var current) && ReferenceEquals(current, this)) Scopes.Remove(scope);
        }

        internal CompositionObserverHandle? Stop()
        {
            Active = false;
            foreach (var scope in Scopes.Where(pair => ReferenceEquals(pair.Value, this)).Select(pair => pair.Key).ToArray())
                Scopes.Remove(scope);
            var handle = Handle;
            Handle = null;
            return handle;
        }

        public void onBeginComposition(ObservableComposition composition) { }
        public void onEndComposition(ObservableComposition composition) { }
        public void onScopeExit(RecomposeScope scope) { }
        public void onScopeInvalidated(RecomposeScope scope, object? value) { }
        public void onReadInScope(RecomposeScope scope, object value) { }
    }
}
