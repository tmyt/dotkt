using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using DotKt.Build;
using DotKt.Debugger;

var (plan, source) = (args[0], args[1]);
var original = File.ReadAllText(source).Replace("\r\n", "\n");
var inlineSource = Path.Combine(Path.GetDirectoryName(source)!, "Inline.kt");
var inlineOriginal = File.ReadAllText(inlineSource);
var witnessSource = Path.Combine(Path.GetDirectoryName(source)!, "Witness.kt");
var witnessOriginal = File.ReadAllText(witnessSource);
int subjectLine = Line("    val number = 100001");
int stepLine = Line("    if (worker) {");
int callerLine = Line("        val value = subject(false)");
int otherThreadLine = Line("        val marker = anchor()");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
var stop = deadline.Token;
try
{
    Policy();
    if (OperatingSystem.IsLinux()) await InterruptedExchange();
    await Symbols();
    if (args is [_, _, var cli, var debugger, var traceFile, var threadPlan, var threadTrace,
        var structuralPlan, var structuralTrace])
    {
        await Live(cli, debugger, plan, traceFile, otherThread: false);
        File.WriteAllText(source, original);
        await Live(cli, debugger, threadPlan, threadTrace, otherThread: true);
        File.WriteAllText(source, original);
        await Live(cli, debugger, structuralPlan, structuralTrace, otherThread: false, structural: true);
    }
}
finally
{
    File.WriteAllText(source, original);
    File.WriteAllText(inlineSource, inlineOriginal);
    File.WriteAllText(witnessSource, witnessOriginal);
}

