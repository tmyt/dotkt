using System.Globalization;
using System.Runtime.InteropServices;
using DotKt.Build;
using DotKt.Debugger;

bool trace = args is ["--trace-mi", ..];
if (trace) args = args[1..];
if (args is not [var planPath, var debuggerPath, ..] || planPath.StartsWith('-'))
{
    Console.Error.WriteLine("Usage: dotnet DotKt.Debugger.dll [--trace-mi] <DotKtWatchPrepare plan> <absolute NetCoreDbg path> [application arguments...]");
    return 2;
}
using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, signal) => { signal.Cancel = true; shutdown.Cancel(); };
using var terminate = OperatingSystem.IsWindows() ? null :
    PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal => { signal.Cancel = true; shutdown.Cancel(); });
try { return await Run(shutdown.Token); }
catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { return 0; }
catch (Exception error) { Console.Error.WriteLine($"debugger: {error.Message}"); return 1; }

async Task<int> Run(CancellationToken stop)
{
    var plan = Path.GetFullPath(planPath);
    var launch = Path.Combine(Path.GetDirectoryName(plan)!, "run");
    if (!Directory.Exists(launch)) throw new InvalidOperationException("Prepare a fresh private launch with DotKtWatchPrepare.");
    await using var compiler = new CompilerSession(plan, log: Console.Error.WriteLine);
    if (compiler.DebuggerEditUnsupportedReason is { } reason)
        throw new InvalidOperationException(reason);
    long revisionNumber = 0;
    var liveRevision = compiler.Capture(revisionNumber, includeSourceChecksums: true);
    using var first = compiler.OpenInitialGeneration(liveRevision, stop)
        ?? await Build(compiler, liveRevision, stop) ?? throw new InvalidOperationException("Cannot build the initial module.");
    string image = Path.Combine(launch, Path.GetFileName(first.AssemblyPath));
    if (!File.Exists(Path.ChangeExtension(image, ".deps.json")) || !File.Exists(Path.ChangeExtension(image, ".runtimeconfig.json")))
        throw new InvalidOperationException("The private launch is missing the SDK runtime manifests.");
    using var edits = new EditSession(first.AssemblyPath, first.Image, first.PdbPath!);
    File.Copy(first.AssemblyPath, image);
    File.Copy(first.PdbPath!, Path.ChangeExtension(image, ".pdb"));
    var sources = first.Image.Documents.Select(d => Path.GetFullPath(d.Path)).ToHashSet(StringComparer.Ordinal);
    var liveImage = new LiveImage(Guid.NewGuid(), edits.ModuleId);

    using var debugger = await NetCoreDbg.Start(debuggerPath, launch, compiler.DevelopmentStartupHook, trace, stop);
    await debugger.Command("-file-exec-and-symbols " + MiRecord.Quote(Environment.ProcessPath!), "done", stop);
    await debugger.Command("-exec-arguments " + string.Join(' ', args[2..].Prepend(image).Select(MiRecord.Quote)), "done", stop);
    await debugger.Command("-gdb-set enable-hot-reload 1", "done", stop);
    await debugger.Command("-gdb-set just-my-code 0", "done", stop);
    var current = await debugger.RunToStop("-exec-run", stop);
    if (current == null) return debugger.ExitCode;
    debugger.RequireStopped(current);
    var module = debugger.RequireModule(image, edits.ModuleId);
    compiler.StartPreparingReferences(stop);
    Console.WriteLine($"debugger ready session={liveImage.Session} module={liveImage.Module} generation=0");
    Console.WriteLine("Commands: break <absolute-source-path>:<line>, delete <breakpoint-id>, continue, next, step, stack, locals, apply, quit");

    // Console's synchronized TextReader can block inside ReadLineAsync.
    // Leave only the input worker blocked, not the session's cancellation path.
    while (await Task.Run(Console.ReadLine).WaitAsync(stop) is { } input)
    {
        var command = input.Trim();
        switch (command)
        {
            case "continue" or "next" or "step":
                if (!liveRevision.IsCurrent())
                    Console.WriteLine("source differs from the live generation; stop locations refer to its loaded symbols");
                current = await debugger.RunToStop("-exec-" + command, stop);
                if (current == null) return debugger.ExitCode;
                break;
            case "stack" or "locals":
                var reply = await debugger.Command(command == "stack" ? "-stack-list-frames --hot-reload" : "-stack-list-variables", "done", stop);
                Console.WriteLine(reply.Raw);
                break;
            case "apply":
                SourceRevision revision;
                try { revision = compiler.Capture(++revisionNumber, includeSourceChecksums: true); }
                catch (IOException error) { Console.WriteLine($"edit refused: {error.Message}"); break; }
                if (await Apply(debugger, current, module, image, compiler, edits, revision, liveImage, stop)) liveRevision = revision;
                break;
            case "quit":
                await debugger.Quit(stop);
                return 0;
            case "":
                break;
            default:
                if (command.StartsWith("delete ", StringComparison.Ordinal) &&
                    int.TryParse(command.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out int id) &&
                    debugger.Breakpoints.Any(bp => bp.Id == id))
                {
                    await debugger.DeleteBreakpoint(id, stop);
                    Console.WriteLine($"deleted breakpoint {id}");
                    break;
                }
                if (!command.StartsWith("break ", StringComparison.Ordinal))
                {
                    Console.WriteLine("unknown command");
                    break;
                }
                var location = command[6..];
                var separator = location.LastIndexOf(':');
                if (separator <= 0 || !sources.Contains(location[..separator]) || location.Any(char.IsControl) ||
                    !int.TryParse(location[(separator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < 1)
                {
                    Console.WriteLine("specify a compiler-selected absolute source path and positive line number");
                    break;
                }
                if (image.Contains('!') || location.Contains('!'))
                {
                    Console.WriteLine("NetCoreDbg module and source paths cannot contain '!'");
                    break;
                }
                debugger.RequireModule(image, liveImage.Module, module);
                var breakpoint = await debugger.AddBreakpoint(image, location[..separator], number, stop);
                Console.WriteLine(breakpoint.Raw);
                break;
        }
    }
    await debugger.Quit(stop);
    return 0;
}

static async Task<CompilationArtifacts?> Build(CompilerSession compiler, SourceRevision revision, CancellationToken stop)
{
    var result = await compiler.CompileAsync(revision, stop);
    foreach (var diagnostic in result.Diagnostics.Where(d => d.Severity is not ("INFORMATION" or "TRACE")))
        Console.Error.WriteLine($"{diagnostic.File}({diagnostic.Line},{diagnostic.Column}): {diagnostic.Severity} {diagnostic.Code}: {diagnostic.Message}");
    if (result.Artifacts == null) Console.WriteLine($"edit refused: {result.Status}");
    return result.Artifacts;
}

static async Task<bool> Apply(NetCoreDbg debugger, DebuggerStop paused, LoadedModule module, string image, CompilerSession compiler,
    EditSession edits, SourceRevision revision, LiveImage live, CancellationToken stop)
{
    using var candidate = await Build(compiler, revision, stop);
    if (candidate == null) return false;
    var result = edits.PrepareForDebugger(candidate.AssemblyPath, candidate.Image, candidate.PdbPath!, candidate.SourceChecksums);
    if (result is not DebuggerUpdate proposal)
    {
        Console.WriteLine(result is RestartRequired restart ? $"edit refused: {restart.Reason}" : "unchanged");
        return false;
    }
    var change = proposal.Code;
    string scratch = Directory.CreateTempSubdirectory("dotkt-debugger-delta-").FullName;
    bool sent = false, committed = false;
    try
    {
        live.RequireNext(proposal);
        NetCoreDbg.RequireSymbolCapabilities(proposal.RequiredSymbolCapabilities);
        debugger.RequireModule(image, live.Module, module);
        var frames = await debugger.Inspect(paused, stop);
        live.RequireInactive(proposal, frames);
        string md = Path.Combine(scratch, "metadata"), il = Path.Combine(scratch, "il"),
            pdb = Path.Combine(scratch, "pdb"), lines = Path.Combine(scratch, "lines");
        File.WriteAllBytes(md, change.Metadata.ToArray());
        File.WriteAllBytes(il, change.IL.ToArray());
        File.WriteAllBytes(pdb, proposal.PortablePdb.ToArray());
        WriteLineUpdates(lines, proposal.LineUpdates);
        if (!compiler.IsPlanCurrent(stop) || !revision.IsCurrent()) throw new InvalidOperationException("The plan or source changed before application.");
        debugger.RequireStopped(paused);
        debugger.RequireModule(image, live.Module, module);
        var bindings = edits.PlanBreakpointUpdates(proposal, debugger.Breakpoints);
        foreach (var binding in bindings) NetCoreDbg.RequireSymbolCapabilities(binding.RequiredSymbolCapabilities);
        var command = "-apply-deltas " + string.Join(' ', new[] { Path.GetFileName(image), md, il, pdb, lines }.Select(MiRecord.Quote));
        sent = true;
        await debugger.Command(command, "done", stop);
        // Reconfirm every affected request against the installed symbols,
        // including bindings that should stay at their original line.
        foreach (var binding in bindings)
        {
            debugger.RequireStopped(paused);
            debugger.RequireModule(image, live.Module, module);
            await debugger.UpdateBreakpoint(binding, stop);
        }
        debugger.RequireStopped(paused);
        debugger.RequireModule(image, live.Module, module);
        debugger.RequireBreakpointBindings(bindings);
        edits.Complete(change, applied: true);
        live.Commit(proposal);
        committed = true;
        Console.WriteLine($"applied generation={change.Generation} enc={change.EncId}");
        return true;
    }
    catch (Exception error) when (!stop.IsCancellationRequested && !committed)
    {
        if (sent)
            throw new InvalidOperationException("Code or symbols may have been applied without a complete receipt. This session cannot continue; restart before updating.", error);
        if (error is MiSynchronizationException) throw;
        Console.WriteLine($"edit refused: {error.Message}");
        return false;
    }
    finally
    {
        // Once the command leaves this process, even an error may follow a
        // successful runtime apply. Never acknowledge it as a rejection.
        if (!sent) edits.Complete(change, applied: false);
        Directory.Delete(scratch, recursive: true);
    }
}

static void WriteLineUpdates(string path, IEnumerable<DebuggerDocumentLines> updates)
{
    using var stream = File.Create(path);
    using var writer = new BinaryWriter(stream);
    var documents = updates.ToArray();
    writer.Write(checked((uint)documents.Length));
    foreach (var document in documents)
    {
        var name = System.Text.Encoding.UTF8.GetBytes(document.Document);
        writer.Write(checked((uint)name.Length));
        writer.Write(name);
        writer.Write(checked((uint)document.Lines.Length));
        foreach (var line in document.Lines)
        {
            writer.Write(checked((uint)(line.NewLine - 1)));
            writer.Write(checked((uint)(line.OldLine - 1)));
        }
    }
}

internal sealed class LiveImage(Guid session, Guid module)
{
    readonly Dictionary<int, int> versions = [];
    int generation;
    Guid encId;
    internal Guid Session { get; } = session;
    internal Guid Module { get; } = module;

    internal void RequireNext(DebuggerUpdate proposal)
    {
        var update = proposal.Code;
        if (update.ModuleId != Module || update.Generation != generation + 1 || proposal.BaseEncId != encId || update.EncId == Guid.Empty)
            throw new InvalidOperationException("The proposal does not extend the debugger's acknowledged generation.");
    }

    internal void RequireInactive(DebuggerUpdate proposal, ActiveFrame[] frames)
    {
        foreach (var frame in frames.Where(frame => frame.Module == Module))
        {
            if (proposal.RequiresInactive.Contains(frame.Method))
                throw new InvalidOperationException($"Edited method 0x{frame.Method:x8} is active.");
            if (frame.Version != versions.GetValueOrDefault(frame.Method, 1) || !frame.Flags.Split(',').Contains("MethodUpToDate"))
                throw new InvalidOperationException("The debugger has an unknown or outdated frame in the edited module.");
        }
    }

    internal void Commit(DebuggerUpdate proposal)
    {
        RequireNext(proposal);
        var update = proposal.Code;
        // CoreCLR assigns the module's EnC count to each method it updates;
        // a first edit to a different method can therefore skip versions.
        foreach (int method in update.Methods) versions[method] = update.Generation + 1;
        generation = update.Generation;
        encId = update.EncId;
    }
}
