using System.Threading.Channels;

namespace DotKt.Watch;

internal sealed class SourceWatcher : IDisposable
{
    static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    readonly HashSet<string> paths;
    readonly List<FileSystemWatcher> watchers = [];
    readonly Channel<bool> changed = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropWrite,
    });
    volatile bool polling;

    internal SourceWatcher(IEnumerable<string> paths)
    {
        this.paths = paths.Select(Path.GetFullPath).ToHashSet(PathComparer);
        var setting = Environment.GetEnvironmentVariable("DOTNET_USE_POLLING_FILE_WATCHER");
        polling = setting == "1" || string.Equals(setting, "true", StringComparison.OrdinalIgnoreCase);
        if (polling) return;

        try
        {
            foreach (var directory in this.paths.Select(path => Path.GetDirectoryName(path)!).Distinct(PathComparer))
            {
                var watcher = new FileSystemWatcher(directory);
                watchers.Add(watcher);
                watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
                watcher.Changed += OnChange;
                watcher.Created += OnChange;
                watcher.Deleted += OnChange;
                watcher.Renamed += OnRename;
                watcher.Error += OnError;
                watcher.EnableRaisingEvents = true;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Leave native resources available to the app even if the watch
            // set exceeds the OS limit partway through registration.
            polling = true;
            CloseWatchers();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    void OnChange(object sender, FileSystemEventArgs e)
    {
        if (paths.Contains(e.FullPath)) changed.Writer.TryWrite(true);
    }

    void OnRename(object sender, RenamedEventArgs e)
    {
        if (paths.Contains(e.FullPath) || paths.Contains(e.OldFullPath)) changed.Writer.TryWrite(true);
    }

    void OnError(object sender, ErrorEventArgs e)
    {
        if (e.GetException() is not InternalBufferOverflowException) polling = true;
        changed.Writer.TryWrite(true);
    }

    internal async Task WaitForChange(Func<bool> stillCurrent, CancellationToken stop)
    {
        long? unavailableSince = null;
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            if (polling && watchers.Count != 0) CloseWatchers();
            try
            {
                if (!stillCurrent()) return;
                unavailableSince = null;
            }
            catch (IOException error)
            {
                // Keep the original baseline through a replace-on-save or temporary lock.
                var now = Environment.TickCount64;
                unavailableSince ??= now;
                var remaining = 2_000 - (now - unavailableSince.Value);
                if (remaining <= 0)
                    throw new IOException($"Watched source unavailable; prepare a new plan. {error.Message}", error);
                await Task.Delay((int)Math.Min(100, remaining), stop);
                continue;
            }

            // Keep one pending notification even if a save races this check or occurs while building.
            // Reconcile periodically for missed notifications, including writes through symlinks.
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
            wait.CancelAfter(polling ? 1_000 : 15_000);
            try { await changed.Reader.ReadAsync(wait.Token); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
        }
    }

    public void Dispose()
    {
        changed.Writer.TryComplete();
        CloseWatchers();
    }

    void CloseWatchers()
    {
        foreach (var watcher in watchers) watcher.Dispose();
        watchers.Clear();
    }
}