async Task Symbols()
{
    await using var compiler = new CompilerSession(plan);
    int revision = 0;
    using var first = compiler.OpenInitialGeneration(compiler.Capture(revision, includeSourceChecksums: true), stop)
        ?? throw new Exception("Expected the SDK's Debug generation, without a second compile.");
    using (var inlineImage = new PEReader(File.OpenRead(first.AssemblyPath)))
    using (var pdb = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(first.PdbPath!)))
    {
        var metadata = inlineImage.GetMetadataReader();
        var symbols = pdb.GetMetadataReader();
        var method = metadata.MethodDefinitions.Single(handle =>
            metadata.StringComparer.Equals(metadata.GetMethodDefinition(handle).Name, "readSecondaryDocument"));
        var documents = symbols.GetMethodDebugInformation(method).GetSequencePoints().Where(point => !point.IsHidden)
            .Select(point => symbols.GetString(symbols.GetDocument(point.Document).Name)).Distinct().ToArray();
        Require(documents.SequenceEqual([witnessSource, inlineSource]), "fixture does not have an inline secondary document");
    }
    using var edits = new EditSession(first.AssemblyPath, first.Image, first.PdbPath!);
    string physicalText = "\ufeff" + At(1).Replace("\n", "\r\n", StringComparison.Ordinal);
    string witnessWithBom = "\ufeff" + witnessOriginal;
    File.WriteAllText(witnessSource, witnessWithBom);
    using var second = await Compile(physicalText);
    try
    {
        using var mismatched = new EditSession(first.AssemblyPath, first.Image, second.PdbPath!);
        throw new InvalidOperationException("Mismatched baseline PDB was accepted.");
    }
    catch (Exception e) when (e.Message.Contains("Portable PDB identity", StringComparison.Ordinal)) { }

    Require(edits.PrepareForDebugger(second.AssemblyPath, second.Image, first.PdbPath!, second.SourceChecksums) is RestartRequired,
        "mismatched edited PDB was accepted");
    var refused = Prepare(second, 1, Guid.Empty);
    using (var pe = new PEReader(File.OpenRead(first.AssemblyPath)))
    {
        var reader = pe.GetMetadataReader();
        var method = (MethodDefinitionHandle)MetadataTokens.EntityHandle(refused.Code.Methods.Single());
        Require(reader.GetMethodDefinition(method).GetCustomAttributes().Any(handle =>
        {
            var ctor = reader.GetCustomAttribute(handle).Constructor;
            if (ctor.Kind != HandleKind.MemberReference) return false;
            var parent = reader.GetMemberReference((MemberReferenceHandle)ctor).Parent;
            return parent.Kind == HandleKind.TypeReference &&
                reader.GetString(reader.GetTypeReference((TypeReferenceHandle)parent).Name) == "DebuggerNonUserCodeAttribute";
        }), "worker probe must really carry the CLR non-user-code attribute");
    }
    edits.Complete(refused.Code, false);
    Require(edits.Generation == 0, "refusal advanced the generation");
    var applied = Prepare(second, 1, Guid.Empty);
    Require(applied.Code.EncId != refused.Code.EncId, "new proposal reused an EncId");
    using (var delta = MetadataReaderProvider.FromPortablePdbImage(applied.PortablePdb))
    {
        var pdb = delta.GetMetadataReader();
        VerifyChecksum(source, physicalText);
        VerifyChecksum(witnessSource, witnessWithBom);

        void VerifyChecksum(string path, string contents)
        {
            var document = pdb.Documents.Select(pdb.GetDocument).Single(d => pdb.GetString(d.Name) == path);
            Require(pdb.GetGuid(document.HashAlgorithm) == Guid.Parse("8829d00f-11b8-4213-878b-770e8597ac16") &&
                pdb.GetBlobBytes(document.Hash).SequenceEqual(SHA256.HashData(Encoding.UTF8.GetBytes(contents))),
                $"PDB checksum did not describe the captured bytes of {path}.");
        }
    }
    edits.Complete(applied.Code, true);

    using var moved = await Compile(At(2).Replace("fun main(", "\nfun main(", StringComparison.Ordinal));
    var shifted = Prepare(moved, 2, applied.Code.EncId);
    var callerMove = shifted.LineUpdates.Single(document => document.Document == source).Lines
        .Last(line => line.OldLine <= callerLine);
    Require(callerMove.NewLine - callerMove.OldLine == 1,
        "untouched caller was not moved through the line-only plan");
    edits.Complete(shifted.Code, false);
    using var exception = await Compile(At(1).Replace("old-finally", "new-finally", StringComparison.Ordinal));
    Refused(exception, "exception region");
    using var suspend = await Compile(At(1).Replace("200001", "200002", StringComparison.Ordinal));
    Refused(suspend, "non-suspending", "declaration or closure structure", "unique implementation", "unique load");
    Require(edits.Generation == 1, "a rejected edit advanced the source baseline");
    using var third = await Compile(At(2));
    var appliedAgain = Prepare(third, 2, applied.Code.EncId);
    Require(applied.Code.Methods.SequenceEqual(appliedAgain.Code.Methods), "successor changed the live method identity");
    using (var delta = MetadataReaderProvider.FromPortablePdbImage(appliedAgain.PortablePdb))
    {
        var pdb = delta.GetMetadataReader();
        Require(!pdb.Documents.Select(pdb.GetDocument).Any(d => pdb.GetString(d.Name) == witnessSource),
            "A checksum already acknowledged by the debugger was emitted again.");
    }
    edits.Complete(appliedAgain.Code, true);

    const string originalStatement = "    val shiftedOutput = input + 1";
    using var replaced = await Compile(At(2).Replace(originalStatement,
        "    val introduced = input\n    val shiftedOutput = introduced + 1", StringComparison.Ordinal));
    var replacement = edits.PrepareForDebugger(replaced.AssemblyPath, replaced.Image, replaced.PdbPath!, replaced.SourceChecksums);
    Require(replacement is DebuggerUpdate, $"fixture did not replace the independent method body: {replacement}");
    int previousLocation = Line(originalStatement);
    try
    {
        edits.PlanBreakpointUpdates((DebuggerUpdate)replacement, [new(1, source, previousLocation, source, previousLocation)]);
        throw new Exception("An unproved positional statement inherited the previous breakpoint.");
    }
    catch (InvalidOperationException ex) when (ex.Message.Contains("Cannot preserve breakpoint", StringComparison.Ordinal)) { }
    edits.Complete(((DebuggerUpdate)replacement).Code, false);

    using var structural = new EditSession(first.AssemblyPath, first.Image, first.PdbPath!);
    using var expanded = await Compile(Expanded(1));
    var expandedUpdate = structural.PrepareForDebugger(expanded.AssemblyPath, expanded.Image, expanded.PdbPath!, expanded.SourceChecksums);
    Require(expandedUpdate is DebuggerUpdate, $"structural debugger proposal was refused: {expandedUpdate}");
    var generationOne = (DebuggerUpdate)expandedUpdate;
    using var image = new PEReader(File.OpenRead(first.AssemblyPath));
    var baseline = image.GetMetadataReader();
    int unchangedCount = baseline.MethodDefinitions.Count;
    foreach (var name in new[] { "batchLeft", "batchRight" })
        Require(baseline.MethodDefinitions.Any(handle => baseline.StringComparer.Equals(baseline.GetMethodDefinition(handle).Name, name) &&
            generationOne.Code.Methods.Contains(MetadataTokens.GetToken(handle))), $"batch omitted {name}");
    int callbackLine = LineIn(Expanded(1), "        val newAmount = 800001");
    int callback = MethodAt(generationOne, callbackLine);
    Require(MetadataTokens.GetRowNumber(MetadataTokens.EntityHandle(callback)) > unchangedCount,
        "the new callback PDB row did not name an appended live MethodDef");
    int retainedStatement = Line("    val preserved = state");
    var inReplacement = structural.PlanBreakpointUpdates(generationOne, [new(1, source, retainedStatement, source, retainedStatement)]);
    Require(inReplacement is [{ Id: 1 }] && inReplacement[0].Line == retainedStatement,
        "a positively paired statement lost its breakpoint within a replaced body");
    structural.Complete(generationOne.Code, true);
    using var editedCallback = await Compile(Expanded(2));
    var next = structural.PrepareForDebugger(editedCallback.AssemblyPath, editedCallback.Image, editedCallback.PdbPath!, editedCallback.SourceChecksums);
    Require(next is DebuggerUpdate, $"an edit to the added callback was refused: {next}");
    var generationTwo = (DebuggerUpdate)next;
    int movedCallbackLine = LineIn(Expanded(2), "        val newAmount = 800002");
    Require(generationTwo.Code.Methods.SequenceEqual([callback]) &&
        MethodAt(generationTwo, movedCallbackLine) == callback, "the next generation did not retain the live callback slot");
    var binding = structural.PlanBreakpointUpdates(generationTwo, [new(1, source, callbackLine + 1, source, callbackLine + 1)]);
    Require(binding is [{ Id: 1 }] && binding[0].Line == movedCallbackLine + 1,
        "retained callback breakpoint did not move to the corresponding statement");
    structural.Complete(generationTwo.Code, true);
    File.WriteAllText(source, original);
    File.WriteAllText(witnessSource, witnessOriginal);
    Console.WriteLine("Debugger edit applicability and Portable PDB generations: PASS");

    void Refused(CompilationArtifacts artifacts, params string[] reasons)
    {
        var result = edits.PrepareForDebugger(artifacts.AssemblyPath, artifacts.Image, artifacts.PdbPath!, artifacts.SourceChecksums);
        Require(result is RestartRequired failure && reasons.Any(reason => failure.Reason.Contains(reason, StringComparison.Ordinal)),
            $"expected an applicability refusal ({string.Join(", ", reasons)}), got {result}");
    }

    DebuggerUpdate Prepare(CompilationArtifacts artifacts, int generation, Guid previous)
    {
        var result = edits.PrepareForDebugger(artifacts.AssemblyPath, artifacts.Image, artifacts.PdbPath!, artifacts.SourceChecksums);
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
        var result = await compiler.CompileAsync(compiler.Capture(++revision, includeSourceChecksums: true), stop);
        return result.Artifacts ?? throw new InvalidOperationException($"{result.Status}: {string.Join('\n', result.Diagnostics)}");
    }

    static int MethodAt(DebuggerUpdate delta, int line)
    {
        using var pdb = MetadataReaderProvider.FromPortablePdbImage(delta.PortablePdb);
        var reader = pdb.GetMetadataReader();
        var map = reader.GetEditAndContinueMapEntries().Select(handle =>
            MetadataTokens.GetToken(((MethodDebugInformationHandle)handle).ToDefinitionHandle())).ToArray();
        Require(map.SequenceEqual(delta.Code.Methods), "PDB map did not identify the complete live code batch");
        int relative = Enumerable.Range(1, map.Length).Single(row =>
            reader.GetMethodDebugInformation(MetadataTokens.MethodDebugInformationHandle(row)).GetSequencePoints()
                .Any(point => !point.IsHidden && point.StartLine == line));
        Require(reader.GetLocalScopes(MetadataTokens.MethodDebugInformationHandle(relative))
            .SelectMany(scope => reader.GetLocalScope(scope).GetLocalVariables())
            .Any(local => reader.StringComparer.Equals(reader.GetLocalVariable(local).Name, "newAmount")),
            "the added method did not get its own locals");
        return map[relative - 1];
    }
}

