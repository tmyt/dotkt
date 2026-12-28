using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace DotKt.Build;

/// <summary>A save of the files selected by one SDK inner build. A graph or source-set
/// change requires a new SDK plan. Unsaved editor buffers are not inputs.</summary>
public sealed class SourceRevision
{
    readonly Dictionary<string, string> sources;
    internal CompilerSession Owner { get; }
    public long Number { get; }

    internal SourceRevision(CompilerSession owner, long number, IReadOnlyList<string> paths)
    {
        Owner = owner;
        Number = number;
        sources = paths.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal)
            .ToDictionary(path => path, Digest, StringComparer.Ordinal);
    }

    public bool IsCurrent()
    {
        try { return sources.All(file => Digest(file.Key) == file.Value); }
        catch (IOException) { return false; } // replace-on-save or an exclusive editor lock
    }

    // PSI reads normalized logical text. Checking the actual snapshot as well as
    // the files detects even a save and revert while the JVM was reading them.
    internal bool Matches(ImmutableArray<EditDocument> documents) =>
        documents.Length == sources.Count && documents.All(d =>
            sources.TryGetValue(Path.GetFullPath(d.Path), out var digest) && digest == d.Sha256);

    static string Digest(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(File.ReadAllText(path).Replace("\r\n", "\n").Replace('\r', '\n'))));
}
