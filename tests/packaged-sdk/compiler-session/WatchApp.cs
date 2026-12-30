using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using DotKt.Watch;

static partial class WatchApp
{
    static void CheckOutput(bool detailed)
    {
        using var log = new StringWriter();
        var output = new WatchOutput(log, detailed);
        output.Applied(1, [new("Panel.kt", 6, "scope", "reset reason")]);
        Require(log.ToString().Contains("UI state may reset at Panel.kt:6") &&
            log.ToString().Contains("reset reason") == detailed, "State recreation notice lost its location or verbosity.");
        foreach (var notification in new[] { Notification.NoHandlers, Notification.CacheCleared })
        {
            log.GetStringBuilder().Clear();
            output.Notified(new(default, Status.Applied, notification), adapter: false);
            Require((log.ToString().Length != 0) == detailed, "Unexpected handler warning without an adapter.");
            output.Notified(new(default, Status.Applied, notification), adapter: true);
            Require(log.ToString().Contains("UI may not refresh"), "An adapter missed a handler warning.");
        }
        output.Notified(new(default, Status.Applied, Notification.Failed, "handler error"), adapter: true);
        Require(log.ToString().Contains("Update notification failed. handler error"), "Lost notification failure.");
        try { output.Notified(new(default, Status.Applied), adapter: true); }
        catch (InvalidOperationException e) when (e.Message.Contains("notification status is unknown")) { return; }
        throw new Exception("An unknown notification result must stop updates.");
    }

