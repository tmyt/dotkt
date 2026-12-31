using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Facts erased by CLR type projection, transported in the declaration-owned generic frame.
// Bit zero is nullability. The existing positive codes describe collection classifiers.
// In the disjoint sign-tagged range, bit one distinguishes KFunctionN
// from FunctionN and bits 2..30 carry the arity. Both erase to IFunctionN.
static class KotlinTypeWitness
{
    const int WideFunctionTag = int.MinValue;

    // A Kotlin unchecked cast to an ordinary T does not inspect T's Kotlin classifier.
    // kotc retains the checked reified operand fact through lifting/inlining; a method's
    // reified parameter annotation alone does not select this ABI.

    internal static bool NeedsWitness(string kind, bool reifiedTypeOperand) =>
        kind == "isInst" || kind is "cast" or "isInstRef" && reifiedTypeOperand;
    internal static TypeNode.Tv Variable(TypeNode type) => type switch {
        TypeNode.Nullable n => Variable(n.Of),
        TypeNode.Oblivious o => Variable(o.Of),
        TypeNode.Tv tv => tv,
        _ => null,
    };

    internal static int Flags(TypeNode type) => type switch {
        TypeNode.Nullable n => Flags(n.Of) | 1,
        TypeNode.Oblivious o => Flags(o.Of),
        TypeNode.Fqn f => f.Name switch {
            "kotlin.collections.Collection" => 2,
            "kotlin.collections.MutableCollection" => 4,
            "kotlin.collections.List" => 6,
            "kotlin.collections.MutableList" => 8,
            "kotlin.collections.Set" => 10,
            "kotlin.collections.MutableSet" => 12,
            "kotlin.collections.Iterable" => 14,
            "kotlin.collections.MutableIterable" => 16,
            "kotlin.collections.Map" => 18,
            "kotlin.collections.MutableMap" => 20,
            _ => 0,
        },
        _ => 0,
    };

    internal static int WideFunctionFlags(TypeNode.Fn function, TypeNode source) =>
        WideFunctionTag | (function.DelegateParams.Length << 2)
            | (function.Reflective == true ? 2 : 0) | (Flags(source) & 1);

    internal static BirConstant ConstantValue(int flags) => new() {
        Type = new TypeNode.Fqn("kotlin.Int"), Value = new BirLiteral.IntegerLiteral(flags),
    };

    internal static BirBinaryOperation BinaryValue(string op, IBirExpression left, IBirExpression right) => new() {
        Op = op, Lhs = OptionalField<IBirExpression>.Of(left), Rhs = OptionalField<IBirExpression>.Of(right),
    };

    internal static IBirExpression AllowsNullValue(IBirExpression witness) =>
        BinaryValue("!=", BinaryValue("&", (IBirExpression)((BirGraphValue)witness).DeepClone(), ConstantValue(1)), ConstantValue(0));

    internal static IBirExpression HasWideFunctionArity(IBirExpression flags) =>
        BinaryValue("!=", BinaryValue("&", flags, ConstantValue(WideFunctionTag)), ConstantValue(0));

    internal static IBirExpression WideFunctionArity(IBirExpression flags) =>
        BinaryValue(">>", BinaryValue("&", flags, ConstantValue(int.MaxValue)), ConstantValue(2));

    internal static IBirExpression RequiresCallableReference(IBirExpression flags) =>
        BinaryValue("!=", BinaryValue("&", flags, ConstantValue(2)), ConstantValue(0));
}
