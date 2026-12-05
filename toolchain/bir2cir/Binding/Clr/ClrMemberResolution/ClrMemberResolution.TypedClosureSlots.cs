using DotKt.Bir;
using DotKt.Bir.Lowering;

static partial class ClrMemberResolution
{
    internal static bool MarkDelegateSlot(BirGraphValue construction, TypeNode slotType,
        ReferenceMetadataIndex refs, IReadOnlySet<string> localTypes, bool metadataBuild = false,
        bool sourceProjection = false)
    {
        var previous = construction switch {
            BirNewDelegate value => value.DotktDelegateSlot,
            BirNewClosure value => value.DotktDelegateSlot,
            BirNewBoundDelegate value => value.DotktDelegateSlot,
            BirBoundClrDelegate value => value.DotktDelegateSlot,
            BirClrStaticDelegate value => value.DotktDelegateSlot,
            _ => default,
        };
        if (construction is not (BirNewDelegate or BirNewClosure or BirNewBoundDelegate
            or BirBoundClrDelegate or BirClrStaticDelegate)) return false;
        // Explicit SAM syntax has the same Kotlin type as its storage. Keep
        // that source type until carrier projection chooses both shapes.
        // A parameter selected from CLR metadata already owns a physical slot.
        var slot = sourceProjection ? slotType as TypeNode.Fqn : DelegateFqnOfSlot(slotType, refs, localTypes, metadataBuild);
        if (slot == null) return previous.IsPresent;
        // Only a nominal delegate is a native callback contract. The CLR
        // Func used to store an ordinary Kotlin function is not publication.
        var sourceSlot = slotType;
        while (sourceSlot is TypeNode.Nullable or TypeNode.Oblivious)
            sourceSlot = sourceSlot is TypeNode.Nullable n ? n.Of : ((TypeNode.Oblivious)sourceSlot).Of;
        construction.SourceClrBoundary = sourceSlot is TypeNode.Fqn;
        switch (construction)
        {
            case BirNewDelegate value: value.DotktDelegateSlot = slot; break;
            case BirNewClosure value: value.DotktDelegateSlot = slot; break;
            case BirNewBoundDelegate value: value.DotktDelegateSlot = slot; break;
            case BirBoundClrDelegate value: value.DotktDelegateSlot = slot; break;
            case BirClrStaticDelegate value: value.DotktDelegateSlot = slot; break;
        }
        return true;
    }
}
