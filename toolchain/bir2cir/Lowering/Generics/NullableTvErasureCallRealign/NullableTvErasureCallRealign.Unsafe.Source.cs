using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class NullableTvErasureCallRealign
{
    // The same canonical index survives the physical prefix. New holder types
    // are admitted additively; existing owner snapshots are never recaptured.
    internal static void CollectNewSyntheticTypes(BirFileDeclaration file, DeclIndex index)
    {
        index.AdvanceSourceAdmission();
        index.SourceApplicationOrder?.Add(InnerApplicationOrder.Capture(file));
        // Some storage is born on an already-known owner after source
        // capture. Admit its actual FieldDef without recapturing earlier facts.
        AdmitFields(file.Fields.OrEmpty(), index);
        foreach (var type in file.Types.OrEmpty())
            if (type.Name.OrDefault() is string owner)
            {
                if (index.Ctors.ContainsKey(owner)) AdmitFields(type.Fields.OrEmpty(), index);
                else AdmitNewType(index, owner, () => CaptureRecipe(type, index));
            }
    }

    // A generated accessor on an existing host can supply its own MethodDef
    // facts, but cannot replace an earlier declaration snapshot or claim a
    // published source declaration's identity.
    internal static void CollectNewSyntheticMembers(BirFileDeclaration file, DeclIndex index)
    {
        CollectGeneratedMethods(file.Methods.OrEmpty(), file.FileClass.OrDefault(), index);
        foreach (var type in file.Types.OrEmpty())
            if (type.Name.OrDefault() is string owner)
                CollectGeneratedMethods(type.Methods.OrEmpty(), owner, index);
    }

    static void CollectGeneratedMethods(IEnumerable<BirFunctionDeclaration> methods, string owner, DeclIndex index)
    {
        foreach (var method in methods)
            if (method.Generated.OrDefault() && method.Name.HasValue && ReadSig(method, index) is { } signature)
                index.AdmitMethod(RuntimeMethodDefinitions.IdentityOf(method), owner, signature, retainEarlierSnapshot: true);
    }

    internal static BirFileDeclaration ApplyAfterUnsafeAccessorSynthesis(BirFileDeclaration file, DeclIndex index,
        ValueTypeOracle isValue, ReferenceMetadataIndex references)
    {
        if (index.SourceApplicationOrder != null)
            throw new InvalidOperationException("Post-Unsafe nullable flow requires physical declaration applications");
        return ApplySourceUses(file, index, isValue, references);
    }

    // Both new-type and generated-member reads need this fact before it is
    // consumed. It is lowering provenance, not a final metadata carrier.
    internal static void ConsumeNullableErasureOwnership(BirFileDeclaration file)
    {
        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            if (node is BirFunctionDeclaration method) method.NullableErasureOwnershipKnown = default;
            node.VisitOwnChildSlots((_, role, slot) => {
                if (role != BirGenericFrameRole.FrozenSourceFact) Walk(slot.Value);
            });
        }
        Walk(file);
    }

}
