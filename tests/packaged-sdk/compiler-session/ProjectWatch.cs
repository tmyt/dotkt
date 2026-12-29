using System.Diagnostics;

static partial class WatchApp
{
    public static async Task CheckProjects(string watch, string agent, string plan, string root)
    {
        var source = Path.Combine(root, "lib/Library.kt");
        var app = Path.Combine(root, "app/App.kt");
        var original = File.ReadAllText(source);
        var consumer = File.ReadAllText(app);
        var outputs = new[] { "lib/bin/Debug/net10.0/Library.dll", "lib/obj/Debug/net10.0/ref/Library.dll" }
            .Select(p => Path.Combine(root, p)).ToDictionary(p => p, FileState);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var temp = Directory.CreateTempSubdirectory("dotkt-watch-");
        var start = Dotnet(watch, plan, agent);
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
            Save(source, original.Replace("= 1\n", "= 2\n"));
            await Notice("applied generation=1 library=1");
            await Read("2/110/20");
            var changed = original.Replace("= 1\n", "= 3\n").Replace("+ 10", "+ 13");
            Save(source, changed);
            await Notice("applied generation=2 library=2");
            await Read("3/113/20");
            Save(source, changed.Replace("= 3\n", "= 4\n").Replace("= 20", "= 30"));
            await Notice("restart required");
            await Read("3/113/20");
            Save(source, original);
            await Notice("applied generation=3 library=3");
            await Read("1/110/20");
            Save(app, consumer.Replace("{ 100 }", "{ 200 }"));
            await Notice("applied generation=4 library=3");
            await Read("1/210/20");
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
            Save(app, consumer);
            temp.Delete(true);
        }
    }
}
