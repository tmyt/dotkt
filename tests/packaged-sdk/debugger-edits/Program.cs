using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Build;
using DotKt.Debugger;

var (plan, source) = (args[0], args[1]);
var original = File.ReadAllText(source).Replace("\r\n", "\n");
int subjectLine = Line("    val number = 100001");
int stepLine = Line("    if (worker) {");
int callerLine = Line("        val value = subject(false)");
int otherThreadLine = Line("        val marker = anchor()");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
var stop = deadline.Token;
try
{
    Policy();
    await Symbols();
    if (args is [_, _, var cli, var debugger, var traceFile, var threadPlan, var threadTrace])
    {
        await Live(cli, debugger, plan, traceFile, otherThread: false);
        File.WriteAllText(source, original);
        await Live(cli, debugger, threadPlan, threadTrace, otherThread: true);
    }
}
finally { File.WriteAllText(source, original); }

async Task Symbols()
{
    await using var compiler = new CompilerSession(plan);
    int revision = 0;
    using var first = await Compile();
    using var edits = new EditSession(first.AssemblyPath, first.Image, first.PdbPath!);
    using var second = await Compile(At(1));
    try
    {
        using var mismatched = new EditSession(first.AssemblyPath, first.Image, second.PdbPath!);
        throw new InvalidOperationException("Mismatched baseline PDB was accepted.");
    }
    catch (Exception e) when (e.Message.Contains("Portable PDB identity", StringComparison.Ordinal)) { }

    Require(edits.PrepareForDebugger(second.AssemblyPath, second.Image, first.PdbPath!) is RestartRequired,
        "mismatched edited PDB was accepted");
    var refused = Prepare(second, 1, Guid.Empty);
    edits.Complete(refused.Code, false);
    Require(edits.Generation == 0, "refusal advanced the generation");
    var applied = Prepare(second, 1, Guid.Empty);
    Require(applied.Code.EncId != refused.Code.EncId, "new proposal reused an EncId");
    edits.Complete(applied.Code, true);

    using var moved = await Compile(At(2).Replace("fun main(", "\nfun main(", StringComparison.Ordinal));
    Require(edits.PrepareForDebugger(moved.AssemblyPath, moved.Image, moved.PdbPath!) is RestartRequired layout &&
        layout.Reason.Contains("line updates"), "unchanged method line movement was accepted");
    using var structural = await Compile(At(2).Replace("val number = 100003", "val number = anchor()", StringComparison.Ordinal));
    Require(edits.PrepareForDebugger(structural.AssemblyPath, structural.Image, structural.PdbPath!) is RestartRequired,
        "an arbitrary body replacement was accepted");
    using var suspend = await Compile(At(1).Replace("200001", "200002", StringComparison.Ordinal));
    Require(edits.PrepareForDebugger(suspend.AssemblyPath, suspend.Image, suspend.PdbPath!) is RestartRequired,
        "a suspend method edit was accepted");
    using var closure = await Compile(At(1).Replace("300001", "300002", StringComparison.Ordinal));
    Require(edits.PrepareForDebugger(closure.AssemblyPath, closure.Image, closure.PdbPath!) is RestartRequired,
        "a captured lambda edit was accepted");
    Require(edits.Generation == 1, "a rejected edit advanced the source baseline");
    using var third = await Compile(At(2));
    var appliedAgain = Prepare(third, 2, applied.Code.EncId);
    Require(applied.Code.Methods.SequenceEqual(appliedAgain.Code.Methods), "successor changed the live method identity");
    edits.Complete(appliedAgain.Code, true);
    File.WriteAllText(source, original);
    Console.WriteLine("Debugger edit applicability and Portable PDB generations: PASS");

    DebuggerUpdate Prepare(CompilationArtifacts artifacts, int generation, Guid previous)
    {
        var result = edits.PrepareForDebugger(artifacts.AssemblyPath, artifacts.Image, artifacts.PdbPath!);
        Require(result is DebuggerUpdate d && d.Code.Generation == generation && d.BaseEncId == previous,
            $"expected matching debugger update, got {result}");
        var delta = (DebuggerUpdate)result;
        var method = (MethodDefinitionHandle)MetadataTokens.EntityHandle(delta.Code.Methods.Single());
        Require(MetadataTokens.GetRowNumber(method) != 1, "test requires a non-first MethodDef");
        using var pdb = MetadataReaderProvider.FromPortablePdbImage(delta.PortablePdb);
        var reader = pdb.GetMetadataReader();
        Require(reader.GetEditAndContinueMapEntries().Single() == method.ToDebugInformationHandle(), "PDB map did not name the live method");
        var relative = MetadataTokens.MethodDebugInformationHandle(1);
        Require(reader.GetMethodDebugInformation(relative).GetSequencePoints().First(p => !p.IsHidden).StartLine == subjectLine + generation,
            "sequence point did not move with the Kotlin source");
        Require(reader.GetLocalScopes(relative).SelectMany(s => reader.GetLocalScope(s).GetLocalVariables())
            .Select(h => reader.GetString(reader.GetLocalVariable(h).Name)).Contains("number"), "delta lost the local scope");
        return delta;
    }

    async Task<CompilationArtifacts> Compile(string? text = null)
    {
        if (text != null) File.WriteAllText(source, text);
        var result = await compiler.CompileAsync(compiler.Capture(++revision), stop);
        return result.Artifacts ?? throw new InvalidOperationException($"{result.Status}: {string.Join('\n', result.Diagnostics)}");
    }
}

