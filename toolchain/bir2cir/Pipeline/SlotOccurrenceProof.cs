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