async Task Live(string cli, string debugger, string launchPlan, string traceFile, bool otherThread, bool structural = false)
{
    var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardInput = true,
        RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in new[] { cli, "--trace-mi", launchPlan, debugger }) start.ArgumentList.Add(arg);
    if (otherThread) start.ArgumentList.Add("worker");
    if (structural) start.ArgumentList.Add("structural");
    using var child = Process.Start(start)!;
    var trace = child.StandardError.ReadToEndAsync(stop);
    try
    {
        await WaitFor("debugger ready");
        if (structural)
        {
            await Structural();
            return;
        }
        if (otherThread)
        {
            await Send($"break {source}:{otherThreadLine}");
            await WaitFor("^done,bkpt={number=\"1\"");
            await Send("continue");
            await WaitFor($"stopped breakpoint-hit {source}:{otherThreadLine}");
            File.WriteAllText(source, At(1).Replace("410001", "410004", StringComparison.Ordinal));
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
        if (generation == 1)
        {
            File.WriteAllText(source, At(1).Replace("private class DebugConstructor", "\nprivate class DebugConstructor", StringComparison.Ordinal));
            await Send("apply");
            await WaitFor("NetCoreDbg cannot reliably move segmented constructor source locations.");
            File.WriteAllText(source, At(1));
            try
            {
                File.WriteAllText(inlineSource, "\n" + inlineOriginal);
                await Send("apply");
                await WaitFor("NetCoreDbg cannot move unchanged method locations in a secondary source document.");
            }
            finally { File.WriteAllText(inlineSource, inlineOriginal); }
            int independent = LineIn(witnessOriginal, "    val independent = input + 1");
            await Send($"break {witnessSource}:{independent}");
            await WaitFor("^done,bkpt={number=\"3\"");
            try
            {
                File.WriteAllText(witnessSource, witnessOriginal + "\n// Move through the host's affected-document preflight.\n");
                await Send("apply");
                await WaitFor("NetCoreDbg cannot confirm this breakpoint against an overlapping multi-document method range.");
            }
            finally { File.WriteAllText(witnessSource, witnessOriginal); }
            await Send("delete 3");
            await WaitFor("deleted breakpoint 3");
        }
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
        await Send("quit");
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

    async Task Structural()
    {
        const string caller = "        val left = batchLeft()";
        const string witness = "    val shiftedOutput = input + 1";
        const string retained = "    board.add({ ++preserved[0] })";

        await Send($"break {source}:{Line(caller)}");
        await WaitFor("^done,bkpt={number=\"1\"");
        await Send($"break {source}:{Line(witness)}");
        await WaitFor("^done,bkpt={number=\"2\"");
        await Send("continue");
        await WaitFor($"stopped breakpoint-hit {source}:{Line(caller)}");
        var ambiguous = original.Replace(retained, retained + "\n" + retained, StringComparison.Ordinal);
        File.WriteAllText(source, ambiguous);
        await Send("apply");
        await WaitFor("edit refused: No unique correspondence for the declaration or closure structure");
        for (int generation = 1; generation <= 2; ++generation)
        {
            if (generation == 2)
            {
                File.WriteAllText(source, BatchLiterals(original));
                await Send("apply");
                await WaitFor("NetCoreDbg cannot hide the source locations of a retired method.");
            }
            string candidate = Expanded(generation);
            // A request on the first line of the nested function can bind
            // the enclosing call. Use the next unambiguous statement.
            int callbackLine = LineIn(candidate, "        val actual = newAmount");
            File.WriteAllText(source, candidate);
            await Send("apply");
            await WaitFor($"applied generation={generation}");
            if (generation == 1)
            {
                await Send($"break {source}:{callbackLine}");
                await WaitFor("^done,bkpt={number=\"3\"");
            }
            await Send("continue");
            await WaitFor($"stopped breakpoint-hit {source}:{callbackLine}");
            await Send("next");
            await WaitFor($"stopped end-stepping-range {source}:{callbackLine + 1}");
            await Send("locals");
            await WaitFor($"name=\"newAmount\",value=\"{800000 + generation}\"");
            await Send("continue");
            await WaitFor($"stopped breakpoint-hit {source}:{LineIn(candidate, witness)}");
            await Send("continue");
            var value = generation == 1 ? 800002 : 1600004;
            await WaitFor($"structural:{generation}:410002:420002:2:{value}");
            await WaitFor($"stopped breakpoint-hit {source}:{LineIn(candidate, caller)}");
        }
        await Send("quit");
        await child.WaitForExitAsync(stop);
        var transcript = await trace;
        Require(child.ExitCode == 0 &&
            transcript.Split('\n').Count(line => line.StartsWith('>') && line.Contains("-apply-deltas ")) == 2,
            "an ambiguous proposal reached MI, or a valid batch was not applied exactly once");
        var callbackStops = transcript.Split('\n').Where(line => line.Contains("bkptno=\"3\"")).ToArray();
        Require(callbackStops.Length == 2 && Token(callbackStops[0]) == Token(callbackStops[1]) &&
            callbackStops[0].Contains("method-version=\"2\"") && callbackStops[1].Contains("method-version=\"3\""),
            "the added callback did not keep the same live MethodDef in the next generation");
        Require(transcript.Split('\n').Count(line => line.Contains("bkptno=\"2\"") && line.Contains("method-version=\"1\"")) == 2,
            "the shifted witness was not retained without a code version change");
        Console.WriteLine("Real NetCoreDbg: multi-method delta, shifted untouched breakpoint and added callback edit: PASS");

        static string Token(string line)
        {
            const string prefix = "method-token=\"";
            int at = line.IndexOf(prefix, StringComparison.Ordinal);
            Require(at >= 0, "MI stop has no MethodDef token");
            return line[(at + prefix.Length)..].Split('"')[0];
        }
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
            if (line.StartsWith("edit refused:", StringComparison.Ordinal) ||
                line.StartsWith("applied generation=", StringComparison.Ordinal) ||
                expected.StartsWith("stopped ", StringComparison.Ordinal) && line.StartsWith("stopped ", StringComparison.Ordinal))
                throw new InvalidOperationException($"Waiting for {expected}: {line}");
        }
        throw new InvalidOperationException($"Debugger exited waiting for {expected}.");
    }
}

