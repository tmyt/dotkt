using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendLiveness
{
    internal static void SourceSelfTest()
    {
        static void Check(bool value, string reason)
        { if (!value) throw new InvalidOperationException("Typed suspend liveness: " + reason); }
        static BirLocal Read(BirLocalBinding binding) => new() { Binding = binding };
        static BirLocal ReadVar(BirVariable variable) => Read(variable.Binding.Value);
        static BirConstant Number() => new() { Type = new TypeNode.Fqn("kotlin.Int"), Value = new BirLiteral.IntegerLiteral(1) };
        static BirConstant Boolean() => new() { Type = new TypeNode.Fqn("kotlin.Boolean"), Value = new BirLiteral.BooleanLiteral(true) };
        static BirVariable Declare(string name) => new() { Name = name, Type = new TypeNode.Fqn("kotlin.Int"), Init = Number() };
        static BirCallStatic Suspend(string name) => new() { Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Tests.Suspend")),
        Method = name,
            SuspendCall = true, Ret = new TypeNode.Fqn("kotlin.Int"), Args = Array.Empty<IBirExpression>() };
        static BirExpressionStatement Eval(IBirExpression expression) => new() { Expr = OptionalField<IBirExpression>.Of(expression) };
        static BirSetLocal Set(BirVariable variable, IBirExpression value) =>
            new() { Binding = variable.Binding, Value = OptionalField<IBirExpression>.Of(value) };

        // Field minting consumes the original declaration order/type/role. The
        // verdict is path liveness, not a lexical declared-before/read-after span.
        var first = Declare("live"); first.Role = "the receiver of `read`";
        var dead = Declare("dead");
        IBirStatement[] body = { first, dead, Eval(ReadVar(dead)), Eval(Suspend("first")), Eval(ReadVar(first)),
            Set(first, Number()), Eval(Suspend("second")), Eval(ReadVar(first)) };
        var original = body.ToArray();
        var result = Analyze(body);
        Check(result.DeclaredVars.Select(variable => variable.Name).SequenceEqual(new[] { "live", "dead" })
            && ReferenceEquals(result.DeclaredVars[0].Type, first.Type.Value)
            && result.DeclaredVars[0].Role == first.Role.Value
            && result.LivesAcrossSuspension(first.Binding.Value) && result.FirstSuspensionAcross(first.Binding.Value) == "first"
            && !result.LivesAcrossSuspension(dead.Binding.Value) && result.FirstSuspensionAcross(dead.Binding.Value) == null
            && !result.LivesAcrossSuspension(null) && result.FirstSuspensionAcross(null) == null
            && body.SequenceEqual(original, ReferenceEqualityComparer.Instance), "declaration facts/order or first live suspension changed");

        var iteration = Declare("iteration");
        var carried = Declare("carried");
        var flat = Analyze(new IBirStatement[] { iteration, carried, new BirLabel { Id = 10 },
            Set(iteration, Number()), Eval(ReadVar(iteration)), Eval(Suspend("loop")), Eval(ReadVar(carried)),
            new BirBranchIf { Id = 10, Cond = Boolean() } });
        Check(!flat.LivesAcrossSuspension(iteration.Binding.Value) && flat.FirstSuspensionAcross(carried.Binding.Value) == "loop",
            "a normalized backedge confused per-iteration values with carried values");

        var operand = Declare("operand");
        var deferred = Analyze(new IBirStatement[] { operand,
            Eval(new BirBinaryOperation { Op = "+", Lhs = ReadVar(operand), Rhs = Suspend("rhs") }) });
        Check(deferred.FirstSuspensionAcross(operand.Binding.Value) == "rhs", "the residual post-resume expression lost its local read");
        var loadTarget = Declare("loadTarget");
        var storeTarget = Declare("storeTarget");
        var indirect = Analyze(new IBirStatement[] { loadTarget,
            Eval(Suspend("beforeLoad")), Eval(new BirByRefLoad {
                Ptr = new BirByRefOf { Inner = ReadVar(loadTarget) }, Elem = new TypeNode.Fqn("kotlin.Int"),
            }), storeTarget, Eval(new BirByRefStore {
                Ptr = new BirByRefOf { Inner = ReadVar(storeTarget) }, Elem = new TypeNode.Fqn("kotlin.Int"), Value = Suspend("storeValue"),
            }),
        });
        Check(indirect.FirstSuspensionAcross(loadTarget.Binding.Value) == "beforeLoad"
            && indirect.FirstSuspensionAcross(storeTarget.Binding.Value) == "storeValue", "an indirect load or store lost the reads in its pointer expression");
        var argument = Declare("argument");
        var nested = Analyze(new IBirStatement[] { argument, Eval(new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Tests.Suspend")),
            Method = "outer", Ret = new TypeNode.Fqn("kotlin.Int"), SuspendCall = true,
            Args = new IBirExpression[] { ReadVar(argument), Suspend("inner") } }) });
        Check(nested.FirstSuspensionAcross(argument.Binding.Value) == "inner", "nested suspension operands were consumed on the wrong side of resume");

        var branch = Declare("branch");
        var branches = Analyze(new IBirStatement[] { branch, Eval(Suspend("beforeBranch")),
            new BirIf { Branches = new[] {
                new BirBranch { Cond = Boolean(), Body = new IBirStatement[] { Set(branch, Number()) } },
                new BirBranch { Else = true, Body = new IBirStatement[] { Eval(ReadVar(branch)) } },
            } } });
        Check(branches.FirstSuspensionAcross(branch.Binding.Value) == "beforeBranch", "one branch's write killed another branch's read");
        var unreachable = Declare("unreachable");
        var stopped = Analyze(new IBirStatement[] { unreachable, Eval(Suspend("stop")),
            new BirReturn { Value = Number() }, Eval(ReadVar(unreachable)) });
        Check(!stopped.LivesAcrossSuspension(unreachable.Binding.Value), "return control flow fell through into unreachable reads");
        var jumped = Declare("jumped");
        var jump = Analyze(new IBirStatement[] { jumped, Eval(Suspend("beforeJump")),
            Eval(new BirValueBlock { Stmts = new IBirStatement[] { new BirGoto { Id = 77 }, Set(jumped, Number()) }, Result = Number() }),
            new BirLabel { Id = 77 }, Eval(ReadVar(jumped)) });
        Check(jump.FirstSuspensionAcross(jumped.Binding.Value) == "beforeJump", "a nested expression goto lost its actual CFG target");

        var assignment = Declare("assignment");
        var finallyValue = Declare("finallyValue");
        var caught = new BirLocalBinding();
        var exceptional = Analyze(new IBirStatement[] { assignment, finallyValue,
            new BirTry { Body = new IBirStatement[] { Set(assignment, Suspend("assign")) },
                Catches = new[] { new BirCatch { Var = "assignment", Binding = caught, ExcType = new TypeNode.Fqn("kotlin.Throwable"),
                    Body = new IBirStatement[] { Eval(Read(caught)), Eval(ReadVar(assignment)) } } },
                Finally = new IBirStatement[] { Eval(ReadVar(finallyValue)) } } });
        Check(exceptional.FirstSuspensionAcross(assignment.Binding.Value) == "assign"
            && exceptional.FirstSuspensionAcross(finallyValue.Binding.Value) == "assign", "an exceptional predecessor was killed by a write or colliding catch binder");
        var handlerValue = Declare("handlerValue");
        var eventless = Analyze(new IBirStatement[] { handlerValue, Eval(Suspend("beforeTry")),
            new BirTry { Body = new IBirStatement[] { Eval(new BirCallStatic {
                Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Tests.Ordinary")),
                Method = "eventless", Ret = new TypeNode.Fqn("kotlin.Unit"), Args = Array.Empty<IBirExpression>() }) },
                Catches = new[] { new BirCatch { Var = "error", ExcType = new TypeNode.Fqn("kotlin.Throwable"),
                    Body = new IBirStatement[] { Eval(ReadVar(handlerValue)) } } } } });
        Check(eventless.FirstSuspensionAcross(handlerValue.Binding.Value) == "beforeTry", "an eventless protected region lost its handler edge");

        var unused = Declare("captured");
        var saved = Declare("captured");
        var inner = new BirLocalBinding();
        var lambda = new BirNewSuspendLambda { Arity = 0,
            Captures = new[] { new BirCaptureDescriptor { Name = "captured", Binding = inner, Type = new TypeNode.Fqn("kotlin.Int") },
                new BirCaptureDescriptor { Name = "inner", Binding = new BirLocalBinding(), Type = new TypeNode.Fqn("kotlin.Int") } },
            CapValues = new IBirExpression[] { new BirValueBlock { Stmts = new IBirStatement[] { Declare("captureLocal") },
                Result = Suspend("capture") }, ReadVar(saved) },
            Params = Array.Empty<BirLambdaParameter>(), SuspendRet = new TypeNode.Fqn("kotlin.Int"),
            Body = new IBirStatement[] { Declare("foreignLocal"), Eval(Suspend("foreign")), Eval(Read(inner)) } };
        var captured = Analyze(new IBirStatement[] { unused, saved, Eval(lambda) });
        Check(captured.DeclaredVars.Select(variable => variable.Name).SequenceEqual(new[] { "captured", "captured", "captureLocal" })
            && captured.FirstSuspensionAcross(saved.Binding.Value) == "capture" && !captured.LivesAcrossSuspension(unused.Binding.Value)
            && SourceHasSuspension(lambda, true) && !SourceHasSuspension(lambda, false),
            "other-frame bodies, overridden capture slots or capture declaration order leaked into enclosing liveness");
        var deferredCapture = Declare("deferredCapture");
        var closure = Analyze(new IBirStatement[] { deferredCapture, Eval(new BirNewClosure {
            ClosureType = new TypeNode.Fqn("Tests.Closure"), Captures = new IBirExpression[] { ReadVar(deferredCapture), Suspend("laterCapture") } }) });
        Check(closure.FirstSuspensionAcross(deferredCapture.Binding.Value) == "laterCapture", "capture reads were not deferred past a sibling capture suspension");

        var header = Declare("header"); header.Type = new TypeNode.Fqn("kotlin.Boolean"); header.Init = Boolean();
        // Analyze consumes the normalized body: a surviving structured loop is
        // suspension-free. Its header is needed after the preceding resume,
        // while each iteration defines its own value before the backedge read.
        var perIteration = Declare("perIteration");
        var structured = Analyze(new IBirStatement[] { header, perIteration, Eval(Suspend("structured")),
            new BirWhile { Label = "loop", Cond = ReadVar(header), Body = new IBirStatement[] {
                Set(perIteration, Number()), Eval(ReadVar(perIteration)),
                new BirContinue { Label = "loop" },
            } } });
        Check(structured.FirstSuspensionAcross(header.Binding.Value) == "structured" && !structured.LivesAcrossSuspension(perIteration.Binding.Value),
            "structured-loop headers/backedges or continuing-loop scope changed");

        // Ordinary loops and SAM construction are not separate callable frames.
        BirGraphNode[] otherFrames = { new BirNewClosure(), new BirNewDelegate(), new BirInlineLambda(), new BirNewSuspendLambda() };
        Check(otherFrames.All(SuspendColdLowering.IsSourceOtherFrame)
            && !SuspendColdLowering.IsSourceOtherFrame(new BirWhile())
            && !SuspendColdLowering.IsSourceOtherFrame(new BirNewSam()), "shared concrete frame classifier lost the existing partition");
        Console.WriteLine("[typed suspend liveness] self-test OK (declaration facts, CFG/backedges, deferred operands, exceptional edges, capture/frame scopes)");
    }
}
