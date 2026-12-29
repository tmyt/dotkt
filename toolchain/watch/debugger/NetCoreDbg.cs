using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using DotKt.Build;

namespace DotKt.Debugger;

internal sealed record LoadedModule(Guid Id, string Path, ulong BaseAddress, bool HasSymbols);
internal sealed record ActiveFrame(Guid Module, int Method, int Version, uint IlOffset, string Flags);
internal sealed record DebuggerStop(long Number, MiRecord Record);
internal sealed class MiSynchronizationException(string message, Exception? cause = null) : IOException(message, cause);

internal sealed class NetCoreDbg : IDisposable
{
    // Only the adapter version with a verified command, frame and event
    // contract is admitted. This is not a general debugger MI adapter.
    internal const string RequiredVersion = "3.2.0-1092 (9744e1f)";
    const string VersionLine = "NET Core debugger 3.2.0-1 (9744e1f, Release)";
    readonly Process process;
    readonly List<LoadedModule> loaded = [];
    readonly Dictionary<int, DebuggerBreakpoint> breakpoints = [];
    readonly bool trace;
    int sequence;
    long stopSequence;
    bool ambiguousModuleEvents;
    DebuggerStop? stopped;
    MiRecord? deferredStop;
    bool synchronized = true;
    internal IReadOnlyCollection<DebuggerBreakpoint> Breakpoints => breakpoints.Values;
    internal int ExitCode { get; private set; }