string At(int revision) => original.Replace("    val number = 100001", new string('\n', revision) + $"    val number = {100001 + revision}")
    .Replace("    return number\n\n\n", "    return number\n" + new string('\n', 2 - revision));

string Expanded(int generation)
{
    const string retained = "    board.add({ ++preserved[0] })";
    string gap = new string('\n', generation - 1);
    return BatchLiterals(original)
        .Replace(retained, retained + "\n    val addedState = state\n" + gap +
            $"    board.add({{\n        val newAmount = {800000 + generation}" +
            "\n        val actual = newAmount\n        addedState[0] += actual\n        addedState[0]\n    })", StringComparison.Ordinal);
}

static string BatchLiterals(string text) => text.Replace("410001", "410002", StringComparison.Ordinal)
    .Replace("420001", "420002", StringComparison.Ordinal);

int Line(string line) => LineIn(original, line);
static int LineIn(string source, string line) =>
    source.Split('\n').Select((text, index) => (text, index)).Single(p => p.text == line).index + 1;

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
    live.RequireInactive(c, [new(module, second, 3, 1, current)]);
    Reject(() => live.RequireInactive(c, [new(module, first, 1, 1, current)]), "is active");
    Reject(() => live.RequireInactive(c, [new(module, second, 2, 1, current)]), "unknown or outdated");
    Reject(() => NetCoreDbg.RequireStackSize(short.MaxValue, 1), "saturated");
    NetCoreDbg.RequireStackSize(short.MaxValue - 1, 1);
    var quoted = MiRecord.Parse("=message,text=\"fake,frame={method-token=0x06000001}\\n\"");
    Require(quoted?.Fields.String("text") == "fake,frame={method-token=0x06000001}\n", "MI quoted output was interpreted as frame data");
    Console.WriteLine("Debugger generation, activity and MI parsing policy: PASS");

    DebuggerUpdate At(int generation, int method, Guid previous) =>
        new(new(module, generation, Guid.NewGuid(), [method], [], [], []), previous, [], [], [method], DebuggerSymbolCapabilities.None);

    static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidOperationException e) when (e.Message.Contains(reason, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException($"Expected rejection: {reason}.");
    }
}

