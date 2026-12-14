using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinHashStorageLowering
{
    const string ComparerAlias = "DotKt.Runtime.CompilerServices.NativeHashComparer";
    static readonly TypeNode ComparerParameter = new TypeNode.Tv("method", 0);
    static readonly TypeNode.Fn ReferenceComparerSlot = new(false, new TypeNode.Fqn(ComparerAlias, [ComparerParameter]), []);
    static TypeNode PhysicalComparer(ReferenceMetadataIndex refs, TypeNode key) =>
        refs.PlatformTypeNode("System.Collections.Generic.IEqualityComparer`1", [BirGraphValue.CopyType(key)]);

    internal static void RequestComparer(BirNewClr construction) => construction.KotlinHashStorageSignature = true;

    // The parameter completion will append to the already selected constructor.
    internal static TypeNode ComparerSlot(TypeNode.Fqn storage, ReferenceMetadataIndex refs) =>
        PhysicalComparer(refs, storage.Args[0]);

    // Close generated native signatures at their final value-representation
    // clock. Presence, not the marker's boolean value, requests completion.
    internal static void Complete(BirGraphValue root, ReferenceMetadataIndex refs)
    {
        void Walk(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return;
            node.VisitOwnChildSlots((_, role, slot) => {
                if (role != BirGenericFrameRole.FrozenSourceFact) Walk(slot.Value);
            });
            if (node is BirNewClr construction && construction.KotlinHashStorageSignature.IsPresent)
            {
                construction.KotlinHashStorageSignature = default;
                var key = ((TypeNode.Fqn)construction.Type.Value).Args[0];
                var comparer = new TypeNode.Fqn(ComparerAlias, [BirGraphValue.CopyType(key)]);
                var runtimeSlot = new TypeNode.Fn(false, PhysicalComparer(refs, ComparerParameter), []);
                var call = LocalRuntimeStaticCalls.KotlinGenericCall("DotKt.Runtime.CompilerServices.KotlinHashComparerKt",
                    "kotlinHashComparer", ReferenceComparerSlot, runtimeSlot, [BirGraphValue.CopyType(key)],
                    BirGraphValue.CopyType(comparer));
                construction.ArgTypes = construction.ArgTypes.Value.Append(comparer).ToArray();
                construction.Args = construction.Args.Value.Append<IBirExpression>(call).ToArray();
            }
        }
        Walk(root);
    }
}
