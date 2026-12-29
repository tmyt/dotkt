using System.Collections.Immutable;
using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using DotKt.Watch;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

if (args is not [var agent, var work])
    throw new ArgumentException("Usage: WatchProbe <update agent DLL> <scratch directory>");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var stop = deadline.Token;
var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ProbeApp.cs"));

// Compile genuine EnC deltas, rather than fabricating runtime update payloads.
using (var closures = new Updates(Path.Combine(work, "closure"), source, OptimizationLevel.Debug))
{
    var change = closures.Edit(Guid.NewGuid(), "{ int x = 7; Func<int> read = () => x; return read(); }");
    using var metadata = MetadataReaderProvider.FromMetadataImage([.. change.Metadata!]);
    var reader = metadata.GetMetadataReader();
    var available = new HashSet<string> { "Baseline", "AddMethodToExistingType", "ChangeCustomAttributes" };
    var reason = RuntimeCapabilities.Rejection(reader, available);
    Require(reason?.Contains("NewTypeDefinition") == true && reason.Contains("AddInstanceFieldToExistingType"),
        "a new capture must require both a closure class and a field");
    available.UnionWith(["NewTypeDefinition", "AddInstanceFieldToExistingType"]);
    Require(RuntimeCapabilities.Rejection(reader, available) == null, "supported capture was rejected");
}

using (var debug = new Updates(Path.Combine(work, "debug"), source, OptimizationLevel.Debug))
using (var app = new Target(debug.Image, agent))
{
    var baseline = new Generation(app.Session, debug.Module, 0, Guid.Empty);
    Require(await app.Exchange(new(Command.Query, baseline), stop) == new Receipt(baseline, Status.Ready),
        "incorrect startup receipt");
    var first = debug.Edit(app.Session, 100002);
    var second = debug.Edit(app.Session, 100003);
    var third = debug.Edit(app.Session, 100004);
    Require((await app.Exchange(second, stop)).Status == Status.Rejected, "a skipped generation was accepted");
    var wrongReceipt = first with { Update = first.Update with { EncId = Guid.NewGuid() } };
    var rejected = await app.Exchange(wrongReceipt, stop);
    Require(rejected.Status == Status.Rejected && rejected.Current == baseline,
        "a valid delta with a different generation ID changed the receipt");
    Require((await app.Exchange(new(Command.Notify, first.Update), stop)).Status == Status.Rejected,
        "notification before Apply was accepted");
    Require((await app.State(stop)).Value == 100001, "a rejected command changed the running app");

    // Wait for the real app to execute updated code before discarding the
    // unread reply. This does not rely on when the OS drains a closing pipe.
    await app.LoseReply(first, state => state.Value == 100002, stop);
    var applied = new Receipt(first.Update, Status.Applied);
    Require(await app.Exchange(new(Command.Query, first.Update), stop) == applied, "lost Apply reply did not reconcile");
    Require(await app.Exchange(first, stop) == applied, "duplicate Apply did not return the saved receipt");
    Require((await app.Exchange(second, stop)).Status == Status.Rejected, "successor was accepted before Notify");
    Require((await app.State(stop)).Events.Length == 0, "Apply called notification handlers");

    var notify = new Request(Command.Notify, first.Update);
    await app.LoseReply(notify, state => state.Events.Length == 4, stop);
    var delivered = applied with { Notification = Notification.Delivered };
    Require(await app.Exchange(new(Command.Query, first.Update), stop) == delivered, "lost Notify reply did not reconcile");
    Require(await app.Exchange(notify, stop) == delivered && await app.Exchange(first, stop) == delivered,
        "duplicate Notify or Apply changed the receipt");
    await CheckState(app, stop, 100002);

    Require(await app.Exchange(second, stop) == new Receipt(second.Update, Status.Applied),
        "notification acknowledgement did not unlock the next Apply");
    notify = new(Command.Notify, second.Update);
    var failed = await app.Exchange(notify, stop);
    Require(failed is { Status: Status.Applied, Notification: Notification.Failed }
        && failed.Current == second.Update && failed.Diagnostic?.Contains("Probe ClearCache failed.") == true,
        "a handler failure changed or discarded the applied generation");
    Require(await app.Exchange(notify, stop) == failed, "a failed handler ran again");
    await CheckState(app, stop, 100002, 100003);

    Require(await app.Exchange(third, stop) == new Receipt(third.Update, Status.Applied),
        "a known notification failure poisoned a valid subsequent update");
    Require(await app.Exchange(new(Command.Notify, third.Update), stop) ==
        new Receipt(third.Update, Status.Applied, Notification.Delivered), "normal notification did not recover");
    Require((await app.Exchange(first, stop)).Status == Status.Rejected, "a stale Apply was not rejected");
    await CheckState(app, stop, 100002, 100003, 100004);
    app.Stop();
}