    public static async Task Check(string project, string work)
    {
        CheckOutput(detailed: false);
        CheckOutput(detailed: true);
        Directory.CreateDirectory(work);
        var app = Path.GetDirectoryName(project)!;
        var source = Path.Combine(app, "App.kt");
        var generator = Path.Combine(app, "Generated.kt.in");
        var original = File.ReadAllText(source);
        var originalGenerator = File.ReadAllText(generator);
        var plan = Path.Combine(work, "watch.json");
        var run = Path.Combine(work, "run");
        var ordinary = Path.Combine(app, "bin", "Debug", "net10.0");
        var intermediate = Path.Combine(app, "obj", "Debug", "net10.0");
        var snapshots = Directory.GetFiles(ordinary, "*", SearchOption.AllDirectories)
            .Concat(new[] { "App.dll", "App.pdb", "refint/App.dll", "bir/.stamp", "dotkt-backend.stamp", "dotkt-bir-outputs.txt" }
                .Select(name => Path.Combine(intermediate, name)))
            .Where(File.Exists).ToDictionary(path => path, FileState);
        Require(snapshots.ContainsKey(Path.Combine(ordinary, "App.dll")), "Fixture has no ordinary SDK output.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var trace = new ConcurrentQueue<string>();
        // .NET's Unix named pipes use the temp directory as a domain socket path.
        // The checkout and integration scratch paths can exceed that path limit.
        var temp = Directory.CreateTempSubdirectory("dotkt-watch-");
        string Code(string label, int amount) => original.Replace("fun main() = println(greeting())", $$"""
            fun main(args: Array<String>) {
                check(args.size == 1 && args[0] == "watch argument with spaces")
                val content = System.IO.File.ReadAllText("WatchContent.txt").trim()
                while (System.Console.ReadLine() != null) {
                    println(System.Environment.ProcessId.toString() + "/" + greeting() + "/" + watchMarker() + "/" + watchAmount() + "/" + content)
                }
            }
            fun watchMarker(): String = "{{label}}"
            @Deprecated("Use the new amount")
            fun watchAmount(): Int = {{amount}}
            """, StringComparison.Ordinal);
        try
        {
            Save(source, Code("initial", 1));
            await Prepare(Path.Combine(work, "rejected-tfm", "plan.json"), "-p:TargetFramework=net8.0",
                "watch agent requires a .NET 10 app target");
            await Prepare(Path.Combine(work, "rejected-outdir", "plan.json"),
                "-p:OutDir=" + ordinary + Path.DirectorySeparatorChar, "cannot isolate");
            await Prepare(Path.Combine(work, "rejected-deps", "plan.json"),
                "-p:ProjectDepsFilePath=" + Path.Combine(ordinary, "App.deps.json"), "cannot isolate");
            Require(!File.Exists(Path.Combine(work, "rejected-outdir", "plan.json")) &&
                !File.Exists(Path.Combine(work, "rejected-deps", "plan.json")), "Global output overrides reached plan preparation.");
            await Prepare(Path.Combine(work, "rejected-content", "plan.json"),
                "-p:DotKtTestEscapedWatchContent=true", "outside the launch directory");
            Require(!File.Exists(Path.Combine(work, "rejected-content", "plan.json")), "Invalid content reached plan preparation.");
            Require(!File.Exists(Path.Combine(work, "rejected-content", "escaped.txt")), "Content escaped the launch directory.");
            var launch = await Prepare(plan);
            foreach (var name in new[] { "App.deps.json", "App.runtimeconfig.json", "Dependency.dll", "WatchContent.txt" })
                Require(File.Exists(Path.Combine(run, name)), "SDK did not prepare " + name);
            Require(new[] { "App.dll", "App", "App.exe" }.All(name => !File.Exists(Path.Combine(run, name))),
                "Launch preparation compiled the app or copied the ordinary apphost.");
            VerifyOrdinaryOutputs();

            // Exercise the IDE launch contract, using only the restored package.
            using var description = JsonDocument.Parse(launch);
            var items = description.RootElement.GetProperty("TargetResults").GetProperty("DotKtGetHotReloadLaunch").GetProperty("Items");
            Require(items.GetArrayLength() == 1, "Expected one IDE launch item.");
            var item = items[0];
            var launchPlan = item.GetProperty("Identity").GetString()!;
            var host = item.GetProperty("Host").GetString()!;
            var agent = item.GetProperty("UpdateAgent").GetString()!;
            Require(launchPlan == plan && File.Exists(launchPlan), "SDK returned the wrong IDE launch plan.");
            Require(File.Exists(host) && File.Exists(agent), "SDK did not return the packaged host and agent.");
            var start = Dotnet("exec", host, "--sdk", launchPlan, agent, "watch argument with spaces");
            start.Environment.Remove("DOTKT_WATCH_VERBOSE");
            start.WorkingDirectory = item.GetProperty("WorkingDirectory").GetString()!;
            start.RedirectStandardInput = true;
            foreach (var key in new[] { "TMPDIR", "TMP", "TEMP" }) start.Environment[key] = temp.FullName;
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Watch did not start.");
            var stdout = Channel.CreateUnbounded<string>();
            var stderr = Channel.CreateUnbounded<string>();
            var stdoutPump = Pump(process.StandardOutput, stdout.Writer, "app");
            var stderrPump = Pump(process.StandardError, stderr.Writer, "watch");
            Process[] children = [];
            async Task<string> Notice(string text)
            {
                await foreach (var line in stderr.Reader.ReadAllAsync(timeout.Token))
                    if (line.Contains(text, StringComparison.Ordinal)) return line;
                throw new InvalidOperationException("Watch exited waiting for " + text);
            }
            try
            {
                const string ready = "watch: ready pid=";
                var line = await Notice(ready);
                var pid = int.Parse(line[(line.IndexOf(ready, StringComparison.Ordinal) + ready.Length)..]);
                if (OperatingSystem.IsLinux() && Directory.Exists($"/proc/{process.Id}/task"))
                {
                    children = OwnedLinuxChildren(process.Id);
                    Require(children.Any(child => child.Id == pid) && children.Any(child => child.ProcessName == "java"),
                        "Expected an owned app and JVM once watch is ready.");
                }
                async Task Read(string value, int number)
                {
                    await process.StandardInput.WriteLineAsync("?");
                    await process.StandardInput.FlushAsync(timeout.Token);
                    string expected = $"{pid}/friend/generated/first/{value}/{number}/sdk-content";
                    string actual = await stdout.Reader.ReadAsync(timeout.Token);
                    Require(actual == expected, $"Expected '{expected}', received '{actual}'.");
                }
                await Read("initial", 1);
                var privatePath = Path.Combine(run, "App.dll");
                var launchedImage = FileState(privatePath);
                int since = trace.Count;
                Save(source, Code("superseded", 2));
                Save(source, Code("live", 1000));
                await Notice("DotKt: Kotlin changes applied.");
                Require(trace.Skip(since).Any(line => Regex.IsMatch(line, @"App\.kt\([1-9]\d*,[1-9]\d*\): WARNING")
                    && line.Contains("Use the new amount")),
                    "A source warning lost its location or message.");
                await Read("live", 1000);

                since = trace.Count;
                Save(source, Code("broken", 50) + "\nfun notDone(");
                await Notice("compilation failed");
                Require(trace.Skip(since).Any(line => Regex.IsMatch(line, @"App\.kt\([1-9]\d*,[1-9]\d*\): ERROR")),
                    "A broken save lost its source error or location.");
                await Read("live", 1000);
                Save(source, Code("mixed", 1001) + "\nfun added() = 33\n");
                await Notice("restart required");
                await Read("live", 1000);
                Save(source, Code("live", 1000));
                await Notice("watch: unchanged");
                await Read("live", 1000);
                Save(source, Code("回復", 2));
                await Notice("DotKt: Kotlin changes applied.");
                await Read("回復", 2);

                // A declared fixed input changed. The next save cannot update this session;
                // an existing app can still answer after the plan is invalidated.
                Save(generator, originalGenerator.Replace("/generated", "/different", StringComparison.Ordinal));
                Save(source, Code("stale-plan", 3));
                await Notice("updates stopped: PlanChanged");
                Require(!trace.Any(line => line.Contains("watch: applied generation=") || line.Contains("watch: notification=")
                    || line.Contains("TRACE: ")), "Normal watch output included internal update or compiler traces.");
                await Read("回復", 2);
                Require(FileState(privatePath) == launchedImage, "A live edit overwrote the launched image.");
                if (OperatingSystem.IsLinux())
                {
                    // Terminate only the host; the child still has open stdin.
                    using var signal = Process.Start("kill", $"-TERM {process.Id}")!;
                    await signal.WaitForExitAsync(timeout.Token);
                    Require(signal.ExitCode == 0, "Could not signal the watch host.");
                }
                else process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);
                Require(process.ExitCode == 0, $"Watch exited with status {process.ExitCode}.");
                Require(children.All(child => child.HasExited), "Watch left the app or compiler JVM running.");
                Require(!temp.EnumerateDirectories("dotkt-*").Any(), "Watch retained compiler artifacts or reference snapshots.");
                using var writableDependency = File.Open(Path.Combine(app, "../dependency/obj/Debug/net10.0/ref/Dependency.dll"),
                    FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                VerifyOrdinaryOutputs();
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
                await Task.WhenAll(stdoutPump, stderrPump);
                foreach (var child in children) child.Dispose();
            }
            Console.WriteLine("SDK watch: burst, failure, restart-required, undo, recovery, plan invalidation and clean exit: PASS");
        }
        finally
        {
            Save(source, original);
            Save(generator, originalGenerator);
            File.WriteAllLines(Path.Combine(work, "watch.log"), trace);
            temp.Delete(recursive: true);
        }

        void VerifyOrdinaryOutputs() => Require(snapshots.All(saved => FileState(saved.Key) == saved.Value),
            "Watch preparation or updates changed an ordinary SDK artifact.");

        async Task<string> Prepare(string path, string? property = null, string? expectedError = null)
        {
            var start = Dotnet("msbuild", project, "-t:DotKtGetHotReloadLaunch", "-getTargetResult:DotKtGetHotReloadLaunch",
                "-p:Configuration=Debug",
                "-p:TargetFramework=net10.0", "-p:DotKtCompilationPlanPath=" + path, "-v:q", "-nologo");
            start.WorkingDirectory = app;
            if (property != null) start.ArgumentList.Add(property);
            using var preparation = Process.Start(start) ?? throw new InvalidOperationException("MSBuild did not start.");
            try
            {
                var stdout = preparation.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderr = preparation.StandardError.ReadToEndAsync(timeout.Token);
                await preparation.WaitForExitAsync(timeout.Token);
                string output = await stdout + await stderr;
                trace.Enqueue(output);
                if (expectedError != null)
                    Require(preparation.ExitCode != 0 && output.Contains(expectedError, StringComparison.Ordinal), output);
                else Require(preparation.ExitCode == 0, output);
                return await stdout;
            }
            finally
            {
                if (!preparation.HasExited)
                {
                    preparation.Kill(entireProcessTree: true);
                    await preparation.WaitForExitAsync();
                }
            }
        }

        async Task Pump(StreamReader reader, ChannelWriter<string> writer, string label)
        {
            try
            {
                while (await reader.ReadLineAsync() is { } line)
                {
                    trace.Enqueue(label + ": " + line);
                    writer.TryWrite(line);
                }
            }
            finally { writer.TryComplete(); }
        }
    }

    static ProcessStartInfo Dotnet(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return start;
    }

    static (string Digest, DateTime Written) FileState(string path) =>
        (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), File.GetLastWriteTimeUtc(path));

    static Process[] OwnedLinuxChildren(int parent)
    {
        // Linux exposes each thread's children separately. Inspect only the
        // known watch process, never search for unrelated dotnet/JVM processes.
        var ids = new HashSet<int>();
        foreach (var thread in Directory.EnumerateDirectories($"/proc/{parent}/task"))
        {
            try
            {
                foreach (var value in File.ReadAllText(Path.Combine(thread, "children")).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    if (int.TryParse(value, out int id)) ids.Add(id);
            }
            catch (IOException) { /* The thread ended during enumeration. */ }
        }
        return ids.Select(Process.GetProcessById).ToArray();
    }

    static void Save(string path, string text)
    {
        var draft = path + ".save";
        File.WriteAllText(draft, text);
        File.Move(draft, path, overwrite: true);
    }

    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
