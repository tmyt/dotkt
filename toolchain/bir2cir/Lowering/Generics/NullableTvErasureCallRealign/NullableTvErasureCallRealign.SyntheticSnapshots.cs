using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class NullableTvErasureCallRealign
{
    internal sealed class SyntheticTypesSnapshot
    {
        internal readonly SyntheticTypeRecipe[] Types;
        internal readonly InnerApplicationOrder.DeclarationFact[] InnerOrder;
        internal SyntheticTypesSnapshot(SyntheticTypeRecipe[] types, InnerApplicationOrder.DeclarationFact[] innerOrder)
        { Types = types; InnerOrder = innerOrder; }
    }

    internal sealed record ConstructorSnapshot(string Identity, TypeNode[] Parameters);
    internal sealed record SyntheticTypeRecipe(string Name, MethodSnapshot[] Methods,
        ConstructorSnapshot[] Constructors, KeyValuePair<FieldDefinitionIdentity, TypeNode>[] Fields);

    // Capture the exact pre-adaptation declaration clock, without touching the
    // continuing index or retaining any mutable declaration. Admission happens
    // at the original per-file point, not eagerly for all module files.
    internal static SyntheticTypesSnapshot CaptureNewSyntheticTypes(BirFileDeclaration file, DeclIndex index)
        => new(file.Types.OrEmpty().Where(type => type.Name.HasValue && !index.Ctors.ContainsKey(type.Name.Value))
                .Select(type => CaptureRecipe(type, index)).ToArray(),
            InnerApplicationOrder.Capture(file));

    internal static void ApplyNewSyntheticTypes(SyntheticTypesSnapshot snapshot, DeclIndex index)
    {
        index.AdvanceSourceAdmission();
        index.SourceApplicationOrder?.Add(snapshot.InnerOrder);
        foreach (var recipe in snapshot.Types) AdmitNewType(index, recipe.Name, () => CloneRecipe(recipe));
    }

    static SyntheticTypeRecipe CaptureRecipe(IBirTypeDeclaration type, DeclIndex index)
    {
        return new(type.Name.Value,
            type.Methods.OrEmpty().Select(method => ReadMethodSnapshot(method, index)).Where(method => method != null).ToArray(),
            type.Ctors.OrEmpty().Select(ctor => new ConstructorSnapshot(ctor.DeclarationId.OrDefault(),
                ReadParams(ctor.Params.OrEmpty(), preferCarrier: false, index))).ToArray(), CaptureFieldSlots(type.Fields.OrEmpty(), index).ToArray());
    }


    static SyntheticTypeRecipe CloneRecipe(SyntheticTypeRecipe recipe)
    {
        var methods = recipe.Methods.Select(method => {
            var sig = method.Signature;
            var copy = new DeclSig {
                Ret = BirGraphValue.CopyType(sig.Ret), Params = sig.Params.Select(BirGraphValue.CopyType).ToArray(),
                NullableErasureOwnershipKnown = sig.NullableErasureOwnershipKnown,
                ParamsRefused = sig.ParamsRefused?.ToArray(),
            };
            return method with { Signature = copy };
        }).ToArray();
        return new(recipe.Name, methods,
            recipe.Constructors.Select(ctor => ctor with {
                Parameters = ctor.Parameters?.Select(BirGraphValue.CopyType).ToArray(),
            }).ToArray(),
            recipe.Fields.Select(slot => new KeyValuePair<FieldDefinitionIdentity, TypeNode>(slot.Key, BirGraphValue.CopyType(slot.Value))).ToArray());
    }

    // Both current owning readers use this add-only transition. The factory
    // supplies independently owned facts: fresh captures need no second deep
    // copy, and saved recipes clone only when a new owner is actually admitted.
    static void AdmitNewType(DeclIndex index, string owner, Func<SyntheticTypeRecipe> read)
    {
        if (index.Ctors.ContainsKey(owner)) return;
        var recipe = read();
        index.RecordOwnerAdmission(owner);
        foreach (var method in recipe.Methods) AddMethodSnapshot(index, owner, method);
        index.Ctors[owner] = recipe.Constructors;
        foreach (var (identity, type) in recipe.Fields) index.AdmitField(identity, type);
    }
}