    internal static async Task<NetCoreDbg> Start(string debugger, string directory, string? notificationHook, bool trace, CancellationToken stop)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64 || !Path.IsPathFullyQualified(debugger))
            throw new InvalidOperationException("Specify the full path to the supported Linux x64 NetCoreDbg executable.");
        var check = new ProcessStartInfo(debugger) { UseShellExecute = false, RedirectStandardOutput = true };
        check.ArgumentList.Add("--version");
        using var version = Process.Start(check)!;
        try
        {
            using var deadline = Deadline(stop);
            string tool = await version.StandardOutput.ReadToEndAsync(deadline.Token);
            await version.WaitForExitAsync(deadline.Token);
            if (version.ExitCode != 0 || tool.Split('\n')[0].TrimEnd('\r') != VersionLine)
                throw new InvalidOperationException($"Use the verified NetCoreDbg release {RequiredVersion}.");
        }
        finally { if (!version.HasExited) { version.Kill(entireProcessTree: true); version.WaitForExit(); } }

        var launch = new ProcessStartInfo(debugger)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = true, WorkingDirectory = directory,
        };
        launch.ArgumentList.Add("--interpreter=mi");
        launch.Environment["DOTNET_MODIFIABLE_ASSEMBLIES"] = "debug";
        // NetCoreDbg appends its own startup hook and invokes MetadataUpdateHandler
        // as part of -apply-deltas. Never start the watch update agent or inherit hooks.
        if (notificationHook == null)
            launch.Environment.Remove("DOTNET_STARTUP_HOOKS");
        else
        {
            if (!File.Exists(notificationHook) || notificationHook.Contains(Path.PathSeparator))
                throw new InvalidOperationException("The debugger requires a single, available development notification hook.");
            launch.Environment["DOTNET_STARTUP_HOOKS"] = notificationHook;
        }
        launch.Environment.Remove("DOTKT_WATCH_SESSION");
        return new(Process.Start(launch)!, trace);
    }

    internal NetCoreDbg(Process process, bool trace) { this.process = process; this.trace = trace; }

    internal async Task<DebuggerStop?> RunToStop(string command, CancellationToken stop)
    {
        stopped = null;
        deferredStop = null;
        await Command(command, "running", stop);
        while (true)
        {
            var evt = deferredStop ?? await Next(stop);
            deferredStop = null;
            if (evt is not { Kind: '*', Name: "stopped" }) continue;
            var reason = evt.Fields.String("reason");
            if (reason == "exited")
            {
                ExitCode = Int(evt.Fields.String("exit-code"));
                Console.WriteLine($"exited {ExitCode}");
                return null;
            }
            stopped = new(++stopSequence, evt);
            var frame = evt.Fields.Property("frame");
            Console.WriteLine($"stopped {reason} {frame?.Property("fullname")?.Text}:{frame?.Property("line")?.Text}");
            return stopped;
        }
    }

    internal void RequireStopped(DebuggerStop expected)
    {
        if (!ReferenceEquals(expected, stopped) || expected.Record.Fields.Property("stopped-threads")?.Text != "all" ||
            expected.Record.Fields.String("reason") is not ("breakpoint-hit" or "end-stepping-range" or "entry-point-hit"))
            throw new InvalidOperationException("An inspectable all-thread stop is required; stop at a managed breakpoint.");
    }

    internal LoadedModule RequireModule(string path, Guid mvid, LoadedModule? bound = null)
    {
        // NetCoreDbg addresses apply by basename. Exclude another loaded
        // instance with that basename, even if it also has the same MVID.
        var candidates = loaded.Where(m => Path.GetFileName(m.Path) == Path.GetFileName(path)).Take(2).ToArray();
        if (ambiguousModuleEvents || candidates.Length != 1 || candidates[0].Path != path || candidates[0].Id != mvid ||
            !candidates[0].HasSymbols || candidates[0].BaseAddress == 0 || (bound != null && !ReferenceEquals(bound, candidates[0])))
            throw new InvalidOperationException("The original implementation module and its symbols are not uniquely loaded.");
        var runtime = loaded.Where(m => Path.GetFileName(m.Path) == "System.Private.CoreLib.dll").Take(2).ToArray();
        if (runtime.Length != 1 || !File.Exists(runtime[0].Path) || FileVersionInfo.GetVersionInfo(runtime[0].Path).FileMajorPart != 10)
            throw new InvalidOperationException("A .NET 10 CoreCLR debuggee is required.");
        return candidates[0];
    }

    internal async Task<ActiveFrame[]> Inspect(DebuggerStop expected, CancellationToken stop)
    {
        RequireStopped(expected);
        int[] threads = await Threads(stop);
        var frames = new List<ActiveFrame>();
        foreach (var thread in threads)
        {
            var reply = await Command($"-stack-list-frames --thread {thread} --hot-reload", "done", stop);
            var stack = reply.Fields.List("stack");
            RequireStackSize(stack.Count, thread);
            for (int level = 0; level < stack.Count; ++level)
            {
                var (name, frame) = stack[level];
                var address = frame.Property("clr-addr");
                if (name != "frame" || Int(frame.String("level")) != level || address == null ||
                    !Guid.TryParse(address.String("module-id"), out var module) || module == Guid.Empty ||
                    !Hex(address.String("method-token"), out ulong method) || method > 0x06ffffff || method <= 0x06000000 ||
                    !int.TryParse(address.String("method-version"), NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version < 1 ||
                    !uint.TryParse(address.String("il-offset"), NumberStyles.None, CultureInfo.InvariantCulture, out uint offset) || offset > int.MaxValue)
                    throw new InvalidOperationException($"Unknown frame at thread {thread}, level {level}.");
                string flags = frame.String("active-statement-flags");
                if (!flags.Split(',').Contains(level == 0 ? "LeafFrame" : "NonLeafFrame"))
                    throw new InvalidOperationException($"Unknown active-statement flags at thread {thread}, level {level}.");
                frames.Add(new(module, checked((int)method), version, offset, flags));
            }
        }
        var rechecked = await Threads(stop);
        if (!threads.AsSpan().SequenceEqual(rechecked)) throw new InvalidOperationException("Threads changed while inspecting the stop.");
        RequireStopped(expected);
        return frames.ToArray();
    }

    internal static void RequireStackSize(int count, int thread)
    {
        // The pinned adapter's MaxFrameLevel is SHRT_MAX and MI does not
        // report totalFrames. A full reply cannot prove the walk fit.
        if (count == 0 || count >= short.MaxValue)
            throw new InvalidOperationException($"Empty or saturated stack for thread {thread}.");
    }

    async Task<int[]> Threads(CancellationToken stop)
    {
        var list = (await Command("-thread-info", "done", stop)).Fields.List("threads");
        if (list.Any(t => t.Value.String("state") != "stopped"))
            throw new InvalidOperationException("The debugger did not confirm that all threads have stopped.");
        var threads = list.Select(t => Int(t.Value.String("id"))).Order().ToArray();
        if (threads.Length == 0 || threads[0] <= 0 || threads.Distinct().Count() != threads.Length)
            throw new InvalidOperationException("The debugger did not report an inspectable thread set.");
        return threads;
    }

    internal async Task<MiRecord> AddBreakpoint(string modulePath, string document, int line, CancellationToken stop)
    {
        var reply = await Command("-break-insert -f " + MiRecord.Quote($"{modulePath}!{document}:{line}"), "done", stop);
        var entry = reply.Fields.Property("bkpt") ?? throw new FormatException("Missing debugger breakpoint.");
        int id = Int(entry.String("number"));
        breakpoints[id] = Resolved(new(id, document, line, null, null), entry);
        return reply;
    }

    internal async Task DeleteBreakpoint(int id, CancellationToken stop)
    {
        await Command($"-break-delete {id}", "done", stop);
        breakpoints.Remove(id);
    }

    internal static void RequireSymbolCapabilities(DebuggerSymbolCapabilities required)
    {
        if (required.HasFlag(DebuggerSymbolCapabilities.HideRetiredMethodLocations))
            throw new InvalidOperationException("NetCoreDbg cannot hide the source locations of a retired method.");
        if (required.HasFlag(DebuggerSymbolCapabilities.MoveConstructorSegments))
            throw new InvalidOperationException("NetCoreDbg cannot reliably move segmented constructor source locations.");
        if (required.HasFlag(DebuggerSymbolCapabilities.MoveSecondaryDocumentLocations))
            throw new InvalidOperationException("NetCoreDbg cannot move unchanged method locations in a secondary source document.");
        if (required.HasFlag(DebuggerSymbolCapabilities.ResolveDocumentScopedMethodRanges))
            throw new InvalidOperationException("NetCoreDbg cannot confirm this breakpoint against an overlapping multi-document method range.");
        if (required != DebuggerSymbolCapabilities.None)
            throw new InvalidOperationException("This proposal requires an unknown debugger symbol capability.");
    }

    internal async Task UpdateBreakpoint(DebuggerBreakpointUpdate update, CancellationToken stop)
    {
        var request = breakpoints[update.Id];
        var reply = await Command(FormattableString.Invariant($"-break-update-line {update.Id} {update.Line}"), "done", stop);
        var entry = reply.Fields.Property("bkpt") ?? throw new FormatException("Missing retargeted breakpoint.");
        if (Int(entry.String("number")) != update.Id)
            throw new FormatException("The debugger did not retain the breakpoint identity.");
        breakpoints[update.Id] = Resolved(request with { RequestedLine = update.Line }, entry);
    }

    internal void RequireBreakpointBindings(IEnumerable<DebuggerBreakpointUpdate> expected)
    {
        foreach (var update in expected)
            if (!breakpoints.TryGetValue(update.Id, out var binding) || binding.RequestedLine != update.Line ||
                binding.ResolvedDocument != update.Document || binding.ResolvedLine != update.Line)
                throw new InvalidOperationException($"The debugger did not confirm the binding of breakpoint {update.Id}.");
    }

    static DebuggerBreakpoint Resolved(DebuggerBreakpoint request, MiValue entry) => request with
    {
        ResolvedDocument = entry.Property("fullname")?.Text,
        ResolvedLine = entry.Property("line")?.Text is string line ? Int(line) : null,
    };

    internal async Task Quit(CancellationToken stop)
    {
        await Command("-gdb-exit", "exit", stop);
    }

    internal async Task<MiRecord> Command(string command, string expected, CancellationToken stop, TimeSpan? commandTimeout = null)
    {
        if (!synchronized) throw new MiSynchronizationException("The debugger session is no longer synchronized.");
        using var timeout = Deadline(stop, commandTimeout);
        int token = ++sequence;
        var text = token.ToString(CultureInfo.InvariantCulture) + command;
        MiRecord reply;
        try
        {
            if (trace) Console.Error.WriteLine($"> {text}");
            await process.StandardInput.WriteLineAsync(text.AsMemory(), timeout.Token);
            await process.StandardInput.FlushAsync(timeout.Token);
            while (true)
            {
                var record = await Next(timeout.Token);
                if (record is { Kind: '*' } && stopped != null)
                {
                    if (expected != "exit" || record.Name != "stopped" || record.Fields.String("reason") != "exited")
                        throw new InvalidOperationException("The debugger left the inspected stop.");
                    stopped = null;
                }
                if (record is { Kind: '*', Name: "stopped" } && expected == "running")
                {
                    if (deferredStop != null) throw new InvalidOperationException("Multiple stop events before resume acknowledgement.");
                    deferredStop = record;
                }
                if (record is not { Kind: '^' }) continue;
                if (record.Token != token) throw new InvalidOperationException("Unexpected debugger response token.");
                reply = record;
                break;
            }
        }
        catch (Exception e)
        {
            synchronized = false;
            if (stop.IsCancellationRequested) throw;
            throw new MiSynchronizationException(e is OperationCanceledException
                ? "NetCoreDbg command timed out; this session cannot continue."
                : $"Lost NetCoreDbg command synchronization: {e.Message}", e);
        }
        if (reply.Name != expected)
        {
            string message = $"NetCoreDbg did not confirm {command.Split(' ')[0]}: {reply.Raw}";
            if (reply.Name == "error") throw new InvalidOperationException(message);
            synchronized = false;
            throw new MiSynchronizationException(message);
        }
        return reply;
    }

    async Task<MiRecord?> Next(CancellationToken stop)
    {
        string? line = await process.StandardOutput.ReadLineAsync(stop);
        if (line == null) throw new IOException("NetCoreDbg exited without a response.");
        if (trace) Console.Error.WriteLine(line);
        var record = MiRecord.Parse(line);
        if (record is not { Kind: '=' }) return record;
        var fields = record.Fields;
        switch (record.Name)
        {
            case "library-loaded":
                if (!Guid.TryParse(fields.String("id"), out var id) || !Hex(fields.String("base-address"), out var address))
                    throw new FormatException("Unknown loaded module identity.");
                loaded.Add(new(id, fields.String("target-name"), address, fields.String("symbols-loaded") == "1"));
                break;
            case "library-unloaded":
                var old = loaded.Where(m => m.Path == fields.String("target-name") &&
                    m.Id == Guid.Parse(fields.String("id"))).Take(2).ToArray();
                if (old.Length != 1) ambiguousModuleEvents = true;
                else loaded.Remove(old[0]);
                break;
            case "message":
                Console.Write(fields.String("text"));
                break;
            case "breakpoint-modified":
                var entry = fields.Property("bkpt") ?? throw new FormatException("Missing debugger breakpoint.");
                int breakpoint = Int(entry.String("number"));
                if (breakpoints.TryGetValue(breakpoint, out var request))
                    breakpoints[breakpoint] = Resolved(request, entry);
                break;
        }
        return record;
    }

    static int Int(string value) => int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
    static bool Hex(string value, out ulong number) =>
        ulong.TryParse(value.StartsWith("0x", StringComparison.Ordinal) ? value.AsSpan(2) : default, NumberStyles.AllowHexSpecifier,
            CultureInfo.InvariantCulture, out number);

    static CancellationTokenSource Deadline(CancellationToken stop, TimeSpan? duration = null)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(stop);
        source.CancelAfter(duration ?? TimeSpan.FromSeconds(30));
        return source;
    }

    public void Dispose()
    {
        if (!process.HasExited)
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(3000)) process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }
        process.Dispose();
    }
}
