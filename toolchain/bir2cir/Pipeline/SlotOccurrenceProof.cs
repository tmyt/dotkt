#nullable enable
using DotKt.Bir;

namespace DotKt.Bir.Lowering;

// Unique per captured source binder row. A representation data structure
// cannot derive an origin from a variable index, spelling or type equality.
internal sealed class SlotBinderOrigin;

internal sealed record SlotDeclarationOrigin(
    string DeclarationId,
    SlotBinderOrigin[] OwnerFrame,
    SlotBinderOrigin[] MethodFrame)
{
    internal bool HasUnchangedSourceFrame(BirTypeParameter[] owner, BirTypeParameter[] method) =>
        KeepsPrefix(OwnerFrame, owner) && KeepsPrefix(MethodFrame, method);

    // A single occurrence depends only on the binders it actually mentions.
    // Moving a static member off a generic owner need not change its result.
    internal bool Preserves(TypeNode type, BirTypeParameter[] owner, BirTypeParameter[] method) =>
        PreservesResult(this, type, owner, method);

    internal static bool IsClosed(TypeNode type) => PreservesResult(null, type, [], []);

    internal static bool PreservesResult(SlotDeclarationOrigin? origin, TypeNode type, BirTypeParameter[] owner, BirTypeParameter[] method)
    {
        if (origin?.HasUnchangedSourceFrame(owner, method) == true) return true;
        bool same = true;
        TypedExecutableFrames.RewriteType(type, variable => {
            same &= origin != null && variable.Scope switch {
                "type" => Matches(origin.OwnerFrame, owner, variable.I),
                "method" => Matches(origin.MethodFrame, method, variable.I),
                _ => false,
            };
            return null;
        });
        return same;

        static bool Matches(SlotBinderOrigin[] source, BirTypeParameter[] physical, int index) =>
            (uint)index < (uint)source.Length && index < physical.Length &&
            ReferenceEquals(source[index], physical[index].SlotBinderOrigin);
    }

    private static bool KeepsPrefix(SlotBinderOrigin[] source, BirTypeParameter[] physical)
    {
        if (physical.Length < source.Length) return false;
        for (var i = 0; i < source.Length; i++)
            if (!ReferenceEquals(source[i], physical[i].SlotBinderOrigin)) return false;
        // Extra implementation variables may be appended without replacing
        // or shifting any source variable. Another source binder may not.
        for (var i = source.Length; i < physical.Length; i++)
            if (physical[i].SlotBinderOrigin is not null) return false;
        return true;
    }
}

internal sealed record SlotOccurrenceProof(SlotDeclarationOrigin Declaration, SlotSourceOccurrence Slot, bool LogicalResultOnly = false);
