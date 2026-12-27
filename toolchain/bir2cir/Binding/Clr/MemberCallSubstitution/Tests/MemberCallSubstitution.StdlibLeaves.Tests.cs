using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class MemberCallSubstitution
{
    internal static void StdlibLeavesSourceSelfTest(ReferenceMetadataIndex refs, bool legacySurface)
    {
        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Selected stdlib leaves: " + message); }

        var arrayBinding = new BirLocalBinding();
        var lengthBinding = new BirLocalBinding();
        var vector = (BirNativeStatic)NewVectorLike(new SourceCall(new BirCallStatic()), [
            new BirLocal { Binding = arrayBinding }, new BirLocal { Binding = lengthBinding },
        ], refs);
        Require(vector.MemberRef.Value.Name.Value == (legacySurface ? "CreateInstance" : "CreateInstanceFromArrayType")
            && vector.Args.Value is [BirNativeInstance, BirLocal length] && length.Binding.Value == lengthBinding,
            "vector-like allocation lost its target method or length operand");
        var type = (BirNativeInstance)vector.Args.Value[0];
        if (legacySurface)
        {
            Require(type.MemberRef.Value.Name.Value == "GetElementType", "legacy vector allocator did not recover the actual element type");
            type = (BirNativeInstance)type.Recv.Value;
        }
        Require(type.MemberRef.Value.Name.Value == "GetType" && type.Recv.Value is BirLocal array && array.Binding.Value == arrayBinding,
            "vector allocator no longer derives the type from the supplied array");

        var delegateBinding = new BirLocalBinding();
        var result = DelegateSingleTarget(new SourceCall(new BirCallInstance {
            Recv = new BirLocal { Binding = delegateBinding },
        }), instance: true, [], refs);
        if (legacySurface)
        {
            Require(result is BirBinaryOperation {
                Op.Value: "==", Lhs.Value: BirArrayLength { Array.Value: BirNativeInstance operation },
                Rhs.Value: BirConstant { Value.Value: BirLiteral.IntegerLiteral { Value: 1 } },
            } && operation.MemberRef.Value.Name.Value == "GetInvocationList"
                && operation.Recv.Value is BirLocal entry && entry.Binding.Value == delegateBinding,
                "legacy delegate test did not count the original invocation list");
        }
        else
            Require(result is BirNativeInstance getter && getter.MemberRef.Value.Name.Value == "get_HasSingleTarget"
                && getter.Recv.Value is BirLocal entry && entry.Binding.Value == delegateBinding,
                "delegate test did not retain the selected target getter or receiver");
    }
}
