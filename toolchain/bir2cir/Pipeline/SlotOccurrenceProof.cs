#nullable enable
using DotKt.Bir;

namespace DotKt.Bir.Lowering;

// Unique per captured source binder row. A representation data structure
// cannot derive an origin from a variable index, spelling or type equality.
internal sealed class SlotBinderOrigin
{
    // Bounds, including T : Any, may be erased or replaced by CLR constraints.
    internal bool Unconstrained { get; init; }
}

internal sealed record SlotDeclarationOrigin(
    string DeclarationId,
    SlotBinderOrigin[] OwnerFrame,
    SlotBinderOrigin[] MethodFrame)
{
    // An occurrence needs only the binders it actually uses. Moving a static
    // out of a generic class changes !i, not !!i or a closed slot.
    internal bool Preserves(DeclarationIdentitySignature signature, BirTypeParameter[] owner, BirTypeParameter[] method) =>
        Preserves(signature.ReturnType, owner, method) && signature.Parameters.All(type => Preserves(type, owner, method));

    internal bool Preserves(TypeNode type, BirTypeParameter[] owner, BirTypeParameter[] method)
    {
        var preserved = true;
        BirGraphNameFields.VisitTypeNodes(type, node => {
            if (node is not TypeNode.Tv variable) return;
            var index = variable.I;
            preserved &= variable.Scope switch {
                "type" => Same(OwnerFrame, owner, index),
                "method" => Same(MethodFrame, method, index),
                _ => false,
            };
        });
        return preserved;

        static bool Same(SlotBinderOrigin[] source, BirTypeParameter[] physical, int index) =>
            (uint)index < source.Length && (uint)index < physical.Length &&
            ReferenceEquals(source[index], physical[index].SlotBinderOrigin);
    }
}

internal sealed record SlotOccurrenceProof(SlotDeclarationOrigin Declaration, SlotSourceOccurrence Slot, bool LogicalResultOnly = false);