async Task Live(string cli, string debugger, string launchPlan, string traceFile, bool otherThread)
{
    var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardInput = true,
        RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in new[] { cli, "--trace-mi", launchPlan, debugger }) start.ArgumentList.Add(arg);
    if (otherThread) start.ArgumentList.Add("worker");
    using var child = Process.Start(start)!;
    var trace = child.StandardError.ReadToEndAsync(stop);
    try
    {
        await WaitFor("debugger ready");
        if (otherThread)
        {
            await Send($"break {source}:{otherThreadLine}");
            await WaitFor("^done,bkpt={number=\"1\"");
            await Send("continue");
            await WaitFor($"stopped breakpoint-hit {source}:{otherThreadLine}");
            File.WriteAllText(source, At(1));
            await Send("apply");
            await WaitFor(" is active.");
            await Send("continue");
            await WaitFor("worker:100001");
            await WaitFor("exited 0");
            await child.WaitForExitAsync(stop);
            var replay = await trace;
            Require(child.ExitCode == 0 && !replay.Contains("-apply-deltas ") &&
                replay.Split('\n').Count(l => l.StartsWith('>') && l.Contains("-stack-list-frames --thread ")) >= 2,
                "the debugger did not decline the worker frame before apply");
            Console.WriteLine("Real NetCoreDbg: edit active on another thread refused: PASS");
            return;
        }
        await Send($"break {source}:{callerLine}");
        await WaitFor("^done,bkpt={number=\"1\"");
        await Send($"break {source}:{subjectLine}");
        await WaitFor("^done,bkpt={number=\"2\"");
        await Send("continue");
        for (int generation = 0; generation <= 2; ++generation)
        {
            await WaitFor($"stopped breakpoint-hit {source}:{callerLine}");
            if (generation > 0)
            {
                await Send("apply");
                await WaitFor($"applied generation={generation}");
            }
            await Send("continue");
            await WaitFor($"stopped breakpoint-hit {source}:{subjectLine + generation}");
            if (generation < 2)
            {
                File.WriteAllText(source, At(generation + 1));
                await Send("apply");
                await WaitFor(" is active.");
            }
            await Send("next");
            await WaitFor($"stopped end-stepping-range {source}:{stepLine + generation}");
            await Send("locals");
            await WaitFor($"name=\"number\",value=\"{100001 + generation}\"");
            await Send("continue");
            await WaitFor($"returned:17:{generation + 1}:{100001 + generation}");
        }
        await WaitFor($"stopped breakpoint-hit {source}:{callerLine}");
        await Send("continue");
        await WaitFor($"stopped breakpoint-hit {source}:{subjectLine + 2}");
        await Send("continue");
        await WaitFor("returned:17:4:100003");
        await WaitFor("exited 0");
        await child.WaitForExitAsync(stop);
        var transcript = await trace;
        Require(child.ExitCode == 0 && transcript.Split('\n').Count(l => l.StartsWith('>') && l.Contains("-apply-deltas ")) == 2,
            "wrong apply command count or exit code");
        for (int generation = 0; generation <= 2; ++generation)
            Require(transcript.Split('\n').Any(l => l.Contains("bkptno=\"2\"") && l.Contains($"line=\"{subjectLine + generation}\"") &&
                l.Contains($"method-version=\"{1 + generation}\"")), "breakpoint binding did not follow the method version");
        Console.WriteLine("Real NetCoreDbg: same Kotlin breakpoint, two inactive updates, active refusals, steps and locals: PASS");
    }
    finally
    {
        if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(); }
        if (trace.IsCompletedSuccessfully) File.WriteAllText(traceFile, trace.Result);
        else if (!stop.IsCancellationRequested) File.WriteAllText(traceFile, await trace);
    }

    async Task Send(string command)
    {
        Console.WriteLine($"> {command}");
        await child.StandardInput.WriteLineAsync(command.AsMemory(), stop);
        await child.StandardInput.FlushAsync(stop);
    }

    async Task WaitFor(string expected)
    {
        while (await child.StandardOutput.ReadLineAsync(stop) is { } line)
        {
            Console.WriteLine(line);
            if (line.Contains(expected, StringComparison.Ordinal)) return;
            if (line.StartsWith("edit refused:", StringComparison.Ordinal))
                throw new InvalidOperationException($"Waiting for {expected}: {line}");
        }
        throw new InvalidOperationException($"Debugger exited waiting for {expected}.");
    }
}

