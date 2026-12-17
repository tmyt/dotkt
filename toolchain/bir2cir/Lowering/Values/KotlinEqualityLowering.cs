using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Kotlin Any equality and hashing have one meaning regardless of the receiver's static
// type. Native CLR object calls and nonvirtual super calls retain their target.
static class KotlinEqualityLowering
{
    const string Owner = "DotKt.Runtime.CompilerServices.KotlinEqualityKt";
    static string EqualsMethod(bool nullSafe) => nullSafe ? "kotlinEquals" : "kotlinInstanceEquals";
    static readonly TypeNode Object = new TypeNode.Fqn("System.Object");
    static readonly TypeNode Bool = new TypeNode.Fqn("System.Boolean");
    static readonly TypeNode Int = new TypeNode.Fqn("System.Int32");
    static readonly TypeNode.Fqn Any = new("kotlin.Any");
    static readonly TypeNode.Fn EqualityReference = new(false, new TypeNode.Fqn("kotlin.Boolean"), [Any, Any]);
    static readonly TypeNode.Fn HashReference = new(false, new TypeNode.Fqn("kotlin.Int"), [Any]);

    internal static BirCallStatic Call(IBirExpression left, IBirExpression right, bool nullSafe) =>
        LocalRuntimeStaticCalls.KotlinCall(Owner, EqualsMethod(nullSafe), EqualityReference, Bool, [Object, Object], left, right);

    internal static bool IsNull(IBirExpression value) => value is BirConstant constant
        && (!constant.Value.HasValue || constant.Value.Value is BirLiteral.NullLiteral);

    internal static IBirExpression NullComparison(IBirExpression left, IBirExpression right) =>
        IsNull(left) || IsNull(right) ? new BirBinaryOperation {
            Op = "===", Lhs = OptionalField<IBirExpression>.Of(left), Rhs = OptionalField<IBirExpression>.Of(right),
        } : null;

    // A preserved super call keeps its semantic slot for rebinding.
    static (bool Consume, string Helper) Select(string kind, string method, bool anySlot, bool superCall, bool preserveSuperIntent)
    {
        if (kind is not ("objMethod" or "callInstance") || method is not ("Equals" or "GetHashCode")
            || kind == "callInstance" && !anySlot || preserveSuperIntent && superCall) return (false, null);
        return (true, superCall ? null : method == "GetHashCode" ? "kotlinInstanceHashCode" : EqualsMethod(false));
    }

    internal static BirGraphValue Apply(BirGraphValue node, bool preserveSuperIntent = false)
    {
        if (node is IBirExecutablePayload) return node;
        node.VisitChildSlots(child => child.Replace(Apply(child.Value, preserveSuperIntent)));
        if (node is BirObjectEquals equality && NullComparison(equality.Lhs.OrDefault(), equality.Rhs.OrDefault()) is { } check)
            return (BirGraphValue)check;
        var (kind, method, anySlot, superCall, receiver, argument) = node switch {
            BirObjectMethod value => (value.Tag, value.Method.OrDefault(), value.AnySlot.OrDefault(), false,
                value.Recv.OrDefault(), value.Arg.OrDefault()),
            BirCallInstance value => (value.Tag, value.Method.OrDefault(), value.AnySlot.OrDefault(), value.Super.OrDefault(),
                value.Recv.OrDefault(), value.Args.HasValue && value.Args.Value.Length > 0 ? value.Args.Value[0] : null),
            _ => ((string)null, null, false, false, (IBirExpression)null, null),
        };
        var selection = Select(kind, method, anySlot, superCall, preserveSuperIntent);
        if (!selection.Consume) return node;
        if (node is BirObjectMethod objectMethod) objectMethod.AnySlot = default;
        else ((BirCallInstance)node).Target = ((BirCallInstance)node).Target.ConsumeObjectSlot();
        if (selection.Helper == null) return node;
        return selection.Helper == "kotlinInstanceHashCode"
            ? LocalRuntimeStaticCalls.KotlinCall(Owner, selection.Helper, HashReference, Int, [Object], receiver)
            : Call(receiver, argument, nullSafe: false);
    }

}
