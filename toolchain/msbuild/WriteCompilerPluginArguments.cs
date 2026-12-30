using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Build.Framework;

namespace DotKt.Build;

public sealed class WriteCompilerPluginArguments : Microsoft.Build.Utilities.Task
{
    [Required] public string OutputFile { get; set; } = "";
    public ITaskItem[] Plugins { get; set; } = [];
    public ITaskItem[] Options { get; set; } = [];
    public string[] EditArguments { get; set; } = [];
    public string? EditArgumentsFile { get; set; }
    public string? EditOriginsPath { get; set; }
    [Output] public string Fingerprint { get; set; } = "";

    internal static string[] PluginPaths(ITaskItem[] plugins) =>
        plugins.Select(p => p.GetMetadata("FullPath")).Distinct(StringComparer.Ordinal).ToArray();

    public override bool Execute()
    {
        try
        {
            var args = new List<string>();
            var hashes = new List<string>();
            foreach (var path in PluginPaths(Plugins))
            {
                args.Add("-Xplugin=" + path);
                using var input = File.OpenRead(path);
                hashes.Add(Convert.ToHexString(SHA256.HashData(input)));
            }
            foreach (var option in Options)
            {
                args.Add("-P");
                args.Add($"plugin:{option.ItemSpec}={option.GetMetadata("Value")}");
            }
            // Option values are text, not MSBuild paths: an item transform would
            // normalize literal backslashes before Kotlin's argfile parser sees them.
            if (args.Count != 0) Write(OutputFile, args);
            if (!string.IsNullOrEmpty(EditArgumentsFile))
                Write(EditArgumentsFile, [.. EditArguments, "-Xdotkt-edit-origins=" + EditOriginsPath]);
            Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { args, hashes, EditArguments, EditOriginsPath })));
            return true;
        }
        catch (Exception ex)
        {
            Log.LogErrorFromException(ex, showStackTrace: false);
            return false;
        }
    }

    static void Write(string path, IEnumerable<string> arguments)
    {
        var content = string.Join("\n", arguments.Select(arg => "\"" + arg.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"")) + "\n";
        if (!File.Exists(path) || File.ReadAllText(path) != content)
            File.WriteAllText(path, content, new UTF8Encoding(false));
    }
}
