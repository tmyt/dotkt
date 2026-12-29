using System.Text;
using Microsoft.Build.Framework;

namespace DotKt.Build;

public sealed class WriteCompilerOptions : Microsoft.Build.Utilities.Task
{
    public string Options { get; set; } = "";
    [Required] public string OutputFile { get; set; } = "";
    [Output] public bool UsesResponseFile { get; set; }

    public override bool Execute()
    {
        try
        {
            var arguments = CompilerOptionWords.Parse(Options);
            // These launcher switches are handled before kotc expands its argfiles.
            // Leave them (and legacy shell expressions) on the ordinary command line.
            if (arguments == null || arguments.Any(arg => arg == "-no-stdlib" || arg.StartsWith("-Xdotkt-", StringComparison.Ordinal)))
                return true;
            var content = string.Join('\n', arguments.Select(arg => "\"" + arg + "\"")) + "\n";
            if (!File.Exists(OutputFile) || File.ReadAllText(OutputFile) != content)
                File.WriteAllText(OutputFile, content, new UTF8Encoding(false));
            UsesResponseFile = true;
            return true;
        }
        catch (Exception ex)
        {
            Log.LogErrorFromException(ex, showStackTrace: false);
            return false;
        }
    }
}

internal static class CompilerOptionWords
{
    // The general plan parser permits other compiler options. Only these
    // recognized scalars are known not to add a filesystem or plugin input.
    internal static bool HasOnlyClosedInputs(IReadOnlyList<string> arguments)
    {
        for (var i = 0; i < arguments.Count; i++)
        {
            var equals = arguments[i].IndexOf('=');
            var option = equals < 0 ? arguments[i] : arguments[i][..equals];
            if (option is not ("-module-name" or "-language-version" or "-api-version" or "-opt-in")) return false;
            if (equals < 0 && ++i >= arguments.Count) return false;
        }
        return true;
    }

    // The intersection of simple cmd.exe and POSIX arguments, not a shell parser.
    // In particular, don't expand variables, escapes, globbing or external @files.
    internal static IReadOnlyList<string>? Parse(string options)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        var quoted = false;
        var closedQuote = false;
        var active = false;
        foreach (var c in options)
        {
            if (c == '"')
            {
                if (closedQuote) return null;
                quoted = !quoted;
                closedQuote = !quoted;
                active = true;
            }
            else if (c is ' ' or '\t' && !quoted)
            {
                if (!active) continue;
                words.Add(word.ToString());
                word.Clear();
                closedQuote = false;
                active = false;
            }
            else if (!closedQuote && (char.IsLetterOrDigit(c) || "_-+.,/:=".Contains(c) || (quoted && c is ' ' or '\t')))
            {
                word.Append(c);
                active = true;
            }
            else return null;
        }
        if (quoted) return null;
        if (active) words.Add(word.ToString());
        return words;
    }

    internal static IReadOnlyList<string> ForPlan(string options)
    {
        var arguments = Parse(options)
            ?? throw new InvalidDataException("DotKtWriteCompilationPlan cannot export shell-dependent DotKtKotcOptions or external argument files. Use the normal build for those options.");
        for (int i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            var option = argument.Split('=', 2)[0];
            // The SDK already owns these files and frontend roles. Raw overrides
            // must not evade plan pinning, worker isolation, or output ownership.
            if (option is "-d" or "-classpath" or "-cp" or "-P" or "-Xplugin" or "-Xcompiler-plugin"
                or "-Xfriend-paths" or "-Xrefines-paths" or "-Xcommon-sources" or "-Xfragments"
                or "-Xfragment-sources" or "-Xfragment-refines" or "-Xstdlib-compilation"
                || option.StartsWith("-Xdotkt-", StringComparison.Ordinal))
                throw new InvalidDataException($"DotKtWriteCompilationPlan cannot export SDK-owned compiler option '{option}' from DotKtKotcOptions.");
            if (!argument.StartsWith('-'))
                throw new InvalidDataException("DotKtWriteCompilationPlan cannot export positional arguments in DotKtKotcOptions. Use KotlinCompile items for sources and option=value for compiler option values.");
            if (argument is "-module-name" or "-language-version" or "-api-version" or "-opt-in")
            {
                if (++i >= arguments.Count || arguments[i].StartsWith('-'))
                    throw new InvalidDataException($"DotKtWriteCompilationPlan expected a value for compiler option '{option}'.");
            }
        }
        return arguments;
    }
}
