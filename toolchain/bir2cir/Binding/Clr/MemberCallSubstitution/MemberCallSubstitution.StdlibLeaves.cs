using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class MemberCallSubstitution
{
    // These are selected stdlib declarations, not rewrites of an ordinary
    // native API call. Carry the chosen framework MemberRefs to CIR.
    static BirGraphValue NewVectorLike(SourceCall call, IBirExpression[] arguments, ReferenceMetadataIndex refs)
    {
        if (arguments is not [var array, var length])
            throw new InvalidOperationException("bir2cir: malformed newVectorLike intrinsic application");
        var encoding = refs.RuntimeCapabilities.VectorLike();
        IBirExpression component = InstanceLeafCall(encoding.RuntimeType, CopyCallExpression(array).Value);
        if (encoding.ElementType != null)
            component = InstanceLeafCall(encoding.ElementType, component);
        var allocation = encoding.Allocate;
        return new BirNativeStatic {
            Type = LeafOwner(allocation), Method = allocation.Name,
            Args = new[] { component, CopyCallExpression(length).Value },
            MemberRef = BirMemberReference.FromPhysical(allocation),
            Ret = RetToken(call) is { } view ? CopyCallType(view) : default(OptionalField<TypeNode>),
            Sty = CopyCallType(call.Sty),
        };
    }

    static BirGraphValue DelegateSingleTarget(SourceCall call, bool instance, IBirExpression[] arguments, ReferenceMetadataIndex refs)
    {
        if (!instance || arguments.Length != 0 || call.Receiver.OrDefault() is not { } receiver)
            throw new InvalidOperationException("bir2cir: malformed delegateSingleTarget intrinsic application");
        var encoding = refs.RuntimeCapabilities.DelegateSingleTarget();
        var operation = InstanceLeafCall(encoding.Operation, CopyCallExpression(receiver).Value);
        if (!encoding.UsesInvocationList)
        {
            if (RetToken(call) is { } view) operation.Ret = CopyCallType(view);
            operation.Sty = CopyCallType(call.Sty);
            return operation;
        }
        return new BirBinaryOperation {
            Op = "==", Lhs = new BirArrayLength { Array = operation }, Rhs = new BirConstant {
                Type = new TypeNode.Fqn("System.Int32"), Value = new BirLiteral.IntegerLiteral(1),
            },
        };
    }

    static BirNativeInstance InstanceLeafCall(TargetRuntimeCapabilities.InstanceLeaf leaf, IBirExpression receiver) => new() {
        Type = LeafOwner(leaf.Reference), Method = leaf.Reference.Name,
        Recv = OptionalField<IBirExpression>.Of(receiver), Args = Array.Empty<IBirExpression>(),
        Dispatch = leaf.Dispatch, MemberRef = BirMemberReference.FromPhysical(leaf.Reference),
        Ret = CopyCallType(leaf.Reference.ReturnType),
    };

    static TypeNode.Fqn LeafOwner(MemberRefNode member)
        => (TypeNode.Fqn)member.DeclaringType with { Assembly = member.Assembly };
}
