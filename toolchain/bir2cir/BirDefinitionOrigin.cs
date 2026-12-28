/// <summary>The producer-owned relationship between a BIR origin and an emitted CIR definition.</summary>
public enum BirDefinitionOriginKind
{
    Declaration,
    LocalFunction,
    ClosureInvoke,
    ClosureType,
    ClosureConstructor,
    ClosureField,
    GeneratedMethod,
    InlineRegion,
    ExecutableBody,
}

/// <summary>A node coordinate in one admitted BIR MessagePack buffer, measured from the first uncompressed root byte.</summary>
public sealed record BirInlineRegion(string InputName, long Offset);

/// <summary>An exact origin, valid only for the corresponding call to <see cref="Bir2Cir.Session.LowerWithOrigins"/>.</summary>
/// <param name="Definition">The actual CIR definition instance, joined by reference identity.</param>
/// <param name="Kind">The relationship established by the lowering producer.</param>
/// <param name="SourceId">An opaque input BIR identity, if this relationship has a single selected origin.</param>
/// <param name="CaptureIds">The producer-assigned storage identities of the closure, in capture order.</param>
/// <param name="GeneratedRole">The producer's generation role, when explicitly known.</param>
/// <param name="InlineRegion">An inline carrier whose spliced region actually reached this body.</param>
/// <param name="SourceKind">The input callable kind for a generated method or a body contribution.</param>
public sealed record BirDefinitionOrigin(object Definition, BirDefinitionOriginKind Kind, string SourceId,
    IReadOnlyList<string> CaptureIds, string GeneratedRole = null, BirInlineRegion InlineRegion = null,
    BirDefinitionOriginKind SourceKind = BirDefinitionOriginKind.Declaration);
