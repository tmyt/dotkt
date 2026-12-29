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
    Literal,
    DelegateAdapter,
    CompilerCarrierConstructor,
    SharedCell,
    ObjectSingleton,
    DirectSynchronousBody,
    // An escaped inline argument has a type identity, but no proven
    // closure family that would permit its storage to be replaced.
    MaterializedClosureType,
}

/// <summary>A node coordinate in one admitted BIR MessagePack buffer, measured from the first uncompressed root byte.</summary>
public sealed record BirInputRegion(string InputName, long Offset);

/// <summary>A local inline body consumed during lowering. The two declaration
/// identities belong to this admitted BIR module only; this is not a complete dependency graph.</summary>
public sealed record BirInlineBodyUse(string ProducerId, string ConsumerId);

/// <summary>An exact origin, valid only for the corresponding call to <see cref="Bir2Cir.Session.LowerWithOrigins"/>.</summary>
/// <param name="Definition">The actual CIR definition instance, joined by reference identity.</param>
/// <param name="Kind">The relationship established by the lowering producer.</param>
/// <param name="SourceId">An opaque input BIR identity, if this relationship has a single selected origin.</param>
/// <param name="CaptureIds">The producer-assigned storage identities of the closure, in capture order.</param>
/// <param name="GeneratedRole">The producer's generation role, when explicitly known.</param>
/// <param name="InputRegion">The source of a spliced body, materialized closure type, or literal.</param>
/// <param name="SourceKind">The input callable kind for a generated method or a body contribution.</param>
public sealed record BirDefinitionOrigin(object Definition, BirDefinitionOriginKind Kind, string SourceId,
    IReadOnlyList<string> CaptureIds, string GeneratedRole = null, BirInputRegion InputRegion = null,
    BirDefinitionOriginKind SourceKind = BirDefinitionOriginKind.Declaration);
