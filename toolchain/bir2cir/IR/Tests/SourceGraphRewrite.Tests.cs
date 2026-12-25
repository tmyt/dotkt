using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SourceGraphRewrite
{
    internal static void SelfTest()
    {
        TypeNode text = new TypeNode.Fqn("kotlin.String"), integer = new TypeNode.Fqn("kotlin.Int"),
            wide = new TypeNode.Fqn("kotlin.Long"), narrow = new TypeNode.Fqn("kotlin.Short");
        var expected = new Dictionary<BirLocal, TypeNode>(ReferenceEqualityComparer.Instance);
        BirLocal Read(TypeNode type)
        {
            var read = new BirLocal { Name = "x" };
            expected.Add(read, type);
            return read;
        }
        BirExpressionStatement Use(TypeNode type) => new() { Expr = Read(type) };
        BirVariable Declare(TypeNode type, TypeNode initializer) => new() {
            Name = "x", Type = type, Init = Read(initializer),
        };
        var absentStatements = new BirValueBlock { Result = Read(integer) };
        var nullStatements = new BirValueBlock {
            Stmts = OptionalField<IBirStatement[]>.Null, Result = Read(integer),
        };
        var absentBody = new BirInlineLambda {
            Params = new[] { new BirLambdaParameter { Name = "x", Type = text } }, Result = Read(text),
        };
        var nullBody = new BirInlineLambda {
            Params = new[] { new BirLambdaParameter { Name = "x", Type = text } },
            Body = OptionalField<IBirStatement[]>.Null, Result = Read(text),
        };
        var method = new BirFunctionDeclaration {
            Name = "sourceScopes", Ret = new TypeNode.Fqn("kotlin.Unit"),
            Params = new[] {
                new BirParameter { Name = "x", Type = text },
                new BirParameter { Name = "y", Type = text,
                    DefaultBir = new BirDefaultBody { Index = 1, Body = Read(text) } },
            },
            Body = new IBirStatement[] {
                Use(text), Declare(integer, text), Use(integer),
                new BirTry {
                    Body = new IBirStatement[] { Declare(wide, integer), Use(wide) },
                    Catches = new[] { new BirCatch {
                        Var = "failure", ExcType = new TypeNode.Fqn("kotlin.Throwable"),
                        Body = new IBirStatement[] { Use(integer), Declare(narrow, integer), Use(narrow) },
                    } },
                    Finally = new IBirStatement[] { Use(integer) },
                },
                new BirIf { Branches = new[] {
                    new BirBranch { Cond = new BirConstant { Type = new TypeNode.Fqn("kotlin.Boolean"),
                        Value = new BirLiteral.BooleanLiteral(true) },
                        Body = new IBirStatement[] { Declare(wide, integer), Use(wide) } },
                    new BirBranch { Else = true, Body = new IBirStatement[] { Use(integer) } },
                } },
                new BirExpressionStatement { Expr = new BirValueBlock {
                    Stmts = new IBirStatement[] { Declare(wide, integer) }, Result = Read(wide),
                } },
                Use(integer),
                new BirExpressionStatement { Expr = new BirInlineLambda {
                    Params = new[] { new BirLambdaParameter { Name = "x", Type = text } },
                    Captures = Array.Empty<BirInlineCapture>(),
                    Body = new IBirStatement[] { Declare(wide, text) }, Result = Read(wide),
                } },
                Use(integer),
                new BirExpressionStatement { Expr = absentStatements },
                new BirExpressionStatement { Expr = nullStatements },
                new BirExpressionStatement { Expr = absentBody },
                new BirExpressionStatement { Expr = nullBody },
                Use(integer),
            },
        };
        var observed = new List<(IReadOnlyDictionary<string, TypeNode> Scope, TypeNode Type)>();
        var visited = new HashSet<BirLocal>(ReferenceEqualityComparer.Instance);
        var checkedReads = 0;
        Rewrite(method, (node, scope) => {
            if (node is BirLocal read)
            {
                if (!visited.Add(read) || !expected.TryGetValue(read, out var type))
                    throw new InvalidOperationException("Source lexical rewrite visited a result more than once");
                if (BirGraphStaticType.Surface((IBirExpression)read, scope) != type)
                    throw new InvalidOperationException("Source lexical rewrite leaked or prematurely declared a local");
                observed.Add((scope, type));
                checkedReads++;
                return read with { Sty = type };
            }
            if (node is BirExpressionStatement { Expr.HasValue: true } statement
                && statement.Expr.Value is BirLocal { Sty.HasValue: false })
                throw new InvalidOperationException("Source lexical rewriting did not replace children bottom-up");
            return node;
        });
        if (checkedReads != expected.Count || observed.Any(item => item.Scope["x"] != item.Type))
            throw new InvalidOperationException("Source lexical callbacks did not retain immutable scope snapshots");
        if (absentStatements.Stmts.IsPresent || !nullStatements.Stmts.IsNull
            || absentBody.Body.IsPresent || !nullBody.Body.IsNull)
            throw new InvalidOperationException("Source result regions changed absent/null statement-field presence");

        var payload = new BirInlinePayload {
            Params = new[] { new BirParameter { Name = "x", Type = text } },
            Body = new IBirStatement[] { new BirExpressionStatement { Expr = new BirLocal { Name = "x" } } },
        };
        var entered = false;
        if (!ReferenceEquals(Rewrite(payload, (node, _) => { entered = true; return node; }), payload) || entered)
            throw new InvalidOperationException("Source rewrite entered a saved executable payload");

        var locals = new Dictionary<string, TypeNode> { ["x"] = new TypeNode.Nullable(integer) };
        var local = new BirLocal { Name = "x" };
        var unwrapped = new BirNullableValue { E = local, Elem = integer };
        var boxed = new BirCast { Type = new TypeNode.Fqn("kotlin.Any"), E = unwrapped };
        if (BirGraphStaticType.Value(boxed, locals) != integer
            || BirGraphStaticType.Value(new BirNullableValue { E = local }, locals) != locals["x"]
            || BirGraphStaticType.Value(new BirLocal { Name = "x", Sty = text }, locals) != text
            || !ReferenceEquals(FaithfulHints.StripAnyCast(boxed), unwrapped))
            throw new InvalidOperationException("Source value recognition changed cast, nullable element, or stamp precedence");
        foreach (var name in new[] { "System.Object", "object" })
            if (!ReferenceEquals(FaithfulHints.StripAnyCast(new BirCast {
                Type = new TypeNode.Fqn(name), E = local,
            }), local))
                throw new InvalidOperationException("Any-cast recognition lost a physical Object spelling");
        var concreteCast = new BirCast { Type = text, E = local };
        var nestedBox = new BirCast { Type = new TypeNode.Fqn("kotlin.Any"), E = boxed };
        var block = new BirValueBlock {
            Stmts = new IBirStatement[] { new BirVariable { Name = "x", Type = wide } }, Result = local,
        };
        if (!ReferenceEquals(FaithfulHints.StripAnyCast(concreteCast), concreteCast)
            || !ReferenceEquals(FaithfulHints.StripAnyCast(nestedBox), boxed)
            || BirGraphStaticType.Value(concreteCast, locals) != locals["x"]
            || BirGraphStaticType.Value(block, locals) != wide
            || BirGraphStaticType.Value(block with { Type = text }, locals) != text)
            throw new InvalidOperationException("Cast stripping changed single-layer Any or underlying-value policy");
        LocalWritesSelfTest(integer);
        Console.WriteLine("[source lexical rewrite] self-test OK (parameters/defaults, preceding locals, independent regions, opaque payloads, value recognition, local writes)");
    }

    static void LocalWritesSelfTest(TypeNode integer)
    {
        BirLocal Read() => new() { Name = "x", Sty = integer };
        BirVariable Declare() => new() { Name = "x", Type = integer, Init = Read() };
        BirSetLocal Write() => new() { Name = "x", Value = Read() };
        BirBlock Block(params IBirStatement[] body) => new() { Body = body };
        IBirStatement Use(IBirExpression expression) => new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(expression) };
        void Check(string name, bool expected, IBirStatement following)
        {
            var declaration = Declare();
            var root = Block(declaration, following);
            if (new LocalWrites(root).Assigns(declaration, root) != expected)
                throw new InvalidOperationException("Local writes disagree with the scope of the declaration: " + name);
        }
        Check("nested block", true, Block(Block(Write())));
        Check("hidden by a declaration", false, Block(Declare(), Write()));
        Check("after a hiding block", true, Block(Block(Declare(), Write()), Write()));
        Check("lambda", true, Use(new BirInlineLambda { Body = new IBirStatement[] { Write() }, Result = Read() }));
        Check("lambda parameter", false, Use(new BirInlineLambda { Params = new[] { new BirLambdaParameter { Name = "x", Type = integer } },
            Body = new IBirStatement[] { Write() }, Result = Read() }));
        Check("loop variable", false, new BirForRange { Var = "x", Range = Read(), Body = new IBirStatement[] { Write() } });
        Check("finally", true, new BirTry { Body = new IBirStatement[] { Declare() }, Finally = new IBirStatement[] { Write() } });
        Check("address", true, Use(new BirByRefOf { Inner = Read() }));
        BirCallStatic Call(TypeNode parameter) => new() { Method = "swap", Sig = new[] { parameter }, Args = new IBirExpression[] { Read() } };
        Check("argument by reference", true, Use(Call(new TypeNode.ByRef(integer))));
        Check("argument by value", false, Use(Call(integer)));
        // A local function names a captured variable `cap$x`. The call passes `x` for that parameter.
        BirParameter Captured() => new() { Name = "cap$x", Type = integer, SharedCellType = new TypeNode.Fqn("probe.Cell") };
        BirLocal Capture() => new() { Name = "cap$x", Sty = integer };
        BirSetLocal WriteCapture() => new() { Name = "cap$x", Value = Read() };
        BirLocalFunction Local(string id, BirParameter parameter, params IBirStatement[] body) =>
            new() { Id = id, Decl = new BirFunctionDeclaration { Params = new[] { parameter }, Body = body } };
        IBirStatement CallLocal(string id, IBirExpression argument) =>
            Use(new BirCallLocal { Id = id, Sig = new[] { integer }, Args = new[] { argument } });
        Check("assigned by a local function", true, Block(Local("set", Captured(), WriteCapture()), CallLocal("set", Read())));
        Check("local function that is not called", false, Local("set", Captured(), WriteCapture()));
        Check("local function that only reads", false, Block(Local("get", Captured(), Use(Capture())), CallLocal("get", Read())));
        Check("value argument of a local function", false, Block(Local("set", new BirParameter { Name = "cap$x", Type = integer }, WriteCapture()), CallLocal("set", Read())));
        Check("through two local functions", true, Block(Local("outer", Captured(), CallLocal("inner", Capture())),
            Local("inner", Captured(), WriteCapture()), CallLocal("outer", Read())));
        Check("through a nested local function", true, Block(Local("outer", Captured(),
            Local("inner", Captured(), WriteCapture()), CallLocal("inner", Capture())), CallLocal("outer", Read())));
        Check("recursive local function that only reads", false, Block(Local("get", Captured(), CallLocal("get", Capture())), CallLocal("get", Read())));
        Check("other local with the same name", false, Block(Local("set", Captured(), WriteCapture()), Block(Declare(), CallLocal("set", Read()))));
        Check("local function declared elsewhere", true, CallLocal("missing", Read()));

        // The same function after lowering: its parameter is a reference, and only its body tells what it does with it.
        void CheckLowered(string name, bool expected, IBirStatement body)
        {
            var reference = new TypeNode.ByRef(integer);
            var declaration = Declare();
            var file = new BirFileDeclaration { Methods = new[] {
                new BirFunctionDeclaration { DeclarationId = "lowered", Params = new[] { new BirParameter { Name = "cap$x", Type = reference } }, Body = new[] { body } },
                new BirFunctionDeclaration { DeclarationId = "caller", Body = new IBirStatement[] { declaration, Use(new BirCallStatic {
                    Target = BirStaticTarget.Kotlin("lowered"), Method = "lowered", Sig = new TypeNode[] { reference }, Args = new IBirExpression[] { Read() } }) } } } };
            if (new LocalWrites(file).Assigns(declaration, file) != expected)
                throw new InvalidOperationException("Local writes disagree with the lowered function: " + name);
        }
        CheckLowered("stores", true, Use(new BirByRefStore { Ptr = Capture(), Elem = integer, Value = Read() }));
        CheckLowered("loads", false, Use(new BirByRefLoad { Ptr = Capture(), Elem = integer }));
        CheckLowered("returns the reference", true, new BirReturn { Value = Capture() });

        // The reference can reach the call through a binding of its plan or through a local that holds it.
        BirVariable Hold(IBirExpression reference) => new() { Name = "held", Type = new TypeNode.ByRef(integer), Init = OptionalField<IBirExpression>.Of(reference) };
        BirLocal Held() => new() { Name = "held", Sty = new TypeNode.ByRef(integer) };
        IBirStatement Plan(string kind, IBirExpression bound, IBirExpression call) => Use(new BirCallEvaluation {
            Bindings = new[] { new BirCallBinding { Id = "b0", Kind = kind, Expr = OptionalField<IBirExpression>.Of(bound) } }, Expr = OptionalField<IBirExpression>.Of(call) });
        BirBindingReference Bound() => new() { Id = "b0" };
        IBirExpression CallBound(string id) => new BirCallLocal { Id = id, Sig = new[] { integer }, Args = new IBirExpression[] { Bound() } };
        BirLocalFunction Reader() => Local("get", Captured(), Use(Capture()));
        BirLocalFunction Writer() => Local("set", Captured(), WriteCapture());
        Check("bound address that is only read", false, Block(Reader(), Plan("address", Read(), CallBound("get"))));
        Check("bound address that is assigned", true, Block(Writer(), Plan("address", Read(), CallBound("set"))));
        Check("bound address with an unknown reader", true, Plan("address", Read(), CallBound("missing")));
        Check("bound address that is kept", true, Plan("address", Read(), Bound()));
        Check("bound value", false, Plan("value", Read(), CallBound("missing")));
        // A default argument passes the bound reference on, so its call binds that binding again.
        IBirStatement PlanTwice(string id) => Use(new BirCallEvaluation {
            Bindings = new[] { new BirCallBinding { Id = "outer", Kind = "address", Expr = OptionalField<IBirExpression>.Of(Read()) } },
            Expr = OptionalField<IBirExpression>.Of(new BirCallEvaluation {
                Bindings = new[] { new BirCallBinding { Id = "b0", Kind = "value", Expr = OptionalField<IBirExpression>.Of(new BirBindingReference { Id = "outer" }) } },
                Expr = OptionalField<IBirExpression>.Of(CallBound(id)) }) });
        Check("address bound twice that is only read", false, Block(Reader(), PlanTwice("get")));
        Check("address bound twice that is assigned", true, Block(Writer(), PlanTwice("set")));
        Check("address bound twice with an unknown reader", true, PlanTwice("missing"));
        Check("held address that is only read", false, Block(Hold(new BirByRefOf { Inner = Read() }), Use(new BirByRefLoad { Ptr = Held(), Elem = integer })));
        Check("held address that is assigned", true, Block(Hold(new BirByRefOf { Inner = Read() }), Use(new BirByRefStore { Ptr = Held(), Elem = integer, Value = Read() })));
        var pointee = Declare();
        var held = Hold(new BirByRefOf { Inner = Read() });
        var forwarded = Hold(Held()) with { Name = "forwarded" };
        var indirect = Block(pointee, held, forwarded, Use(new BirByRefStore {
            Ptr = new BirLocal { Name = "forwarded" }, Elem = integer, Value = Read(),
        }));
        var indirectWrites = new LocalWrites(indirect);
        if (!indirectWrites.Assigns(pointee, indirect) || indirectWrites.Assigns(held, indirect)
            || indirectWrites.Assigns(forwarded, indirect))
            throw new InvalidOperationException("Indirect store did not reach the borrowed location, or replaced a pointer slot");
        Check("held address that is kept", true, Block(Hold(new BirByRefOf { Inner = Read() }), Use(Held())));
        Check("held address bound for a call", true, Block(Writer(), Hold(new BirByRefOf { Inner = Read() }), Plan("value", Held(), CallBound("set"))));

        // A copy made after the first question gets an answer of its own, and equal declarations stay apart.
        var original = Declare();
        var body = Block(original, Block(Declare(), Write()));
        var writes = new LocalWrites(body);
        var before = writes.Assigns(original, body);
        var copy = (BirBlock)body.DeepClone();
        copy.Body.Value[1] = Write();
        if (before || !writes.Assigns((BirVariable)copy.Body.Value[0], copy) || writes.Assigns(original, body)
            || !writes.Assigns((BirVariable)((BirBlock)body.Body.Value[1]).Body.Value[0], body))
            throw new InvalidOperationException("Local writes confused a copy or an equal declaration with the original");
    }
}
