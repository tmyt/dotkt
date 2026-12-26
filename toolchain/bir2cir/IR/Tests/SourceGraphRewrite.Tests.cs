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
            wide = new TypeNode.Fqn("kotlin.Long"), narrow = new TypeNode.Fqn("kotlin.Short"),
            throwable = new TypeNode.Fqn("kotlin.Throwable");
        var expected = new Dictionary<BirLocal, TypeNode>(ReferenceEqualityComparer.Instance);
        BirLocal Read(OptionalField<BirLocalBinding> binding, TypeNode type)
        {
            var read = new BirLocal { Binding = binding };
            expected.Add(read, type);
            return read;
        }
        BirExpressionStatement Use(OptionalField<BirLocalBinding> binding, TypeNode type) => new() { Expr = Read(binding, type) };
        BirVariable Declare(TypeNode type, OptionalField<BirLocalBinding> previous, TypeNode previousType) => new() {
            Name = "x", Type = type, Init = Read(previous, previousType),
        };
        var parameter = new BirParameter { Name = "x", Type = text };
        var stable = Declare(integer, parameter.Binding, text);
        var absentStatements = new BirValueBlock { Result = Read(stable.Binding, integer) };
        var nullStatements = new BirValueBlock { Stmts = OptionalField<IBirStatement[]>.Null, Result = Read(stable.Binding, integer) };
        var absentFormal = new BirLambdaParameter { Name = "x", Type = text };
        var absentBody = new BirInlineLambda { Params = new[] { absentFormal }, Result = Read(absentFormal.Binding, text) };
        var nullFormal = new BirLambdaParameter { Name = "x", Type = text };
        var nullBody = new BirInlineLambda {
            Params = new[] { nullFormal }, Body = OptionalField<IBirStatement[]>.Null, Result = Read(nullFormal.Binding, text),
        };
        var tryLocal = Declare(wide, stable.Binding, integer);
        var branchLocal = Declare(wide, stable.Binding, integer);
        var valueLocal = Declare(wide, stable.Binding, integer);
        var transparent = Declare(wide, stable.Binding, integer);
        var catchBinding = new BirLocalBinding();
        var lambdaFormal = new BirLambdaParameter { Name = "x", Type = text };
        var capture = new BirInlineCapture { Mode = "binding", Binding = new BirLocalBinding(), Name = "x", Type = integer,
            Value = Read(stable.Binding, integer) };
        var lambdaLocal = Declare(wide, lambdaFormal.Binding, text);
        var catchLocal = Declare(narrow, stable.Binding, integer);
        var defaultLocal = new BirVariable { Name = "x", Type = text, Init = new BirDefaultParameter { Idx = 0 } };
        var method = new BirFunctionDeclaration {
            Name = "sourceScopes", Ret = new TypeNode.Fqn("kotlin.Unit"),
            Params = new[] { parameter, new BirParameter {
                Name = "y", Type = text, DefaultBir = new BirDefaultBody { Index = 1, Body = new BirValueBlock {
                    Stmts = new IBirStatement[] { defaultLocal }, Result = Read(defaultLocal.Binding, text),
                } },
            } },
            Body = new IBirStatement[] {
                Use(parameter.Binding, text), stable, Use(stable.Binding, integer),
                new BirTry {
                    Body = new IBirStatement[] { tryLocal, Use(tryLocal.Binding, wide) },
                    Catches = new[] { new BirCatch {
                        Var = "x", Binding = catchBinding, ExcType = throwable,
                        Body = new IBirStatement[] { Use(catchBinding, throwable), Use(stable.Binding, integer),
                            catchLocal, Use(catchLocal.Binding, narrow) },
                    } },
                    Finally = new IBirStatement[] { Use(stable.Binding, integer) },
                },
                new BirIf { Branches = new[] {
                    new BirBranch { Cond = new BirConstant { Type = new TypeNode.Fqn("kotlin.Boolean"),
                        Value = new BirLiteral.BooleanLiteral(true) },
                        Body = new IBirStatement[] { branchLocal, Use(branchLocal.Binding, wide) } },
                    new BirBranch { Else = true, Body = new IBirStatement[] { Use(stable.Binding, integer) } },
                } },
                new BirExpressionStatement { Expr = new BirValueBlock {
                    Stmts = new IBirStatement[] { valueLocal }, Result = Read(valueLocal.Binding, wide),
                } },
                new BirExpressionStatement { Expr = new BirValueBlock {
                    Stmts = new IBirStatement[] { transparent }, Result = Read(transparent.Binding, wide), TransparentScope = true,
                } },
                Use(transparent.Binding, wide), Use(stable.Binding, integer),
                new BirExpressionStatement { Expr = new BirInlineLambda {
                    Params = new[] { lambdaFormal }, Captures = new[] { capture },
                    Body = new IBirStatement[] { Use(capture.Binding, integer), lambdaLocal }, Result = Read(lambdaLocal.Binding, wide),
                } },
                Use(stable.Binding, integer),
                new BirExpressionStatement { Expr = absentStatements },
                new BirExpressionStatement { Expr = nullStatements },
                new BirExpressionStatement { Expr = absentBody },
                new BirExpressionStatement { Expr = nullBody },
                Use(stable.Binding, integer),
            },
        };
        var receiverParameter = new BirParameter { Name = "x", Type = integer };
        var prologue = Declare(wide, receiverParameter.Binding, integer);
        var constructor = new BirConstructor {
            Params = new[] { receiverParameter }, PreStmts = new IBirStatement[] { prologue },
            ThisArgs = new IBirExpression[] { Read(prologue.Binding, wide) }, Body = new IBirStatement[] { Use(prologue.Binding, wide) },
        };
        var observed = new List<(IReadOnlyDictionary<BirLocalBinding, TypeNode> Scope, BirLocalBinding Key, TypeNode Type)>();
        var visited = new HashSet<BirLocal>(ReferenceEqualityComparer.Instance);
        BirGraphValue RewriteRead(BirGraphValue node, IReadOnlyDictionary<BirLocalBinding, TypeNode> scope)
        {
            if (node is BirLocal read)
            {
                if (!visited.Add(read) || !expected.TryGetValue(read, out var type))
                    throw new InvalidOperationException("Source lexical rewrite visited a result more than once");
                if (BirGraphStaticType.Surface((IBirExpression)read, scope) != type)
                    throw new InvalidOperationException("Source lexical rewrite leaked or prematurely declared a binding");
                observed.Add((scope, read.Binding.Value, type));
                return read with { Sty = type };
            }
            if (node is BirExpressionStatement { Expr.HasValue: true } statement
                && statement.Expr.Value is BirLocal { Sty.HasValue: false })
                throw new InvalidOperationException("Source lexical rewriting did not replace children bottom-up");
            return node;
        }
        Rewrite(method, RewriteRead);
        Rewrite(constructor, RewriteRead);
        if (visited.Count != expected.Count || observed.Any(item => item.Scope[item.Key] != item.Type))
            throw new InvalidOperationException("Source lexical callbacks did not retain immutable scope snapshots");
        if (absentStatements.Stmts.IsPresent || !nullStatements.Stmts.IsNull
            || absentBody.Body.IsPresent || !nullBody.Body.IsNull)
            throw new InvalidOperationException("Source result regions changed absent/null statement-field presence");

        var saved = new BirParameter { Name = "x", Type = text };
        var payload = new BirInlinePayload {
            Params = new[] { saved }, Body = new IBirStatement[] { new BirExpressionStatement { Expr = new BirLocal { Binding = saved.Binding } } },
        };
        var entered = false;
        if (!ReferenceEquals(Rewrite(payload, (node, _) => { entered = true; return node; }), payload) || entered)
            throw new InvalidOperationException("Source rewrite entered a saved executable payload");

        var key = new BirLocalBinding();
        var locals = new Dictionary<BirLocalBinding, TypeNode> { [key] = new TypeNode.Nullable(integer) };
        var local = new BirLocal { Binding = key };
        var unwrapped = new BirNullableValue { E = local, Elem = integer };
        var boxed = new BirCast { Type = new TypeNode.Fqn("kotlin.Any"), E = unwrapped };
        if (BirGraphStaticType.Value(boxed, locals) != integer
            || BirGraphStaticType.Value(new BirNullableValue { E = local }, locals) != locals[key]
            || BirGraphStaticType.Value(new BirLocal { Binding = key, Sty = text }, locals) != text
            || !ReferenceEquals(FaithfulHints.StripAnyCast(boxed), unwrapped))
            throw new InvalidOperationException("Source value recognition changed cast, nullable element, or stamp precedence");
        foreach (var name in new[] { "System.Object", "object" })
            if (!ReferenceEquals(FaithfulHints.StripAnyCast(new BirCast { Type = new TypeNode.Fqn(name), E = local }), local))
                throw new InvalidOperationException("Any-cast recognition lost a physical Object spelling");
        var concreteCast = new BirCast { Type = text, E = local };
        var nestedBox = new BirCast { Type = new TypeNode.Fqn("kotlin.Any"), E = boxed };
        var inner = new BirVariable { Name = "x", Type = wide };
        var block = new BirValueBlock { Stmts = new IBirStatement[] { inner }, Result = new BirLocal { Binding = inner.Binding } };
        if (!ReferenceEquals(FaithfulHints.StripAnyCast(concreteCast), concreteCast)
            || !ReferenceEquals(FaithfulHints.StripAnyCast(nestedBox), boxed)
            || BirGraphStaticType.Value(concreteCast, locals) != locals[key]
            || BirGraphStaticType.Value(block, locals) != wide
            || BirGraphStaticType.Value(block with { Type = text }, locals) != text)
            throw new InvalidOperationException("Cast stripping changed single-layer Any or underlying-value policy");
        LocalWritesSelfTest(integer);
        Console.WriteLine("[source lexical rewrite] self-test OK (selected parameters and captures, constructor prologue, independent regions, value recognition, aliases)");
    }

    static void LocalWritesSelfTest(TypeNode integer)
    {
        var reference = new TypeNode.ByRef(integer);
        BirLocal Read(OptionalField<BirLocalBinding> binding) => new() { Binding = binding, Sty = integer };
        BirVariable Declare() => new() { Name = "x", Type = integer };
        BirSetLocal Write(OptionalField<BirLocalBinding> binding) => new() { Binding = binding, Value = Read(binding) };
        BirBlock Block(params IBirStatement[] body) => new() { Body = body };
        IBirStatement Use(IBirExpression expression) => new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(expression) };
        void Check(string name, bool expected, Func<OptionalField<BirLocalBinding>, IBirStatement> following)
        {
            var declaration = Declare();
            var root = Block(declaration, following(declaration.Binding));
            if (new LocalWrites(root).Assigns(declaration, root) != expected)
                throw new InvalidOperationException("Local writes disagree with the selected declaration: " + name);
        }
        Check("nested block", true, key => Block(Block(Write(key))));
        Check("write to shadow", false, _ => { var shadow = Declare(); return Block(shadow, Write(shadow.Binding)); });
        Check("selected outer survives a shadow", true, key => Block(Declare(), Write(key)));
        Check("after enclosing block", true, key => { var shadow = Declare(); return Block(Block(shadow, Write(shadow.Binding)), Write(key)); });
        Check("free lambda use", true, key => Use(new BirInlineLambda { Body = new IBirStatement[] { Write(key) }, Result = Read(key),
            Captures = new[] { new BirInlineCapture { Mode = "free", Binding = key, Value = Read(key), Type = integer } } }));
        Check("lambda parameter", false, _ => {
            var inner = new BirLambdaParameter { Name = "x", Type = integer };
            return Use(new BirInlineLambda { Params = new[] { inner }, Body = new IBirStatement[] { Write(inner.Binding) }, Result = Read(inner.Binding) });
        });
        Check("loop variable", false, key => {
            var loop = new BirForRange { Var = "x", Range = Read(key) };
            loop.Body = new IBirStatement[] { Write(loop.Binding) };
            return loop;
        });
        Check("finally", true, key => new BirTry { Body = new IBirStatement[] { Declare() }, Finally = new IBirStatement[] { Write(key) } });
        Check("address", true, key => Use(new BirByRefOf { Inner = Read(key) }));
        BirCallStatic Call(TypeNode parameter, OptionalField<BirLocalBinding> key) => new() {
            Method = "swap", Sig = new[] { parameter }, Args = new IBirExpression[] { Read(key) },
        };
        Check("argument by reference", true, key => Use(Call(reference, key)));
        Check("argument by value", false, key => Use(Call(integer, key)));

        BirLocalFunction Local(string id, Func<OptionalField<BirLocalBinding>, IBirStatement[]> body, bool borrowed = true)
        {
            var parameter = new BirParameter { Name = "x", Type = integer,
                SharedCellType = borrowed ? OptionalField<TypeNode>.Of(new TypeNode.Fqn("probe.Cell")) : default };
            return new BirLocalFunction { Id = id, Decl = new BirFunctionDeclaration {
                Params = new[] { parameter }, Body = body(parameter.Binding),
            } };
        }
        IBirStatement CallLocal(string id, IBirExpression argument) =>
            Use(new BirCallLocal { Id = id, Sig = new[] { integer }, Args = new[] { argument } });
        BirLocalFunction Reader(string id = "get") => Local(id, capture => [Use(Read(capture))]);
        BirLocalFunction Writer(string id = "set", bool borrowed = true) => Local(id, capture => [Write(capture)], borrowed);
        Check("assigned by a local function", true, key => Block(Writer(), CallLocal("set", Read(key))));
        Check("local function that is not called", false, _ => Writer());
        Check("local function that only reads", false, key => Block(Reader(), CallLocal("get", Read(key))));
        Check("value argument of a local function", false, key => Block(Writer(borrowed: false), CallLocal("set", Read(key))));
        Check("through two local functions", true, key => Block(
            Local("outer", capture => [CallLocal("inner", Read(capture))]), Writer("inner"), CallLocal("outer", Read(key))));
        Check("through a nested local function", true, key => Block(
            Local("outer", capture => [Writer("inner"), CallLocal("inner", Read(capture))]), CallLocal("outer", Read(key))));
        Check("recursive local function that only reads", false, key => Block(
            Local("get", capture => [CallLocal("get", Read(capture))]), CallLocal("get", Read(key))));
        Check("borrow the other local with the same name", false, _ => {
            var shadow = Declare(); return Block(Writer(), Block(shadow, CallLocal("set", Read(shadow.Binding))));
        });
        Check("local function declared elsewhere", true, key => CallLocal("missing", Read(key)));

        void CheckLowered(string name, bool expected, Func<OptionalField<BirLocalBinding>, IBirStatement> body)
        {
            var parameter = new BirParameter { Name = "x", Type = reference };
            var declaration = Declare();
            var file = new BirFileDeclaration { Methods = new[] {
                new BirFunctionDeclaration { DeclarationId = "lowered", Params = new[] { parameter }, Body = new[] { body(parameter.Binding) } },
                new BirFunctionDeclaration { DeclarationId = "caller", Body = new IBirStatement[] { declaration, Use(new BirCallStatic {
                    Target = BirStaticTarget.Kotlin("lowered"), Method = "lowered", Sig = new TypeNode[] { reference },
                    Args = new IBirExpression[] { Read(declaration.Binding) },
                }) } },
            } };
            if (new LocalWrites(file).Assigns(declaration, file) != expected)
                throw new InvalidOperationException("Local writes disagree with the lowered function: " + name);
        }
        CheckLowered("stores", true, key => Use(new BirByRefStore { Ptr = Read(key), Elem = integer, Value = new BirDefaultValue { Type = integer } }));
        CheckLowered("loads", false, key => Use(new BirByRefLoad { Ptr = Read(key), Elem = integer }));
        CheckLowered("returns the reference", true, key => new BirReturn { Value = Read(key) });

        BirVariable Hold(IBirExpression value) => new() { Name = "held", Type = reference, Init = OptionalField<IBirExpression>.Of(value) };
        BirLocal Held(BirVariable variable) => new() { Binding = variable.Binding, Sty = reference };
        IBirStatement Plan(string kind, IBirExpression bound, IBirExpression call) => Use(new BirCallEvaluation {
            Bindings = new[] { new BirCallBinding { Id = "b0", Kind = kind, Expr = OptionalField<IBirExpression>.Of(bound) } },
            Expr = OptionalField<IBirExpression>.Of(call),
        });
        BirBindingReference Bound() => new() { Id = "b0" };
        IBirExpression CallBound(string id) => new BirCallLocal { Id = id, Sig = new[] { integer }, Args = new IBirExpression[] { Bound() } };
        Check("bound address that is only read", false, key => Block(Reader(), Plan("address", Read(key), CallBound("get"))));
        Check("bound address that is assigned", true, key => Block(Writer(), Plan("address", Read(key), CallBound("set"))));
        Check("bound address with an unknown reader", true, key => Plan("address", Read(key), CallBound("missing")));
        Check("bound address that is kept", true, key => Plan("address", Read(key), Bound()));
        Check("bound value", false, key => Plan("value", Read(key), CallBound("missing")));
        IBirStatement PlanTwice(OptionalField<BirLocalBinding> key, string id) => Use(new BirCallEvaluation {
            Bindings = new[] { new BirCallBinding { Id = "outer", Kind = "address", Expr = Read(key) } },
            Expr = new BirCallEvaluation {
                Bindings = new[] { new BirCallBinding { Id = "b0", Kind = "value", Expr = new BirBindingReference { Id = "outer" } } },
                Expr = OptionalField<IBirExpression>.Of(CallBound(id)),
            },
        });
        Check("address bound twice that is only read", false, key => Block(Reader(), PlanTwice(key, "get")));
        Check("address bound twice that is assigned", true, key => Block(Writer(), PlanTwice(key, "set")));
        Check("address bound twice with an unknown reader", true, key => PlanTwice(key, "missing"));
        Check("held address that is only read", false, key => {
            var held = Hold(new BirByRefOf { Inner = Read(key) }); return Block(held, Use(new BirByRefLoad { Ptr = Held(held), Elem = integer }));
        });
        Check("held address that is assigned", true, key => {
            var held = Hold(new BirByRefOf { Inner = Read(key) });
            return Block(held, Use(new BirByRefStore { Ptr = Held(held), Elem = integer, Value = Read(key) }));
        });
        var pointee = Declare();
        var held = Hold(new BirByRefOf { Inner = Read(pointee.Binding) });
        var forwarded = Hold(Held(held)) with { Name = "forwarded" };
        var indirect = Block(pointee, held, forwarded, Use(new BirByRefStore {
            Ptr = Held(forwarded), Elem = integer, Value = Read(pointee.Binding),
        }));
        var indirectWrites = new LocalWrites(indirect);
        if (!indirectWrites.Assigns(pointee, indirect) || indirectWrites.Assigns(held, indirect)
            || indirectWrites.Assigns(forwarded, indirect))
            throw new InvalidOperationException("Indirect store did not reach the borrowed location, or replaced a pointer slot");
        Check("held address that is kept", true, key => {
            var held = Hold(new BirByRefOf { Inner = Read(key) }); return Block(held, Use(Held(held)));
        });
        Check("held address bound for a call", true, key => {
            var held = Hold(new BirByRefOf { Inner = Read(key) });
            return Block(Writer(), held, Plan("value", Held(held), CallBound("set")));
        });

        var original = Declare();
        var separate = Declare();
        var root = Block(original, Block(separate, Write(separate.Binding)));
        var writes = new LocalWrites(root);
        var before = writes.Assigns(original, root);
        var copy = ExecutableLocalBindings.Instantiate(root);
        var copied = (BirVariable)copy.Body.Value[0];
        copy.Body.Value[1] = Write(copied.Binding);
        if (before || !writes.Assigns(copied, copy) || writes.Assigns(original, root) || !writes.Assigns(separate, root))
            throw new InvalidOperationException("Local writes confused an instance or another equal-looking declaration");
    }
}