// The runtime supports Hot Reload but this optimized module is not editable.
// A valid delta reaches ApplyUpdate and is refused by the runtime itself.
using (var release = new Updates(Path.Combine(work, "release"), source, OptimizationLevel.Release))
using (var app = new Target(release.Image, agent))
{
    var baseline = new Generation(app.Session, release.Module, 0, Guid.Empty);
    Require(await app.Exchange(new(Command.Query, baseline), stop) == new Receipt(baseline, Status.Ready),
        "editable runtime is required for the Unknown test");
    var apply = release.Edit(app.Session, 100002);
    var unknown = await app.Exchange(apply, stop);
    Require(unknown.Status == Status.Unknown && unknown.Current == baseline && unknown.Diagnostic is { Length: > 0 },
        $"runtime refusal did not produce an Unknown receipt: {unknown}");
    Require(await app.Exchange(new(Command.Query, apply.Update), stop) == unknown
        && await app.Exchange(new(Command.Notify, apply.Update), stop) == unknown
        && await app.Exchange(apply, stop) == unknown, "Unknown did not stop updates for this process");
    await CheckStateCore(app, stop, [100001], expectNotification: false);
    app.Stop();
}

// The entire vector must pass preflight. If the runtime itself refuses
// the second member, acknowledge the applied prefix and freeze the session.
using (var lib = new Updates(Path.Combine(work, "lib"), source, OptimizationLevel.Debug, "ProbeLibrary"))
using (var exe = new Updates(Path.Combine(work, "exe"), source, OptimizationLevel.Release))
using (var app = new Target(exe.Image, agent))
{
    var entry = new Generation(app.Session, exe.Module, 0, Guid.Empty);
    var origin = entry with { Module = lib.Module };
    var bind = new Request(Command.Bind, entry, LibraryPath: Path.GetFullPath(lib.Image), Members: [new(Command.Query, origin)]);
    Require((await app.Exchange(bind, stop)).Status == Status.Ready, "could not bind dependency");
    var first = lib.Edit(app.Session, 100002);
    var second = exe.Edit(app.Session, 100003);
    var next = entry with { Number = 1, EncId = Guid.NewGuid() };
    var invalid = second with { Update = second.Update with { EncId = Guid.NewGuid() } };
    var rejected = await app.Exchange(new(Command.ApplyGraph, next, Members: [first, invalid]), stop);
    Require(rejected.Status == Status.Rejected && rejected.Members!.SequenceEqual([origin, entry]),
        "inconsistent consumer delta did not reject the entire batch");
    var batch = new Request(Command.ApplyGraph, next, Members: [first, second]);
    var partial = await app.Exchange(batch, stop);
    Require(partial.Status == Status.Unknown && partial.Members!.SequenceEqual([first.Update, entry]) &&
        partial.Diagnostic!.Contains("applied") && partial.Diagnostic.Contains("unknown"), $"lost partial result: {partial}");
    Require((await app.Exchange(batch, stop)).Status == Status.Unknown, "retried a partial update");
    app.Stop();
}

