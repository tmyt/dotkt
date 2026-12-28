using DotKt.Bir;
using DotKt.Bir.Lowering;

sealed partial class ReferenceMetadataIndex
{
    internal sealed record SourceUnsafeAccessorMethod(string PhysicalMember, TypeNode[] Parameters, TypeNode Return,
        BirTypeParameter[] TypeParams, TypeNode NullableGenericReturn, bool MemberAccessible);

    // These are the selected metadata row's canonical declaration parameters,
    // not a projection of a compiler graph or a replacement reflection search.
    internal bool TryUnsafeAccessorSourceMethod(string id, TypeNode.Fqn owner, int arity, bool isStatic,
        out SourceUnsafeAccessorMethod declaration)
    {
        declaration = null;
        if (!TryUnsafeAccessorMethod(id, owner, arity, isStatic, out var selected)) return false;
        declaration = new(selected.PhysicalMember, selected.Parameters, selected.Return,
            selected.TypeParams, selected.NullableGenericReturn, selected.MemberAccessible);
        return true;
    }

}
