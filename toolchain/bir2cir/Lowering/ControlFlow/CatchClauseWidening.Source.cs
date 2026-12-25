using DotKt.Bir;
using DotKt.Bir.Lowering;

static partial class CatchClauseWidening
{
    static readonly string[] IndexOobNet = { "System.ArgumentOutOfRangeException", "System.IndexOutOfRangeException" };
    internal static void Apply(BirFileDeclaration root, ReferenceMetadataIndex refs) => WidenSource(root, refs);

    static void WidenSource(BirGraphValue node, ReferenceMetadataIndex refs)
    {
        if (node is IBirExecutablePayload) return;
        if (node is BirTry { Catches.HasValue: true } statement)
        {
            var widened = new List<BirCatch>();
            var changed = false;
            foreach (var clause in statement.Catches.Value)
                if (clause.ExcType.OrDefault() is TypeNode.Fqn exception
                    && ReferenceMetadataIndex.BareOwnerFqn(exception.Name) == "kotlin.IndexOutOfBoundsException")
                {
                    changed = true;
                    for (var index = 0; index < IndexOobNet.Length; index++)
                    {
                        var copy = (BirCatch)clause.DeepClone();
                        // A copied handler owns distinct bindings. Both alternatives
                        // can become live in the same state-machine frame.
                        InlineExpansion.PrefixLocalsJoint($"__catch{index}$", copy);
                        copy.ExcType = refs.PlatformTypeNode(IndexOobNet[index]);
                        widened.Add(copy);
                    }
                }
                else widened.Add(clause);
            if (changed) statement.Catches = widened.ToArray();
        }
        // Widen an outer clause before visiting its independent copies. Nested
        // catches therefore receive the same expansion without shared bodies.
        node.VisitChildren(child => WidenSource(child, refs));
    }
}