// A stalled notification can be retried only if a fresh receipt still
// shows it outstanding. Synchronize on the host closing the expired pipe.
{
    var update = new Generation(Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid());
    using var channel = new UpdateChannel(update.Session, timeoutMilliseconds: 2000);
    using var pipe = new NamedPipeServerStream(Protocol.Pipe(update.Session), PipeDirection.InOut,
        1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    var notify = new Request(Command.Notify, update);
    var result = channel.Exchange(notify, stop);
    await pipe.WaitForConnectionAsync(stop);
    var received = await Protocol.Receive<Request>(pipe, stop);
    Require(received.Command == Command.Notify && received.Update == update, $"wrong initial notification: {received} {notify}");
    Require(await pipe.ReadAsync(new byte[1], stop) == 0, "expired stream reused");
    pipe.Disconnect();
    await pipe.WaitForConnectionAsync(stop);
    received = await Protocol.Receive<Request>(pipe, stop);
    Require(received.Command == Command.Query && received.Update == update, "missing reconciliation");
    await Protocol.Send(pipe, new Receipt(update, Status.Applied), stop);
    received = await Protocol.Receive<Request>(pipe, stop);
    Require(received.Command == Command.Notify && received.Update == update, "pending notification abandoned");
    var delivered = new Receipt(update, Status.Applied, Notification.Delivered);
    await Protocol.Send(pipe, delivered, stop);
    Require(await result == delivered, "incorrect recovered receipt");
}

Console.WriteLine("watch protocol: receipts, reconnect, notification phases, failure recovery, and stop passed");

static Task CheckState(Target app, CancellationToken stop, params int[] values) =>
    CheckStateCore(app, stop, values, true);

static async Task CheckStateCore(Target app, CancellationToken stop, int[] values, bool expectNotification)
{
    var state = await app.State(stop);
    Require(state.Pid == app.Pid && state.Value == values[^1]
        && state.Events.Length == (expectNotification ? 4 * values.Length : 0),
        "wrong running process, body, or handler count");
    if (!expectNotification) return;
    for (var i = 0; i < values.Length; ++i)
    {
        var events = state.Events.AsSpan(i * 4, 4).ToArray();
        var suffix = $":{values[i]}:exact";
        Require(events[..2].Order().SequenceEqual(new[] { "clear-a" + suffix, "clear-b" + suffix })
            && events[2..].Order().SequenceEqual(new[] { "update-a" + suffix, "update-b" + suffix }),
            "handlers did not run once, in phase order, with the changed Type from the running module");
    }
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class Updates : IDisposable
{
    readonly string source;
    readonly OptimizationLevel optimization;
    readonly ModuleMetadata module;
    CSharpCompilation previous;
    EmitBaseline baseline;
    internal string Image { get; }
    internal Guid Module { get; }

    readonly string name;

    internal Updates(string directory, string source, OptimizationLevel optimization, string name = "ProbeApp")
    {
        this.name = name;
        this.source = source;
        this.optimization = optimization;
        Directory.CreateDirectory(directory);
        Image = Path.Combine(directory, name + ".dll");
        previous = Compile("=> 100001;");
        using var pe = new MemoryStream();
        using var pdb = new MemoryStream();
        Check(previous.Emit(pe, pdbStream: pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb)));
        var image = pe.ToArray();
        File.WriteAllBytes(Image, image);
        File.WriteAllBytes(Path.ChangeExtension(Image, ".pdb"), pdb.ToArray());
        File.Copy(Path.ChangeExtension(Assembly.GetExecutingAssembly().Location, ".runtimeconfig.json"),
            Path.ChangeExtension(Image, ".runtimeconfig.json"), overwrite: true);
        module = ModuleMetadata.CreateFromImage(image);
        var reader = module.GetMetadataReader();
        Module = reader.GetGuid(reader.GetModuleDefinition().Mvid);
        // The one edited method has neither locals nor compiler-generated
        // closures, so it needs no EnC debug slots.
        baseline = EmitBaseline.CreateInitialBaseline(previous, module, _ => default, _ => default, true);
    }

    static readonly ImmutableArray<MetadataReference> References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Where(path => Path.GetDirectoryName(path) == Path.GetDirectoryName(typeof(object).Assembly.Location))
        .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToImmutableArray();

    CSharpCompilation Compile(string body) => CSharpCompilation.Create(name,
        [CSharpSyntaxTree.ParseText(source.Replace("=> 100001;", body),
            encoding: Encoding.UTF8)],
        References, new CSharpCompilationOptions(OutputKind.ConsoleApplication, optimizationLevel: optimization));

    internal Request Edit(Guid session, int value) => Edit(session, FormattableString.Invariant($"=> {value};"));

    internal Request Edit(Guid session, string body)
    {
        var next = Compile(body);
        static ISymbol Method(CSharpCompilation compilation) => compilation.GetTypeByMetadataName("Subject")!.GetMembers("Value").Single();
        var edit = new SemanticEdit(SemanticEditKind.Update, Method(previous), Method(next), syntaxMap: null,
            runtimeRudeEdit: null, instrumentation: default);
        using var metadata = new MemoryStream();
        using var il = new MemoryStream();
        using var pdb = new MemoryStream();
        var delta = next.EmitDifference(baseline, [edit], _ => false, metadata, il, pdb);
        Check(delta);
        baseline = delta.Baseline!;
        previous = next;
        var bytes = metadata.ToArray();
        using var provider = MetadataReaderProvider.FromMetadataImage([.. bytes]);
        var reader = provider.GetMetadataReader();
        var info = reader.GetModuleDefinition();
        return new(Command.Apply, new(session, Module, info.Generation, reader.GetGuid(info.GenerationId)),
            bytes, il.ToArray(), delta.ChangedTypes.Select(type => MetadataTokens.GetToken(type)).ToArray());
    }

    static void Check(EmitResult result)
    {
        if (!result.Success) throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
    }

    public void Dispose() => module.Dispose();
}

sealed class Target : IDisposable
{
    readonly Process child;
    readonly UpdateChannel channel;
    internal Guid Session { get; } = Guid.NewGuid();
    internal int Pid => child.Id;

    internal Target(string image, string agent)
    {
        var start = new ProcessStartInfo("dotnet") {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
        };
        start.ArgumentList.Add(image);
        start.Environment["DOTNET_MODIFIABLE_ASSEMBLIES"] = "debug";
        start.Environment["DOTNET_STARTUP_HOOKS"] = Path.GetFullPath(agent);
        start.Environment[Protocol.SessionKey] = Session.ToString("N");
        child = Process.Start(start)!;
        channel = new(Session);
    }

    internal Task<Receipt> Exchange(Request request, CancellationToken stop) => channel.Exchange(request, stop);

    internal async Task LoseReply(Request request, Func<(int Pid, int Value, string[] Events), bool> applied, CancellationToken stop)
    {
        channel.Dispose();
        using var pipe = new NamedPipeClientStream(".", Protocol.Pipe(Session), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(stop);
        await Protocol.Send(pipe, request, stop);
        while (!applied(await State(stop))) await Task.Delay(10, stop);
    }

    internal async Task<(int Pid, int Value, string[] Events)> State(CancellationToken stop)
    {
        await child.StandardInput.WriteLineAsync("state".AsMemory(), stop);
        var line = await child.StandardOutput.ReadLineAsync(stop);
        if (line?.Split('|') is not [var pid, var value, var events])
            throw new InvalidOperationException($"Expected child state, got '{line}'.");
        return (int.Parse(pid), int.Parse(value), events.Split(',', StringSplitOptions.RemoveEmptyEntries));
    }

    internal void Stop()
    {
        child.StandardInput.Close();
        if (!child.WaitForExit(5000) || child.ExitCode != 0)
            throw new InvalidOperationException("The app did not exit normally on EOF.");
    }

    public void Dispose()
    {
        channel.Dispose();
        if (!child.HasExited)
        {
            child.Kill(entireProcessTree: true);
            child.WaitForExit(5000);
        }
        child.Dispose();
    }
}