string At(int revision) => original.Replace("    val number = 100001", new string('\n', revision) + $"    val number = {100001 + revision}")
    .Replace("    return number\n\n\n", "    return number\n" + new string('\n', 2 - revision));

int Line(string line) => original.Split('\n').Select((text, index) => (text, index)).Single(p => p.text == line).index + 1;

static void Policy()
{
    const int first = 0x06000001, second = 0x06000002;
    const string current = "NonLeafFrame,MethodUpToDate";
    var module = Guid.NewGuid();
    var live = new LiveImage(Guid.NewGuid(), module);
    var a = At(1, first, Guid.Empty);
    live.Commit(a);
    Reject(() => live.RequireNext(At(2, second, Guid.Empty)), "does not extend");
    var b = At(2, second, a.Code.EncId);
    live.Commit(b);
    var c = At(3, first, b.Code.EncId);
    live.RequireNext(c);
    live.RequireInactive(c.Code, [new(module, second, 3, 1, current)]);
    Reject(() => live.RequireInactive(c.Code, [new(module, first, 1, 1, current)]), "is active");
    Reject(() => live.RequireInactive(c.Code, [new(module, second, 2, 1, current)]), "unknown or outdated");
    var quoted = MiRecord.Parse("=message,text=\"fake,frame={method-token=0x06000001}\\n\"");
    Require(quoted?.Fields.String("text") == "fake,frame={method-token=0x06000001}\n", "MI quoted output was interpreted as frame data");
    Console.WriteLine("Debugger generation, activity and MI parsing policy: PASS");

    DebuggerUpdate At(int generation, int method, Guid previous) =>
        new(new(module, generation, Guid.NewGuid(), [method], [], [], []), previous, []);

    static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidOperationException e) when (e.Message.Contains(reason, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException($"Expected rejection: {reason}.");
    }
}

static void Require(bool test, string message)
{
    if (!test) throw new InvalidOperationException(message);
}
