using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace DotKt.Build;

/// <summary>A save of the files selected by one SDK inner build. A graph or source-set
/// change requires a new SDK plan. Unsaved editor buffers are not inputs.</summary>
public sealed class SourceRevision
{
    readonly record struct SourceIdentity(string LogicalDigest, string? ByteDigest, string? LinkTarget);
    readonly Dictionary<string, SourceIdentity> sources;
    readonly bool trackBytes;
    internal CompilerSession Owner { get; }
    public long Number { get; }

    internal SourceRevision(CompilerSession owner, long number, IReadOnlyList<string> paths, bool trackBytes)
    {
        Owner = owner;
        Number = number;
        this.trackBytes = trackBytes;
        sources = paths.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal)
            .ToDictionary(path => path, Read, StringComparer.Ordinal);
    }

    public bool IsCurrent()
    {
        try { return PathsCurrent(sources.Keys, sources); }
        catch (IOException) { return false; } // replace-on-save or an exclusive editor lock
    }

    // An unreadable source invalidates a candidate build, but is not itself a new save.
    internal bool WatchSourcesCurrent() => PathsCurrent(Owner.WatchSources, sources);

    // A producer failure can leave the dependent project without a compiler
    // session. Its watched files still trigger a retry of the whole graph.
    internal Func<bool> ObserveWith(IReadOnlyList<string> additionalPaths)
    {
        var extra = additionalPaths.Distinct(StringComparer.Ordinal).ToDictionary(path => path, Read);
        return () => WatchSourcesCurrent() && PathsCurrent(extra.Keys, extra);
    }

    bool PathsCurrent(IEnumerable<string> paths, Dictionary<string, SourceIdentity> baseline) =>
        paths.All(path => Read(path) == baseline[path]);

    internal bool SameFileInputs(SourceRevision other) =>
        trackBytes && other.trackBytes && sources.Count == other.sources.Count &&
        sources.All(file => other.sources.TryGetValue(file.Key, out var prior) && file.Value == prior);

    internal ImmutableArray<string> ChangedFiles(SourceRevision? previous) =>
        [.. sources.Where(file => previous == null ||
            !previous.sources.TryGetValue(file.Key, out var prior) || prior != file.Value).Select(file => file.Key)];

    // PSI reads normalized logical text. Checking the actual snapshot as well as
    // the files detects even a save and revert while the JVM was reading them.
    internal bool Matches(ImmutableArray<EditDocument> documents) =>
        documents.Length == sources.Count && documents.All(d =>
            sources.TryGetValue(Path.GetFullPath(d.Path), out var identity) && identity.LogicalDigest == d.Sha256);

    internal ImmutableDictionary<string, string> CaptureChecksums() =>
        sources.Where(file => file.Value.ByteDigest != null)
            .ToImmutableDictionary(file => file.Key, file => file.Value.ByteDigest!, StringComparer.Ordinal);

    SourceIdentity Read(string path)
    {
        if (!trackBytes) return new(LogicalDigest(File.ReadAllText(path)), null, null);
        var bytes = File.ReadAllBytes(path);
        using var reader = new StreamReader(new MemoryStream(bytes, writable: false), Encoding.UTF8);
        return new(LogicalDigest(reader.ReadToEnd()), Convert.ToHexString(SHA256.HashData(bytes)),
            File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName);
    }

    static string LogicalDigest(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n").Replace('\r', '\n'))));
}
