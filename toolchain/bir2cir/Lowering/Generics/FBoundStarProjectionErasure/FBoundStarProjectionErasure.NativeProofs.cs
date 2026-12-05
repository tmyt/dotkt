using DotKt.Bir;

static partial class FBoundStarProjectionErasure
{
    internal sealed partial class NativeProofPlan
    {
        public bool ExactTypeArgument(TypeNode.Fqn owner, int index) => TypeRows(owner).ContainsKey(index);
        public bool ExactTypeArgument(string localOwner, int index) => ExactTypeArgument(new TypeNode.Fqn(localOwner), index);
    }
}
