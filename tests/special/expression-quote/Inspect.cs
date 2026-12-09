using expressionquote;
using expressionquote.inlinefixture;
using System.Linq.Expressions;

Expression<Func<User, bool>> predicate = ProduceKt.predicate();
Expression<Func<User, int>> selector = ProduceKt.selector();
var comparison = (BinaryExpression)predicate.Body;
var age = (MemberExpression)comparison.Left;
Require(comparison.NodeType == ExpressionType.GreaterThanOrEqual
    && ReferenceEquals(age.Expression, predicate.Parameters.Single())
    && age.Member.DeclaringType == typeof(Owner<int>)
    && age.Member.Name == "Age"
    && comparison.Right is ConstantExpression { Value: 18, Type: var thresholdType }
    && thresholdType == typeof(int), "native predicate tree and inherited property");
var users = new[] { new User(17), new User(18), new User(20) };
Require(ProduceKt.projectedHandles(users[2]) && ProduceKt.projectedConstructor(),
    "projected field, method, and constructor handles use the target's core declarations");
Require(ProduceKt.preservesSelectedNamesake(), "an explicitly selected native MethodBase stays in the native assembly");
var actual = users.AsQueryable().Where(predicate).Select(selector).ToArray();
Require(actual.SequenceEqual(new[] { 36, 40 }), "LINQ consumes native trees");
Require(ProduceKt.countAdults(users) == 2, "Kotlin can pass the expression directly to Queryable");
Require(ProduceKt.ordinaryFunctionAlsoNamedExpr() == 42 && ProduceKt.absolute().Compile()(-12) == 12,
    "ordinary same-name function and selected static call");
Require(ProduceKt.crossAssemblyInline() == 42
    && ProduceKt.nullString().Body is ConstantExpression { Type: var stringType, Value: null }
    && stringType == typeof(string), "cross-assembly quoted inline body and typed null");
var constructed = ProduceKt.quotedNativeAccessor();
var imported = ProduceKt.quotedKotlinAccessor();
var inherited = ProduceKt.quotedInheritedKotlinAccessor();
Require(constructed.Body is MemberExpression { Member.DeclaringType: var nativeOwner }
    && nativeOwner == typeof(IQuotedProperty<string>) && constructed.Compile()(new()) is null,
    "quoted access retains the selected native interface construction");
Require(imported.Body is MemberExpression { Member.DeclaringType: var kotlinOwner }
    && kotlinOwner == typeof(KotlinBase) && imported.Compile()(new()) == 41
    && inherited.Body is MemberExpression { Member.DeclaringType: var inheritedOwner }
    && inheritedOwner == typeof(KotlinBase) && inherited.Compile()(new()) == 41 && ProduceKt.mixedPropertySlots(),
    "quoted and ordinary accesses retain imported Kotlin accessors across the native subclass view");
var payload = new LocalPayload();
Require(ReferenceEquals(ProduceKt.localConstructedOwner().Compile()(new Owner<LocalPayload>(payload)), payload)
    && ProduceKt.constrainedCall().Compile()(new NeedsDefault<LocalPayload>()) == 42,
    "selected constructed receiver and constrained MethodSpec with a local type argument");
var echo = (MethodCallExpression)ProduceKt.nullGenericArgument().Body;
Require(echo.Arguments.Single() is ConstantExpression { Type: var argumentType, Value: null }
    && argumentType == typeof(string), "typed null uses the applied CLR parameter");

Owner<int>.Calls = 0;
var guarded = ProduceKt.guarded(18);
var and = (BinaryExpression)guarded.Body;
var call = (MethodCallExpression)and.Right;
Require(and.NodeType == ExpressionType.AndAlso
    && call.Method.DeclaringType == typeof(Owner<int>)
    && call.Method.GetGenericArguments().Single() == typeof(string)
    && call.Method.GetParameters().Length == 2
    && ReferenceEquals(call.Object, guarded.Parameters.Single()), "exact declaring construction and MethodSpec");
Require(Owner<int>.Calls == 0, "quotation does not invoke users' methods");
var invoke = guarded.Compile(preferInterpretation: true);
Require(!invoke(users[0]) && Owner<int>.Calls == 0 && invoke(users[1]) && Owner<int>.Calls == 1,
    "short-circuit happens when invoking the tree");

Require(!ProduceKt.smallerThanZero().Compile()(double.NaN)
    && ProduceKt.uncheckedAddition().Compile()(int.MaxValue) == int.MinValue, "IEEE comparison and unchecked addition");
Require(ProduceKt.capturesOnlyQuoted(21).Compile()(new User(21))
    && !ProduceKt.capturesOnlyQuoted(21).Compile()(users[2])
    && ProduceKt.capturesSharedWithWriter(users[2]), "one live field shared by the quotes and ordinary writers");
Console.WriteLine("CLR_EXPRESSION_QUOTE_OK");

static void Require(bool result, string description)
{
    if (!result) throw new InvalidOperationException(description);
}
