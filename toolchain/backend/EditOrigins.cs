using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace DotKt.Build;

/// <summary>One document in a particular compiler request. The structural digest is a
/// compiler decision, not a textual similarity test performed by the host.</summary>
public sealed record EditDocument(string Path, string Sha256, string SyntaxSha256, ImmutableArray<EditLiteral> Literals,
    string SurfaceSha256, ImmutableArray<EditBody> Bodies,
    ImmutableArray<EditChunk> Chunks, ImmutableArray<EditBlock> Blocks, ImmutableArray<EditStatement> Statements, ImmutableArray<EditValueOperand> Operands,
    EditOrderedRegions? OrderedRegions = null);
public sealed record EditBlock(string Path, string OwnerPath, int Begin, int End);
public sealed record EditChunk(string Syntax, EditCallHeader? Header, EditLeaf? Leaf = null);
/// <summary>One entire lambda statement, with evidence of whether the
/// selected implementation retained the original callable parameter layout.</summary>
public sealed record EditLeaf(string OwnerPath, bool Direct);
public sealed record EditCallHeader(string Shape, string OwnerPath, string ContentPath);
public sealed record EditValueOperand(string Path, string OwnerPath, string? LambdaPath, bool DirectLambda,
    string? Contract, string? CallPath, int Begin, int End, string? Read);
public sealed record EditOrderedRegions(string Surrounding, EditOrderedRegion[] Regions);
public sealed record EditOrderedRegion(string Owner, string Exact, EditOrderedMember[]? Members);
public sealed record EditOrderedMember(string Key, string Document, string Declaration);
public sealed record EditSourceSpan(int Line, int Column, int EndLine, int EndColumn);
public sealed record EditStatement(string Path, string OwnerPath, int Begin, int End,
    string? Call, string? Initializer, EditSourceSpan? Span = null);
public sealed record EditBody(string OwnerPath, string Sha256, int[]? GeneratedIntArguments = null, bool Independent = false)
{
    public EditBodySyntax? Syntax { get; init; }
    public bool ManagedState { get; init; }
    public int? BoundaryLine { get; init; }
}
public sealed record EditBodySyntax(int Begin, int End, EditReturnedValue? Value = null);
public sealed record EditReturnedValue(string Path, int Begin, int End, bool Explicit);
public sealed record EditLiteral(string Path, string Kind, string Value, string OwnerPath);

/// <summary>The source occurrence and generated role; does not include a compiler-local id or PE row.</summary>
public readonly record struct EditOccurrence(string Document, string Path, string Role,
    BirDefinitionOriginKind Kind, string? GeneratedRole = null);

/// <summary>A physical operand linked by the emitter to a definition in this image.</summary>
public readonly record struct EditDefinitionUse(int Body, int Definition, short OpCode, int Offset);

/// <summary>A linked capture field's Kotlin storage kind and CLR representation.</summary>
public readonly record struct EditCaptureStorage(string Kind, string Representation, bool Callable, string? Initializer);

/// <summary>Contract established by the host for edits that can change storage.</summary>
public enum StructuralEditPolicy { Unsupported, NoPlugins, Grouped }

/// <summary>Implementation definitions whose source occurrences are unambiguous in a single build.</summary>
public sealed partial record EditImage(Guid ModuleVersionId, ImmutableArray<EditDocument> Documents,
    ImmutableDictionary<EditOccurrence, int> Definitions,
    ImmutableDictionary<(string Document, string Path), EditOccurrence> BodyOwners)
{
    // All claimants are reported; only a single known implementation can
    // prove a body edit. A null entry records a materialization with no join.
    public ImmutableDictionary<(string Document, string Path), ImmutableArray<EditOccurrence?>> NonUniqueBodies { get; init; }
        = ImmutableDictionary<(string, string), ImmutableArray<EditOccurrence?>>.Empty;
    public StructuralEditPolicy StructuralEdits { get; init; }
    public bool HasUnprovedOrderedUses { get; init; }
    internal bool HasUnlinkedAdapters { get; init; }

    /// <summary>Adapter-owned replacement boundary, as an explicitly selected compiler literal.</summary>
    public ImmutableDictionary<(string Document, string Path), (int Method, int Offset)> StateBoundaries { get; init; }
        = ImmutableDictionary<(string, string), (int, int)>.Empty;

    /// <summary>Unambiguous source literal loads, in this implementation image only.</summary>
    public ImmutableDictionary<(string Document, string Path), (int Method, int Offset)> LiteralLoads { get; init; }
        = ImmutableDictionary<(string, string), (int, int)>.Empty;
    public ImmutableDictionary<(string Document, string Path), ImmutableArray<string>> Environments { get; init; }
        = ImmutableDictionary<(string, string), ImmutableArray<string>>.Empty;
    /// <summary>The selected enclosing callable of a closure in the actual post-plugin IR.</summary>
    public ImmutableDictionary<(string Document, string Path), string> Creators { get; init; }
        = ImmutableDictionary<(string, string), string>.Empty;
    public ImmutableArray<EditDefinitionUse> DefinitionUses { get; init; } = [];
    public ImmutableDictionary<int, EditCaptureStorage> CaptureStorage { get; init; }
        = ImmutableDictionary<int, EditCaptureStorage>.Empty;
    public ImmutableHashSet<int> SingletonFields { get; init; } = [];
    /// <summary>Direct non-suspending bodies identified by lowering and joined to their authored occurrence.</summary>
    public ImmutableHashSet<EditOccurrence> DirectSynchronousBodies { get; init; } = [];
}

// Private interchange with the matching kotc distribution. File digests bind the
// manifest to the exact buffers passed to lowering, not a later read of their paths.
internal sealed record KotcEditOrigins(int Version, KotcEditOrigins.Input[] BirFiles, EditDocument[] Documents,
    KotcEditOrigins.Edge[] Origins, bool HasUnprovedOrderedUses = false)
{
    internal sealed record Input(string Name, string Sha256);
    public Input[] SourceChecksums { get; init; } = [];
    internal sealed record Capture(string Kind, bool Callable, string? Initializer);
    internal sealed record Edge(string Document, string Path, string Role, string BirKind, string? BirId,
        string[]? Captures, string? BirFile, long? BirOffset, string[]? Environment, string? CreatorPath, Capture[]? Storage);

    internal static KotcEditOrigins Bind(string manifest, IReadOnlyList<BirBuffer> inputs)
    {
        using var stream = File.OpenRead(manifest);
        var batch = JsonSerializer.Deserialize<KotcEditOrigins>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Missing Kotlin edit origins.");
        if (batch.Version != 2) throw new InvalidDataException("Unexpected edit origin format.");
        var remaining = batch.BirFiles.ToDictionary(file => file.Name, file => file.Sha256, StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            if (!remaining.Remove(Path.GetFileName(input.Name), out var digest)
                || digest != Convert.ToHexStringLower(SHA256.HashData(input.Content.Span)))
                throw new InvalidDataException("Kotlin edit origins do not describe the supplied module.");
        }
        if (remaining.Count != 0) throw new InvalidDataException("Incomplete BIR module for edit origins.");
        return batch;
    }
}
