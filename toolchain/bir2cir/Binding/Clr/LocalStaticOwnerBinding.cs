using System.Collections.Generic;

// Put a Kotlin static member call onto the CLR owner axis.
//
// kotc reports a static member call in Kotlin vocabulary: `callStatic` naming the DECLARING TYPE in `ownerType`, with
// no `owner` at all. That is the whole frontend fact — `class C { companion { fun f() } }` resolves `C.f()` to a member
// of `C` that takes no receiver. Which CLR type physically hosts it is this layer's decision, and for a type declared
// in THIS compilation the answer is "that same type": the emitted TypeDef is the owner, so the declaring identity moves
// verbatim onto `owner`, the axis ilemit dispatches from.
//
// The discriminator is structural and local: this compilation declares a type of that name, and that declaration
// carries the static member the call selected — keyed by the declaration id the frontend stamped on the call, never by
// the member's name, so a namesake (an overload, a shadowing helper, an id-less call) is not mistaken for it. Nothing
// else qualifies — a reference-KLIB or .NET owner is bound by
// NetInteropBinding / MemberCallSubstitution off the reference universe, and both of those key on the ownerless axis.
// Moving the token (rather than copying it) keeps ONE owner axis on the node, so the later generic-owner closure has a
// single key to rewrite and cannot leave the two spellings disagreeing.
//
// Runs after native interop binding and before MemberCallSubstitution: the external binders have had first
// refusal, and the ownerless recognizers that follow must not see a call whose declaring type is already resolved.
static partial class LocalStaticOwnerBinding
{
    internal sealed class LocalStatics
    {
        public string PhysicalOwner;
        // Static member declaration id -> its physical static method, and whether it is a property accessor.
        public readonly Dictionary<string, (string Method, bool Accessor)> Declarations =
            new(System.StringComparer.Ordinal);
    }

    static void AddStatic(Dictionary<string, LocalStatics> index, string semanticOwner, string physicalOwner,
        string method, string declarationId, bool accessor)
    {
        if (!index.TryGetValue(semanticOwner, out var statics))
            index[semanticOwner] = statics = new LocalStatics { PhysicalOwner = physicalOwner };
        else if (statics.PhysicalOwner != physicalOwner)
            throw new System.InvalidOperationException($"multiple local static owners claim semantic type '{semanticOwner}'");
        if (declarationId == null) return;
        if (statics.Declarations.TryGetValue(declarationId, out var prior) && prior != (method, accessor))
            throw new System.InvalidOperationException(
                $"local static declaration '{declarationId}' has two physical methods: {prior.Method}, {method}");
        statics.Declarations[declarationId] = (method, accessor);
    }
}
