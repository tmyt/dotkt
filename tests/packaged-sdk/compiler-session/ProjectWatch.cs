using System.Diagnostics;

static partial class WatchApp
{
    public static async Task CheckProjects(string watch, string agent, string plan, string root)
    {
        var source = Path.Combine(root, "lib/Library.kt");
        var generated = Path.Combine(root, "lib/Generated.kt");
        var generatedText = File.ReadAllText(generated);
        var app = Path.Combine(root, "app/App.kt");
        var original = File.ReadAllText(source);
        var consumer = File.ReadAllText(app);
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(plan));
        var edge = manifest.RootElement.GetProperty("WatchProject");
        using var library = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(edge.GetProperty("LibraryPlan").GetString()!));
        var triggers = library.RootElement.GetProperty("WatchSources").EnumerateArray()
            .Select(item => Path.GetFullPath(item.GetString()!)).ToArray();
        Require(triggers.Contains(Path.GetFullPath(source)) && !triggers.Contains(Path.GetFullPath(generated)),
            "Library watch triggers do not honor the SDK's per-source Watch metadata.");
        Require(!library.RootElement.GetProperty("FrontendArguments").EnumerateArray()
            .Any(a => a.GetString() == "-Xdotkt-edit-graph-library"), "Standalone plan gained inline edit authority.");
        var outputs = new[] { "CompileSlot", "RuntimeSlot" }
            .Select(slot => edge.GetProperty(slot).GetString()!).Distinct().ToDictionary(p => p, FileState);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var temp = Directory.CreateTempSubdirectory("dotkt-watch-");
        var start = Dotnet(watch, plan, agent);
        start.Environment["DOTKT_WATCH_VERBOSE"] = "1"; // Check each module's committed generation.
        start.RedirectStandardInput = true;
        foreach (var key in new[] { "TMPDIR", "TMP", "TEMP" }) start.Environment[key] = temp.FullName;
        using var process = Process.Start(start)!;
        async Task<string> Notice(string expected)
        {
            while (await process.StandardError.ReadLineAsync(timeout.Token) is { } line)
            {
                Console.Error.WriteLine(line);
                if (line.Contains(expected, StringComparison.Ordinal)) return line;
                if (line.StartsWith("watch: ", StringComparison.Ordinal) && !line.Contains("notification="))
                    throw new InvalidOperationException($"Expected {expected}, got {line}");
            }
            throw new InvalidOperationException("Watch exited waiting for " + expected);
        }

        try
        {
            const string ready = "watch: ready pid=";
            var pid = (await Notice(ready))[ready.Length..];
            async Task Read(string value)
            {
                await process.StandardInput.WriteLineAsync("?");
                var actual = await process.StandardOutput.ReadLineAsync(timeout.Token);
                Require(actual == $"{pid}/{value}", $"Expected {pid}/{value}, got {actual}.");
            }

            await Read("1/110/20");
            Save(source, original.Replace("helper(): Int = 1", "helper(): Int = 2"));
            await Notice("applied generation=1 library=1 application=0");
            await Read("2/110/20");
            var changed = original.Replace("helper(): Int = 1", "helper(): Int = 3").Replace("+ 10", "+ 13");
            Save(source, changed);
            await Notice("applied generation=2 library=2 application=1");
            await Read("3/113/20");
            Save(source, changed.Replace("helper(): Int = 3", "helper(): Int = 4").Replace("= 20", "= 30"));
            await Notice("restart required");
            await Read("3/113/20");
            Save(source, original);
            await Notice("applied generation=3 library=3 application=2");
            await Read("1/110/20");
            Save(app, consumer.Replace("{ 100 }", "{ 200 }"));
            await Notice("applied generation=4 library=3 application=3");
            await Read("1/210/20");

            // An excluded library input still participates in a graph build. A failed
            // producer must not swallow the next edit in the uncompiled consumer.
            Save(generated, generatedText + "\nfun broken(");
            Save(app, consumer.Replace("{ 100 }", "{ 300 }"));
            await Notice("compilation failed");
            await Read("1/210/20");
            Save(app, consumer.Replace("{ 100 }", "{ 350 }"));
            await Notice("compilation failed");
            await Read("1/210/20");
            Save(generated, generatedText);
            Save(app, consumer.Replace("{ 100 }", "{ 400 }"));
            await Notice("applied generation=5 library=3 application=4");
            await Read("1/410/20");
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            Require(process.ExitCode == 0, "Project watch failed.");
            foreach (var file in outputs)
                Require(file.Value == FileState(file.Key), $"Watch mutated {file.Key}.");
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            Save(source, original);
            Save(generated, generatedText);
            Save(app, consumer);
            temp.Delete(true);
        }
    }
}
