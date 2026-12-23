using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class NullableTvErasureCallRealign
{
    // Capture the current post-override declarations. The index owns types and
    // scalar keys, never a declaration reference from the continuing graph.
    public static DeclIndex CollectDeclaredMemberRets(IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs = null)
    {
        var index = new DeclIndex { SourceApplicationOrder = new InnerApplicationOrder(roots, refs) };
        if (refs != null) index.IsByRefLike = refs.IsByRefLikeFqn;
        foreach (var file in roots)
        {
            var facade = file.FileClass.OrDefault();
            if (facade is { Length: > 0 })
            {
                index.FileClasses.Add(facade);
                AdmitFields(file.Fields.OrEmpty(), index);
            }
            foreach (var method in file.Methods.OrEmpty())
                if (ReadMethodSnapshot(method, index) is { } snapshot) AddMethodSnapshot(index, facade, snapshot);
            foreach (var type in file.Types.OrEmpty())
            {
                var name = type.Name.OrDefault();
                if (name == null) continue;
                AdmitNewType(index, name, () => CaptureRecipe(type, index));
            }
        }
        return index;
    }

    static MethodSnapshot ReadMethodSnapshot(BirFunctionDeclaration method, DeclIndex index)
    {
        if (!method.Name.HasValue || ReadSig(method, index) is not { } signature) return null;
        return new(method.DeclarationId.OrDefault(), signature, RuntimeMethodDefinitions.IdentityOf(method));
    }

    static DeclSig ReadSig(BirFunctionDeclaration method, DeclIndex index)
    {
        var signature = ReadSignature(method.Ret.OrDefault(), () => method.NullableGenericRet.OrDefault(),
            () => method.RetKotlinType.OrDefault(), method.NullableErasureOwnershipKnown.OrDefault(),
            preferCarrier => ReadParams(method.Params.OrEmpty(), preferCarrier, index));
        if (signature == null) return null;
        signature.Ret = index.CaptureSlot(signature.Ret);
        // ReadParams already owns its parameter-type snapshots.
        return signature;
    }

    static TypeNode[] ReadParams(BirParameter[] parameters, bool preferCarrier, DeclIndex index)
        => ReadParameterVector(parameters.Length, position => {
            var parameter = parameters[position];
            var type = ReadDeclaredSlot(parameter.Type.OrDefault(), () => parameter.NullableGeneric.OrDefault(), preferCarrier);
            return type == null ? null : index.CaptureSlot(type);
        });

    static IEnumerable<KeyValuePair<FieldDefinitionIdentity, TypeNode>> CaptureFieldSlots(IEnumerable<BirFieldDeclaration> fields,
        DeclIndex index)
    {
        foreach (var field in fields)
            if (field.LocalFieldDefinition is { } identity && field.Type.HasValue)
                yield return new(identity, index.CaptureSlot(field.Type.Value));
    }

    static void AdmitFields(IEnumerable<BirFieldDeclaration> fields, DeclIndex index)
    {
        foreach (var (identity, type) in CaptureFieldSlots(fields.Where(field => field.LocalFieldDefinition is { } id
                     && !index.FieldSlots.ContainsKey(id)), index))
            index.AdmitField(identity, type);
    }
}
