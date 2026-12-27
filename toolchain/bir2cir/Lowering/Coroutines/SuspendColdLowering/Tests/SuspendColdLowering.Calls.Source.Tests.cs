using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    internal static BirInterfaceDefinition TestContinuationDeclaration() => new() {
        Name = ContinuationFqn,
        TypeParams = new[] { new BirTypeParameter { Name = "T" } },
        Methods = new[] { new BirFunctionDeclaration {
            Name = "resumeWith", DeclarationId = "test-continuation-resume", Static = false,
            Params = new[] { new BirParameter {
                Name = "result", Type = new TypeNode.Fqn("kotlin.Result", [new TypeNode.Tv("type", 0)]),
            } }, Ret = new TypeNode.Fqn("kotlin.Unit"),
        } },
    };

    internal static void CallsSourceSelfTest()
    {
        SourceFunGen.ColdCallFrameSelfTest();
        var localCompletion = new TypeNode.Fqn(ContinuationFqn, [AnyTn]);
        var localCarrier = new TypeNode.Fqn("ContinuationCarrier");
        using var references = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location }, runtimeStdlibBuild: true);
        ReferenceMetadataIndex.AddPrimitiveTestAliases(references);
        references.AsFixtureCompileStdlib("test-primitive-aliases");
        var runtimeTypes = new HashSet<string> { ContinuationFqn, BaseContinuationImplFqn, ContinuationImplFqn, "kotlin.Result" };
        references.SetLocalEmittedTypes(runtimeTypes);
        references.CaptureCompilerRuntimeDeclarations([new BirFileDeclaration {
            Types = new IBirTypeDeclaration[] { TestContinuationDeclaration(),
                SourceFunGen.TestContinuationBases().Single(type => type.Name.Value == BaseContinuationImplFqn), new BirClassDefinition {
                Name = ContinuationImplFqn,
                Methods = new[] {
                    new BirFunctionDeclaration {
                        Name = "intercepted", PropertyName = "intercepted", PropertyAccessor = "get",
                        DeclarationId = "intercepted-getter", Static = false, Vis = "private",
                        Params = Array.Empty<BirParameter>(), Ret = localCompletion,
                    },
                    new BirFunctionDeclaration {
                        Name = "intercepted", DeclarationId = "continuation-intercepted", Static = false,
                        Params = Array.Empty<BirParameter>(), Ret = localCompletion,
                    },
                },
                Ctors = new[] {
                    new BirConstructor { Primary = true, DeclarationId = "continuation-primary" },
                    new BirConstructor { Primary = false, DeclarationId = "continuation-completion" },
                },
            } },
        }]);
        using var callSignatures = new ReferencedCallSignatures();
        var integer = new TypeNode.Fqn("kotlin.Int");
        var text = new TypeNode.Fqn("kotlin.String");
        var any = new TypeNode.Fqn("kotlin.Any");
        void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Typed suspend calls: " + message); }
        BirFunctionDeclaration Caller(IBirExpression expression) => new() {
            Name = "caller", Mods = new BirModifiers { Suspend = true }, SuspendRet = text, SuspendResult = text,
            Ret = text, Params = Array.Empty<BirParameter>(), Body = new IBirStatement[] { new BirReturn { Value = SourceOperandField(expression) } },
        };
        SuspendModuleContext Context(BirFileDeclaration file, SourceDeclarationSignatures signatures = null) => new(
            new[] { file }, references, runtimeTypes, false,
            new Dictionary<string, string> { [ContinuationFqn] = localCarrier.Name },
            _ => false, signatures, null, null, new DeclarationTestTransitions { Bindings = new CurrentDeclarationBindings([file]) }, callSignatures.ProjectColdCall,
            id => id == "stdlib-intrinsic" ? new(IntrinsicsKtFqn, "suspendCoroutineUninterceptedOrReturn", 1, true) : null);

        var methodParameter = new BirTypeParameter { Name = "M" };
        var hotTarget = new MethodDefinitionIdentity();
        var selected = new BirCallInstance { Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("Base"), "selected-work"), Method = "work", SuspendCall = true,
            LocalMethodDefinition = hotTarget,
            Recv = new BirThis(), Virtual = false, Super = true, Sty = text, Ret = any,
            Args = new IBirExpression[] { new BirConstant { Type = text, Value = new BirLiteral.TextLiteral("value") },
                new BirDefaultValue { Type = KotlinRuntimeTypeWitness.StorageType(references) } }, NullableWitnessCount = 1,
            Sig = new TypeNode[] { any, KotlinRuntimeTypeWitness.StorageType(references) },
            CalleeParams = new TypeNode[] { text }, TypeArgs = new TypeNode[] { integer },
            MemberMethodTypeParams = new[] { methodParameter }, _exactExistentialBridgeOwnerCall = true, ClrOwnerResolved = true };
        var caller = Caller(selected);
        var owner = new BirClassDefinition { Name = "Caller", Kind = "class", Methods = new[] { caller } };
        var file = new BirFileDeclaration { FileClass = "CallerKt", Types = new IBirTypeDeclaration[] { owner } };
        var module = Context(file);
        module.PrepareStage0();
        var retainedBody = caller.Body.Value;
        var retainedStatement = retainedBody.Single();
        var output = new SourceFunGen(module, new SourceFunctionInput.Named(file, owner, caller, "", [])).Build();
        var calls = new List<BirCallInstance>();
        ((BirGraphValue)output.Types.Single()).Visit(node => { if (node is BirCallInstance call) calls.Add(call); });
        var cold = calls.Single(call => call.Method.OrDefault() == "work$dotkt_suspend");
        Require(!ReferenceEquals(cold.LocalMethodDefinition, hotTarget)
            && ReferenceEquals(cold.LocalMethodDefinition, module.ColdDefinitionOf(hotTarget)),
            "suspend call did not select the corresponding cold definition");
        Require(cold.DeclarationId.Value == "selected-work|cold" && cold.Super.Value && !cold.Virtual.Value
            && cold.ClrOwnerResolved.Value && cold._exactExistentialBridgeOwnerCall.Value,
            "selected declaration/nonvirtual exact bridge dispatch was not carried to its cold call");
        TypeNode[] coldSignature = [text, KotlinRuntimeTypeWitness.StorageType(references), localCarrier];
        Require(cold.Args.Value.Length == coldSignature.Length
            && cold.Sig.Value.SequenceEqual(coldSignature) && cold.CalleeParams.Value.SequenceEqual(coldSignature)
            && !ReferenceEquals(cold.Sig.Value, cold.CalleeParams.Value)
            && cold.MemberMethodTypeParams.Value[0].Name.Value == "M"
            && !ReferenceEquals(cold.MemberMethodTypeParams.Value[0], methodParameter),
            "selected physical signature/frame snapshot lost witness, completion or independent metadata");
        var machine = (BirClassDefinition)output.Types.Single();
        Require(machine.Base.Value is TypeNode.Fqn { Name: ContinuationImplFqn, DeclarationAssembly: null }
            && machine.Ctors.Value.Single().DelegationDeclarationId.OrDefault() == "continuation-completion",
            "named state machine did not use its runtime's completion-only constructor declaration");
        Require(machine.Fields.Value.Single(field => field.Name.Value == "__aw$1").Type.Value == text,
            "awaited instantiated result type changed");
        // This fixture emits ContinuationImpl locally, so the runtime original
        // remains live and AcquireBody must report an independent executable birth.
        Require(ReferenceEquals(caller.Body.Value, retainedBody)
            && ReferenceEquals(caller.Body.Value.Single(), retainedStatement)
            && ReferenceEquals(((BirReturn)retainedStatement).Value.Value, selected),
            "retained runtime source body was moved or mutated");
        Require(((DeclarationTestTransitions)module.Transitions).Cloned.Any(node => ReferenceEquals(node, retainedStatement))
            && !ReferenceEquals(cold, selected),
            "retained runtime body did not use a reported independent executable copy");

        var missing = Caller(selected with { Target = selected.Target.ConsumeDeclaration(), LocalMethodDefinition = null });
        var unlinkedOwner = owner with { Methods = new[] { missing } };
        var unlinked = file with { Types = new IBirTypeDeclaration[] { unlinkedOwner } };
        var unlinkedModule = Context(unlinked);
        unlinkedModule.PrepareStage0();
        try
        {
            new SourceFunGen(unlinkedModule, new SourceFunctionInput.Named(unlinked, unlinkedOwner, missing, "", [])).Build();
            throw new InvalidOperationException("Cold target was derived from a bare method spelling");
        }
        catch (InvalidOperationException e) when (e.Message.Contains("no selected hot declaration")) { }

        // Real core-library awaitable metadata supplies the pattern. The Kotlin
        // Result helper is an actual local declaration captured by the same source
        // signature authority, not a fabricated reflected MethodDef.
        // The bridge carries dll2klib's selection; this fixture selects the same Task<T> members exactly.
        var taskDefinition = references.CoreType("System.Threading.Tasks.Task`1");
        var task = ReferenceMetadataIndex.ClrDefinitionType(taskDefinition) with { Args = new TypeNode[] { integer } };
        MethodInfo Declared(Type owner, string name, Func<MethodInfo, bool> shape) => owner
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Single(method => method.Name == name && shape(method));
        AwaitSlot Slot(MethodInfo method) => new(ReferenceMetadataIndex.ClrDefinitionType(method.DeclaringType),
            references.NativeMethodKeyOf(method));
        AwaitChain Chain(MethodInfo getAwaiter)
        {
            var awaiter = getAwaiter.ReturnType.IsGenericType ? getAwaiter.ReturnType.GetGenericTypeDefinition() : getAwaiter.ReturnType;
            return new AwaitChain(Slot(getAwaiter), Slot(Declared(awaiter, "get_IsCompleted", _ => true)),
                Slot(Declared(references.CoreType("System.Runtime.CompilerServices.INotifyCompletion"), "OnCompleted", _ => true)),
                Slot(Declared(awaiter, "GetResult", _ => true)));
        }
        var configureAwait = Declared(taskDefinition, "ConfigureAwait",
            method => method.GetParameters() is [{ ParameterType.FullName: "System.Boolean" }]);
        var configuredDefinition = configureAwait.ReturnType.GetGenericTypeDefinition();
        var configuredChain = Chain(Declared(configuredDefinition, "GetAwaiter", _ => true));
        configuredChain = configuredChain with { GetAwaiter = configuredChain.GetAwaiter with {
            Owner = configuredChain.GetAwaiter.Owner with { Args = [new TypeNode.Tv("type", 0)] },
        } };
        var protocol = new AwaitProtocol(Chain(Declared(taskDefinition, "GetAwaiter", method => method.GetParameters().Length == 0)),
            Slot(configureAwait), configuredChain);
        var taskParameter = new BirParameter { Name = "task", Type = task };
        var awaitMarker = new BirCallInstance { Target = BirInstanceTarget.Await(task, protocol.Encode(), new TypeNode.Tv("type", 0)), Method = "await", SuspendCall = true,
            Sty = integer, Ret = integer,
            Recv = new BirLocal { Binding = taskParameter.Binding, Sty = task }, Args = new IBirExpression[] {
                new BirCallStatic { Method = "captureContext", Target = BirStaticTarget.Kotlin("capture-context"), SuspendCall = true,
                    Ret = BoolTn, Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>() },
            } };
        caller = Caller(awaitMarker); caller.SuspendRet = integer; caller.SuspendResult = integer; caller.Ret = integer;
        caller.Params = new[] { taskParameter };
        owner = new BirClassDefinition { Name = "Caller", Kind = "class", Methods = new[] { caller } };
        var resultVariable = new TypeNode.Tv("method", 0);
        var helper = new BirFunctionDeclaration { Name = "success", Static = true, DeclarationId = "result-success",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Params = new[] { new BirParameter { Name = "value", Type = resultVariable } },
            Ret = new TypeNode.Fqn("kotlin.Result", new TypeNode[] { resultVariable }), Body = Array.Empty<IBirStatement>() };
        file = new BirFileDeclaration { FileClass = "CallerKt", Types = new IBirTypeDeclaration[] {
            owner, new BirClassDefinition { Name = "kotlin.Result", Kind = "class", Methods = new[] { helper } },
        }, Methods = new[] { new BirFunctionDeclaration { Name = "captureContext", DeclarationId = "capture-context", Static = true,
            Mods = new BirModifiers { Suspend = true }, Params = Array.Empty<BirParameter>(), Ret = BoolTn,
            SuspendRet = BoolTn, SuspendResult = BoolTn, Body = Array.Empty<IBirStatement>() } } };
        var signatures = new SourceDeclarationSignatures();
        file = signatures.Capture(new[] { file })[0];
        callSignatures.Capture(file);
        owner = (BirClassDefinition)file.Types.Value[0]; caller = owner.Methods.Value[0];
        module = Context(file, signatures); module.PrepareStage0();
        output = new SourceFunGen(module, new SourceFunctionInput.Named(file, owner, caller, "", [])).Build();
        machine = (BirClassDefinition)output.Types.Single();
        BirCallStatic configuredCold = null;
        machine.Visit(node => {
            if (node is BirCallStatic call && call.Method.OrDefault() == "captureContext$dotkt_suspend") configuredCold = call;
        });
        Require(configuredCold?.DeclarationId.OrDefault() == "capture-context|cold"
            && callSignatures.Read(configuredCold) is [var completion]
            && TypeNodeDataEquality.Equal(completion, localCarrier),
            "the cold call snapshot did not append the selected physical completion slot");
        Require(TypeNodeDataEquality.Equal(machine.Fields.Value.Single(field => field.Name.Value == "__awaitable$1").Type.Value, task)
            && machine.Fields.Value.Single(field => field.Name.Value == "__awval$2").Type.Value == integer,
            "captureContext suspension lost the earlier awaitable or closed result type");
        var native = new List<BirNativeInstance>();
        var completionCalls = new List<BirConstrainedCall>();
        ((BirGraphValue)machine).Visit(node => {
            if (node is BirNativeInstance call) native.Add(call);
            if (node is BirConstrainedCall constrained && constrained.Method.OrDefault() == "OnCompleted")
                completionCalls.Add(constrained);
        });
        Require(native.Count(call => call.Method.OrDefault() == "ConfigureAwait") == 1
            && !native.Any(call => call.Method.OrDefault() == "OnCompleted")
            && native.Count(call => call.Method.OrDefault() == "GetResult") == 1
            && native.All(call => call.NativeMethodKey.HasValue || call.MemberRef.HasValue)
            && completionCalls is [var completionCall] && completionCall.Iface.Value == protocol.Configured.OnCompleted.Owner
            && completionCall.NativeMethodKey.OrDefault() == protocol.Configured.OnCompleted.MethodKey
            && machine.Methods.Value.Count(method => method.Name.OrDefault() == "$awaitOnDone$2") == 1,
            "await pattern/callback emission duplicated, omitted or unkeyed a physical call");
        var callback = machine.Methods.Value.Single(method => method.Name.OrDefault() == "$awaitOnDone$2");
        var registration = completionCalls.Single();
        Require(registration.Args.Value.Single() is BirNewBoundDelegate boundCallback
            && callback.LocalMethodDefinition != null
            && ReferenceEquals(boundCallback.LocalMethodDefinition, callback.LocalMethodDefinition),
            "await registration did not keep the generated callback declaration");
        BirCallStatic success = null;
        BirCallInstance intercepted = null, resume = null;
        callback.Visit(node => {
            if (node is BirCallStatic call && call.Method.OrDefault() == "success") success = call;
            if (node is BirCallInstance instance && instance.Method.OrDefault() == "intercepted") intercepted = instance;
            if (node is BirCallInstance resumeCall && resumeCall.Method.OrDefault() == "resumeWith") resume = resumeCall;
        });
        Require(success?.DeclarationId.OrDefault() == "result-success" && success.TypeArgs.Value.Length == 1
            && intercepted?.DeclarationId.OrDefault() == "continuation-intercepted"
            && resume?.DeclarationId.OrDefault() == "test-continuation-resume",
            "await callback bypassed the shared selected authored-helper authority");

        var captured = new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(9) };
        var storage = new BirFieldDeclaration { Name = "captured", Type = new TypeNode.Tv("type", 0) };
        var originalReturn = new BirReturn { Value = LocalFieldDefinitions.Select(new BirFieldGet {
            OwnerType = new TypeNode.Fqn("IntrinsicBlock"), Recv = new BirThis(), Name = "beforeRename",
            Ret = new TypeNode.Tv("type", 0) }, storage) };
        var invoke = new BirFunctionDeclaration { Name = "invoke", Static = false, Ret = any,
            Params = new[] { new BirParameter { Name = "continuation", Type = new TypeNode.Fqn(ContinuationFqn, new TypeNode[] { integer }) } },
            Body = new IBirStatement[] { originalReturn } };
        var closure = new BirClassDefinition { Name = "IntrinsicBlock", Kind = "class", TypeParams = new[] {
            new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { any } },
        }, Fields = new[] { storage }, Methods = new[] { invoke } };
        var literal = new BirNewClosure { LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(invoke), ClosureType = new TypeNode.Fqn("IntrinsicBlock"), Captures = new IBirExpression[] { captured },
            TypeArgs = new TypeNode[] { integer }, FuncType = new TypeNode.Fn(false, any,
                new TypeNode[] { new TypeNode.Fqn(ContinuationFqn, new TypeNode[] { integer }) }) };
        var intrinsic = new BirCallStatic {
            Target = BirStaticTarget.Kotlin("stdlib-intrinsic", owner: new TypeNode.Fqn(IntrinsicsKtFqn)),
            Method = "suspendCoroutineUninterceptedOrReturn",
            SuspendCall = true, Ret = integer, Sty = integer, Args = new IBirExpression[] { literal } };
        caller = Caller(intrinsic); caller.SuspendRet = integer; caller.SuspendResult = integer; caller.Ret = integer;
        owner = new BirClassDefinition { Name = "Caller", Kind = "class", Methods = new[] { caller } };
        file = new BirFileDeclaration { FileClass = "CallerKt", Types = new IBirTypeDeclaration[] { owner, closure } };
        module = Context(file); module.PrepareStage0();
        output = new SourceFunGen(module, new SourceFunctionInput.Named(file, owner, caller, "", [])).Build();
        machine = (BirClassDefinition)output.Types.Single();
        Require(module.ConsumedIntrinsicClosures.Contains(closure)
            && ReferenceEquals(invoke.Body.Value[0], originalReturn)
            && ((BirFieldGet)originalReturn.Value.Value).Ret.Value is TypeNode.Tv { Scope: "type", I: 0 }
            && machine.Fields.Value.Single(field => field.Name.Value == "__aw$1").Type.Value == integer,
            "intrinsic body instantiation changed its source template or lost the selected result type");
        Require(((DeclarationTestTransitions)module.Transitions).Cloned.Contains(originalReturn)
            && ((DeclarationTestTransitions)module.Transitions).Cloned.Contains(captured),
            "intrinsic executable copies bypassed the shared independent-birth observer");
        var chosen = new BirReturn { Value = captured };
        var block = new BirNewDelegate { CalleeOwner = new TypeNode.Fqn("CallerKt"), Method = "other",
            DeclarationId = "selected-block", FuncType = literal.FuncType };
        intrinsic.Args = new IBirExpression[] { block };
        file.Methods = new[] {
            new BirFunctionDeclaration { Name = "other", Static = true, DeclarationId = "other-block", Params = invoke.Params,
                Ret = any, Body = new IBirStatement[] { originalReturn } },
            new BirFunctionDeclaration { Name = "chosen", Static = true, DeclarationId = "selected-block", Params = invoke.Params,
                Ret = any, Body = new IBirStatement[] { chosen } },
        };
        module = Context(file); module.PrepareStage0();
        new SourceFunGen(module, new SourceFunctionInput.Named(file, owner, caller, "", [])).Build();
        var cloned = ((DeclarationTestTransitions)module.Transitions).Cloned;
        Require(cloned.Contains(chosen) && !cloned.Contains(originalReturn), "block body was selected by display name");
        Console.WriteLine("[typed suspend calls] self-test OK (selected signature/dispatch, result stamp, retained source independent birth, configured await metadata/order, shared helper identity)");
    }

    internal sealed partial class SourceFunGen
    {
        internal static void ColdCallFrameSelfTest()
        {
            var caller = new TypeNode.Tv("method", 0);
            var calleeBound = new TypeNode.Fqn("Contract", [caller]);
            var receiver = new TypeNode.Fqn("Provider", [caller]);
            var call = new BirGenericInstance { Type = receiver, TypeArgs = new TypeNode[] { caller },
                ResolvedMemberReturn = caller,
                MemberRef = new BirMemberReference { DeclaringType = receiver, ReturnType = caller },
                _resolvedMethodTypeParams = new[] { new BirTypeParameter { Name = "U", Constraints = new TypeNode[] { calleeBound } } } };
            RebindMethodTypeVariablesToSm(call, 2);
            var stored = new TypeNode.Tv("type", 2);
            if (call.TypeArgs.Value.Single() != stored || call.MemberRef.Value.DeclaringType.Value is not TypeNode.Fqn { Args: [var type] }
                || type != stored || call.MemberRef.Value.ReturnType.Value != caller || call.ResolvedMemberReturn.Value != caller
                || call._resolvedMethodTypeParams.Value.Single().Constraints.Value.Single() != calleeBound)
                throw new InvalidOperationException("State-machine move did not distinguish caller arguments from the selected callee frame");
        }
    }
}