async Task InterruptedExchange()
{
    // A delayed token is not an edit refusal. Even a caller trying another
    // inspection cannot send a new command on the retired MI stream.
    var start = new ProcessStartInfo("/bin/sh")
    {
        UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
    };
    start.ArgumentList.Add("-c");
    start.ArgumentList.Add("IFS= read -r command; sleep 1; printf '1^done\\n'; IFS= read -r command && exit 9; exit 0");
    using var peer = Process.Start(start)!;
    using (var debugger = new NetCoreDbg(peer, trace: false))
    {
        await Lost(() => debugger.Command("-thread-info", "done", stop, TimeSpan.FromMilliseconds(100)), "timed out");
        await Lost(() => debugger.Command("-thread-info", "done", stop), "no longer synchronized");
        peer.StandardInput.Close();
        await peer.WaitForExitAsync(stop);
        Require(peer.ExitCode == 0, "an extra MI command was sent after timeout");
    }

    static async Task Lost(Func<Task<MiRecord>> action, string reason)
    {
        try { await action(); }
        catch (MiSynchronizationException e) when (e.Message.Contains(reason, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException($"Expected MI synchronization failure: {reason}.");
    }
}

static void Require(bool test, string message)
{
    if (!test) throw new InvalidOperationException(message);
}
