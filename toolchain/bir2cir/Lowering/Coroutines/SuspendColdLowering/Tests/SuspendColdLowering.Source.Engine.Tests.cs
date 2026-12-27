using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    internal static void EngineSourceSelfTest()
    {
        SourceFunGen.EngineSelfTest();
        TypedEscapingFinally.OwnedSelfTest();
    }

    internal sealed partial class SourceFunGen
    {
        // The selected continuation base declarations for fixtures compiling as their owner.
        internal static IBirTypeDeclaration[] TestContinuationBases()
        {
            var completion = new BirParameter {
                Name = "completion", Type = new TypeNode.Nullable(new TypeNode.Fqn(ContinuationFqn, [AnyTn])),
            };
            BirConstructor Row(string owner, string role, bool primary, params BirParameter[] parameters) => new() {
                DeclarationId = owner + ":" + role, Primary = primary, Params = parameters };
            BirClassDefinition Lambda(string name) => new() { Kind = "class", Name = name, Ctors = new[] {
                Row(name, "arity", true, new BirParameter { Name = "arity", Type = IntTn }, completion) } };
            var any = new TypeNode.Nullable(AnyTn);
            var starCompletion = new TypeNode.Fqn(ContinuationFqn, [new TypeNode.Star()]);
            var unitCompletion = new TypeNode.Fqn(ContinuationFqn, [UnitTn]);
            BirFunctionDeclaration Method(string name, string role, TypeNode result, params TypeNode[] parameters) => new() {
                Name = name, DeclarationId = name + ":" + role, Static = false, Ret = result,
                Params = parameters.Select(type => new BirParameter { Type = type }).ToArray(),
            };
            return new IBirTypeDeclaration[] {
                new BirClassDefinition { Kind = "class", Name = BaseContinuationImplFqn,
                    Ctors = new[] { Row(BaseContinuationImplFqn, "completion", true, completion) },
                    Methods = new[] {
                        Method("invokeSuspend", "raw", any, any),
                        Method("invokeSuspendInitial", "initial", any, any),
                        Method("create", "none", unitCompletion, starCompletion),
                        Method("create", "one", unitCompletion, any, starCompletion),
                        Method("create", "many", unitCompletion, new TypeNode.Array(any), starCompletion),
                        Method("create", "non-null", unitCompletion, AnyTn, starCompletion)
                            with { Name = "createNonNull", DeclarationSourceName = "create" },
                        Method("create", "foreign", unitCompletion,
                            new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any") { KotlinAssembly = "Foreign" }), starCompletion),
                        Method("create", "unrelated", unitCompletion, new TypeNode.Fqn("kotlin.String"), starCompletion),
                    } },
                new BirClassDefinition { Kind = "class", Name = ContinuationImplFqn,
                    Ctors = new[] { Row(ContinuationImplFqn, "completion", false, completion) } },
                Lambda(SuspendLambdaFqn), Lambda(RestrictedSuspendLambdaFqn),
            };
        }

        internal static void EngineSelfTest()
        {
            static void Check(bool condition, string reason)
            { if (!condition) throw new InvalidOperationException("Typed suspend engine: " + reason); }
            // A stdlib build owns the continuation bases: machines delegate to
            // their selected constructor rows and override them as local slots.
            using var references = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location }, runtimeStdlibBuild: true);
            var continuationTypes = TestContinuationBases().Append(TestContinuationDeclaration()).ToArray();
            references.SetLocalEmittedTypes(continuationTypes.Select(type => type.Name.Value).ToHashSet(StringComparer.Ordinal));
            references.CaptureCompilerRuntimeDeclarations([new BirFileDeclaration {
                Types = continuationTypes,
            }]);
            using var callSignatures = new ReferencedCallSignatures();
            var method = new BirFunctionDeclaration { Name = "core", Mods = new BirModifiers { Suspend = true },
                Ret = IntTn, SuspendRet = IntTn, SuspendResult = IntTn,
                Params = Array.Empty<BirParameter>(), Body = Array.Empty<IBirStatement>() };
            var owner = new BirClassDefinition { Name = "EngineOwner", Kind = "class", Methods = new[] { method } };
            var file = new BirFileDeclaration { FileClass = "EngineFile", Methods = Array.Empty<BirFunctionDeclaration>(),
                Types = new IBirTypeDeclaration[] { owner } };
            var transitions = new DeclarationTestTransitions();
            var context = new SuspendModuleContext(new[] { file }, references, new HashSet<string>(), false,
                new Dictionary<string, string> { ["kotlin.coroutines.Continuation"] = "ContinuationCarrier" },
                _ => false, null, new Dictionary<string, int[]>(), new Dictionary<string, string>(), transitions, callSignatures.ProjectColdCall);
            context.PrepareStage0();
            SourceFunGen Generator() => new(context, new SourceFunctionInput.Named(file, owner, method, "", []));

            // Construction operands belong to the caller; the donor body remains
            // the nested lambda's frame, even in a suspension-free subtree.
            var generator = Generator();
            var carried = new BirLocalBinding();
            generator.Spill(carried, "carried", IntTn, RoleLocal, "pause");
            var carriedField = generator._spills[carried];
            generator._receiverField = generator.AllocateField(ThisField, generator._selfType, RoleLocal, "pause", outer: true);
            var donorBinding = new BirLocalBinding();
            var donorThis = new BirThis(); var donorLocal = Local(donorBinding);
            var donorReturn = new BirReturn { Value = donorThis };
            var supplied = new BirCast { Type = IntTn, E = Local(carried) };
            var nested = new BirNewSuspendLambda { Arity = 0, SuspendRet = IntTn,
                Params = Array.Empty<BirLambdaParameter>(),
                Captures = new[] { new BirCaptureDescriptor { Name = "carried", Binding = donorBinding, Type = IntTn },
                    new BirCaptureDescriptor { Name = "receiver", Binding = new BirLocalBinding(),
                        Type = new TypeNode.Fqn("EngineOwner"), Outer = true } },
                CapValues = new IBirExpression[] { supplied, new BirThis() },
                Body = new IBirStatement[] { donorReturn, new BirExpressionStatement { Expr = donorLocal } } };
            Check(ReferenceEquals(generator.RewriteNoSpill((BirGraphValue)nested), nested)
                && ReferenceEquals(nested.Body.Value[0], donorReturn) && ReferenceEquals(donorReturn.Value.Value, donorThis)
                && ReferenceEquals(((BirExpressionStatement)nested.Body.Value[1]).Expr.Value, donorLocal)
                && ReferenceEquals(nested.CapValues.Value[0], supplied)
                && supplied.E.Value is BirFieldGet { Name.Value: "carried", LocalFieldDefinition: { } selected }
                && ReferenceEquals(selected, carriedField.LocalFieldDefinition)
                && nested.CapValues.Value[1] is BirFieldGet { Name.Value: ThisField },
                "NoSpill crossed a donor frame or cloned a continuing capture operand");
            var self = generator.StateMachineSelf();
            Check(ReferenceEquals(generator.RewriteNoSpill((BirGraphValue)self), self)
                && generator.RewriteNoSpill((BirGraphValue)new BirThis()) is BirFieldGet { Name.Value: ThisField },
                "authored state-machine self and the enclosing receiver were conflated");

            var from = new BirCallStatic {
                Target = BirStaticTarget.Lowered(new TypeNode.Fqn("EngineFile")),
                Method = "from", Ret = IntTn, Args = Array.Empty<IBirExpression>() };
            var to = new BirCallStatic {
                Target = BirStaticTarget.Lowered(new TypeNode.Fqn("EngineFile")),
                Method = "to", Ret = IntTn, Args = Array.Empty<IBirExpression>() };
            static BirCallStatic Pause() => new() { Target = BirStaticTarget.Lowered(new TypeNode.Fqn("EngineFile")),
            Method = "pause", Ret = IntTn,
                SuspendCall = true, Args = Array.Empty<IBirExpression>() };
            var evaluation = new BirExpressionStatement { Expr = Pause() };
            var loop = new BirFor { Var = "index", From = from, To = to, Step = 1, Cmp = "<",
                Body = new IBirStatement[] { evaluation, new BirContinue() } };
            var otherIndex = Var("index", IntTn, IntConst(0));
            var flattened = generator.FlattenSuspendingLoops(new IBirStatement[] { loop });
            var loopLiveness = SuspendLiveness.Analyze(flattened.Prepend(otherIndex).ToArray());
            Check(flattened[0] is BirVariable { Name.Value: "index" } initial && ReferenceEquals(initial.Init.Value, from)
                && flattened[2] is BirBranchIf { Cond.Value: BirBinaryOperation comparison }
                && initial.Binding.Value == loop.Binding.Value
                && comparison.Lhs.Value is BirLocal indexRead && indexRead.Binding.Value == loop.Binding.Value
                && loopLiveness.LivesAcrossSuspension(loop.Binding.Value)
                && !loopLiveness.LivesAcrossSuspension(otherIndex.Binding.Value)
                && ReferenceEquals(comparison.Rhs.Value, to) && ReferenceEquals(flattened[3], evaluation)
                && flattened[4] is BirGoto next && flattened[5] is BirLabel nextLabel && next.Id.Value == nextLabel.Id.Value,
                "loop normalization changed operand ownership, header order or the continue target");

            var handlerBinding = new BirLocalBinding();
            var handlerRead = Local(handlerBinding);
            var handlerCall = new BirExpressionStatement { Expr = Pause() };
            var ordinary = new BirCatch { ExcType = new TypeNode.Fqn("System.ArgumentException"), Var = "ordinary", Body = Array.Empty<IBirStatement>() };
            var handler = new BirCatch { ExcType = new TypeNode.Fqn("System.Exception"), Var = "caught", Binding = handlerBinding,
                Body = new IBirStatement[] { handlerCall, new BirExpressionStatement { Expr = handlerRead } } };
            var attempt = new BirTry { Body = Array.Empty<IBirStatement>(), Catches = new[] { ordinary, handler } };
            var hoisted = generator.HoistSuspendingCatches(new IBirStatement[] { attempt });
            Check(hoisted[0] is BirVariable recorded
                && ReferenceEquals(hoisted[1], attempt) && ReferenceEquals(attempt.Catches.Value[0], ordinary)
                && !ReferenceEquals(attempt.Catches.Value[1], handler)
                && hoisted[3] is BirVariable { Name.Value: "caught", Init.Value: BirLocal recordedRead } handlerLocal
                && recorded.Binding.Value == recordedRead.Binding.Value
                && handlerLocal.Binding.Value == handlerBinding && handlerRead.Binding.Value == handlerBinding
                && SuspendLiveness.Analyze(hoisted).LivesAcrossSuspension(handlerBinding)
                && ReferenceEquals(hoisted[4], handlerCall),
                "suspending catch normalization lost sibling identity, handler scope or tail ownership");

            var returned = IntConst(42); var cleanup = new BirExpressionStatement { Expr = Pause() };
            var finallyOutput = new List<IBirStatement>();
            generator.EmitSuspendingFinally(new IBirStatement[] { Ret(returned), Goto(900) },
                new IBirStatement[] { cleanup }, default, finallyOutput);
            var protectedTry = finallyOutput.OfType<BirTry>().Single();
            var returnStore = protectedTry.Body.Value.OfType<BirSetLocal>().First();
            Check(ReferenceEquals(returnStore.Value.Value, returned)
                && finallyOutput.Count(statement => ReferenceEquals(statement, cleanup)) == 1
                && Array.IndexOf(finallyOutput.ToArray(), cleanup) > finallyOutput.IndexOf(protectedTry)
                && finallyOutput.OfType<BirGoto>().Any(jump => jump.Id.Value == 900),
                "finally routing duplicated a return/cleanup operand or lost an outgoing completion");

            // Once the call has returned COROUTINE_SUSPENDED, another thread may own the machine.
            var suspended = new List<IBirStatement>();
            var guarded = Generator(); guarded._needSuspendGuard = true;
            guarded.EmitSuspensionMerge(suspended, 1);
            Check(suspended.OfType<BirSetLocal>().Any(store => store.Binding.Value == guarded._suspending)
                && !suspended.Any(statement => SourceAny((BirGraphValue)statement, node => node is BirSetField)),
                "a suspending invocation changed the machine it had already handed over");

            var namedMachine = generator.SmType(Array.Empty<IBirStatement>());
            var invokeSuspend = namedMachine.Methods.Value.Single(method => method.Name.Value == "invokeSuspend");
            var entry = generator.ColdEntrySm();
            var stateLocal = (BirVariable)entry.Body.Value[0];
            var firstAllocation = stateLocal.Init.Value;
            Check(namedMachine.Ctors.Value.Length == 1
                && firstAllocation is BirNew { LocalCtorIndex: { HasValue: true, Value: 0 }, Type.Value: TypeNode.Fqn entryOwner }
                && entryOwner.Name == namedMachine.Name.Value,
                "named entry did not select its generated machine constructor");
            Check(invokeSuspend.ClrBaseImpls.Value.Single().LocalOverrideTarget == "invokeSuspend:raw"
                && entry.Body.Value[1] is BirReturn { Value.Value: BirCallInstance dispatch }
                && dispatch.DeclarationId.OrDefault() == "invokeSuspendInitial:initial"
                && dispatch.Recv.Value is BirLocal selectedState && selectedState.Binding.Value == stateLocal.Binding.Value
                && !dispatch.Virtual.Value
                && dispatch.Args.Value.Single() is BirConstant { Value.Value: BirLiteral.NullLiteral },
                "named entry did not pass the allocated state and raw null to the selected initial entry");

            // A no-suspension lambda still has a real SM/create protocol. Each
            // actual donor body moves once; object ABI stores use typed casts.
            foreach (var (arity, restricted) in new[] { (0, false), (1, false), (2, false), (2, true) })
            {
                var result = Ret(IntConst(arity));
                var parameters = Enumerable.Range(0, arity).Select(index => new BirLambdaParameter { Name = "p" + index, Type = IntTn }).ToArray();
                var lambda = new BirNewSuspendLambda { Arity = arity, Params = parameters, Captures = Array.Empty<BirCaptureDescriptor>(),
                    SuspendRet = IntTn, Body = new IBirStatement[] { result } };
                var input = new SourceFunctionInput.Lambda(file, null, lambda,
                    "EngineLambda" + arity + (restricted ? "Restricted" : ""), [], 0, restricted);
                var built = new SourceFunGen(context, input).Build();
                var machine = (BirClassDefinition)built.Types.Single();
                var invoke = machine.Methods.Value.Single(candidate => candidate.Name.Value == "invokeSuspend");
                var create = machine.Methods.Value.Single(candidate => candidate.Name.Value == "create");
                var allocation = arity == 0 ? ((BirReturn)create.Body.Value[0]).Value.Value
                    : ((BirVariable)create.Body.Value[0]).Init.Value;
                Check(machine.Ctors.Value.Length == 1
                    && allocation is BirNew { LocalCtorIndex: { HasValue: true, Value: 0 }, Type.Value: TypeNode.Fqn createOwner }
                    && createOwner.Name == machine.Name.Value,
                    "lambda create did not select its generated machine constructor");
                Check(lambda.Body.Value.Length == 0 && ReferenceEquals(invoke.Body.Value[1], result)
                    && machine.Fields.Value.Select(field => field.Name.Value).SequenceEqual(
                        new[] { StateLabelField }.Concat(parameters.Select(parameter => parameter.Name.Value)))
                    && create.Params.Value.Length == (arity == 0 ? 1 : 2)
                    && machine.Base.Value is TypeNode.Fqn baseType
                    && baseType.Name == (restricted ? RestrictedSuspendLambdaFqn : SuspendLambdaFqn)
                    && create.ClrBaseImpls.Value.Single().LocalOverrideTarget
                        == (arity == 0 ? "create:none" : arity == 1 ? "create:one" : "create:many")
                    && machine.Ctors.Value[0].ThisArgs.IsPresent
                    && !machine.Ctors.Value[0].ThisArgs.HasValue,
                    "lambda body move, field order, create arity, local base slot or explicit null changed");
                if (arity > 0)
                {
                    var stores = create.Body.Value.OfType<BirSetField>().ToArray();
                    var parameterFields = machine.Fields.Value.Skip(1).ToArray();
                    Check(stores.Length == arity && stores.Zip(parameterFields).All(pair =>
                        pair.First.Value.Value is BirCast && pair.First.LocalFieldDefinition is { } target
                        && ReferenceEquals(target, pair.Second.LocalFieldDefinition)),
                        "lambda object ABI parameter stores lost their declared storage casts or FieldDefs");
                }
            }

            var methodVariable = new TypeNode.Tv("method", 1);
            var donor = new BirVariable { Name = "donor", Type = methodVariable };
            var captureValue = new BirDefaultValue { Type = methodVariable };
            var frame = new BirNewSuspendLambda { _suspendDeclarationTypeArgs = new TypeNode[] { methodVariable },
                TypeArgs = new TypeNode[] { methodVariable }, CapValues = new IBirExpression[] { captureValue },
                Body = new IBirStatement[] { donor } };
            RebindMethodTypeVariablesToSm(frame, 2);
            Check(frame.TypeArgs.Value[0] is TypeNode.Tv { Scope: "type", I: 3 }
                && captureValue.Type.Value is TypeNode.Tv { Scope: "type", I: 3 }
                && ReferenceEquals(frame.Body.Value[0], donor) && donor.Type.Value == methodVariable
                && frame._suspendDeclarationTypeArgs.Value[0] == methodVariable,
                "SM frame rebind changed a donor declaration instead of construction-only fields");

            var calleeVariable = new TypeNode.Tv("method", 0);
            var declaring = new TypeNode.Fqn("Referenced.Owner`1", new TypeNode[] { methodVariable });
            var reference = new BirMemberReference {
                Kind = "method", Assembly = "Producer", DeclaringType = declaring, Name = "Read",
                GenericArity = 1, CallingConvention = "static",
                ParameterTypes = new TypeNode[] { calleeVariable }, ReturnType = calleeVariable,
            };
            var linked = new BirCallStatic {
                Target = BirStaticTarget.Lowered(declaring with { Assembly = "Producer" }).WithAwaitResult(calleeVariable).WithMemberRef(reference),
                Method = "Read",
                TypeArgs = new TypeNode[] { methodVariable }, Ret = methodVariable,
            };
            RebindMethodTypeVariablesToSm(linked, 2);
            var stored = new TypeNode.Tv("type", 3);
            Check(linked.TypeArgs.Value.Single() == stored && linked.Ret.Value == stored && linked.AwaitResult.Value == calleeVariable
                && reference.DeclaringType.Value == declaring with { Args = new TypeNode[] { stored } }
                && reference.ParameterTypes.Value.Single() == calleeVariable && reference.ReturnType.Value == calleeVariable,
                "SM frame rebind changed an exact MemberRef's declaration signature or lost its caller instantiation");

            var parameter = new BirLambdaParameter { Name = "native", Type = AnyTn };
            var use = Local(parameter.Binding.Value);
            var native = new BirCallStatic { Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Native")), Method = "Write",
                Sig = new TypeNode[] { new TypeNode.ByRef(IntTn) }, Args = new IBirExpression[] { new BirByRefOf { Inner = use } } };
            var nativeBody = new List<IBirStatement> { new BirExpressionStatement { Expr = native } };
            TypedPhysicalValueCoercion.AllocateNativeLocals(nativeBody.Cast<BirGraphValue>(),
                new BirGraphValue[] { parameter }, nativeBody);
            Check(parameter.Type.Value == AnyTn && nativeBody[0] is BirVariable { Type.Value: var nativeType, Init.Value: BirLocal source } nativeSlot
                && source.Binding.Value == parameter.Binding.Value && nativeType == IntTn
                && ReferenceEquals(((BirByRefOf)native.Args.Value[0]).Inner.Value, use) && use.Binding.Value == nativeSlot.Binding.Value,
                "actual lambda parameter storage was fabricated, cloned or selected by another allocator");
            Console.WriteLine("[typed suspend engine] self-test OK (capture frames, owning normalization, finally routes, SM/create ABI, shared native storage)");
        }
    }
}
