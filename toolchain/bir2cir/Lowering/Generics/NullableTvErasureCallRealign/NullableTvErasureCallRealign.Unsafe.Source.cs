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
                if (index.ByOwner.ContainsKey(owner)) AdmitFields(type.Fields.OrEmpty(), index);
                else AdmitNewType(index, owner, () => CaptureRecipe(type));
            }
    }

    // A generated accessor on an existing host has only the old fallback
    // name/arity admission. Do not grow original exact-ID/property eligibility.
    internal static void CollectNewSyntheticMembers(BirFileDeclaration file, DeclIndex index)
    {
        CollectGeneratedMethods(file.Methods.OrEmpty(), index.TopLevel);
        foreach (var type in file.Types.OrEmpty())
            if (type.Name.OrDefault() is string owner)
            {
                if (!index.ByOwner.TryGetValue(owner, out var methods))
                    index.ByOwner[owner] = methods = new(StringComparer.Ordinal);
                CollectGeneratedMethods(type.Methods.OrEmpty(), methods);
            }
    }

    static void CollectGeneratedMethods(IEnumerable<BirFunctionDeclaration> methods, Dictionary<string, DeclSig> declarations)
    {
        foreach (var method in methods)
            if (method.Generated.OrDefault() && method.Name.OrDefault() is string name && ReadSig(method) is { } signature)
                AddUnambiguous(declarations, name + "|" + signature.Params.Length, signature);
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
