using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    internal sealed partial class SourceFunGen
    {
        static bool LowersToStatements(BirGraphValue node) => SourceOperandLowering(node, false);
        static bool LowersToSuspension(BirGraphValue node) => SourceOperandLowering(node, true);
        static bool SourceOperandLowering(BirGraphValue node, bool suspensionOnly)
        {
            if (node == null || node is IBirExecutablePayload or BirNewSuspendLambda) return false;
            if (TrySourceSuspension(node, out _) || IsSuspendCoroutineCallSource(node)) return true;
            if (!suspensionOnly && node is BirGoto or BirBranchIf or BirReturn or BirReturnExpression or BirThrow or BirThrowExpression)
                return true;
            var found = false;
            node.VisitOwnChildSlots((_, role, slot) => {
                if (!found && role != BirGenericFrameRole.SyntheticDeclaration && !SourceOperandForeign(role))
                    found = SourceOperandLowering(slot.Value, suspensionOnly);
            });
            return found;
        }

        IBirExpression EmitAwaitPoint(BirGraphValue source, List<IBirStatement> output)
        {
            var member = source is BirCallInstance;
            var methodArguments = source.ApplicationTypeArguments.OrEmpty().Where(type => type != null).ToArray();
            var arguments = source switch {
                BirCallInstance call => call.Args.OrEmpty(), BirCallStatic call => call.Args.OrEmpty(),
                _ => throw new InvalidOperationException("An await marker has no source call descriptor"),
            };
            var captureIndex = member ? 0 : 1;
            var captureArgument = arguments.Length > captureIndex ? arguments[captureIndex] : null;
            var configured = captureArgument != null && captureArgument is not BirConstant { Value.Value: BirLiteral.BooleanLiteral { Value: true } };
            var protocol = source switch {
                BirCallInstance call => call.AwaitProtocol.OrDefault(), BirCallStatic call => call.AwaitProtocol.OrDefault(), _ => null,
            } ?? throw new InvalidOperationException("An await marker carries no selected await protocol");
            var plan = _refs.BindAwaitProtocol(AwaitProtocol.Decode(protocol));
            // A member bridge belongs to the awaitable that declares GetAwaiter: kotc names that constructed
            // declaration as the call owner. An extension bridge receives the awaitable as its declared receiver.
            var receiverType = source is BirCallInstance instance ? instance.OwnerType.OrDefault() : ReceiverParamType((BirCallStatic)source);
            receiverType = TypedExecutableFrames.SubstituteType(receiverType, methodArguments, methodArguments.Length,
                ownerArguments: null, typeScope: false);
            var awaitableType = receiverType as TypeNode.Fqn
                ?? throw new InvalidOperationException("An await marker has no nominal awaitable type");
            // A projected extension can receive a Kotlin alias (including
            // unscoped primitives). Its already selected CLR parameter is
            // the authority; the receiver must lower to that exact TypeDef.
            var denotesAwaitable = member ? _refs.ScopeDenotes(awaitableType, plan.Awaitable)
                : _refs.PhysicalOwnerDefinition(awaitableType) == plan.Awaitable;
            if (member == plan.Direct.Extension || !denotesAwaitable)
                throw new InvalidOperationException(
                    $"await on '{awaitableType.Name}' in '{awaitableType.DeclarationAssembly}': the call does not denote the awaitable "
                    + $"'{plan.Awaitable.FullName}' in '{plan.Awaitable.Assembly.GetName().Name}' of its selected GetAwaiter");
            // Only the capture-control bridge has a captureContext argument, and dll2klib publishes that bridge only
            // with its configured chain.
            if (configured && plan.Configured == null)
                throw new InvalidOperationException($"await on '{awaitableType.Name}': a captureContext argument reached a bridge without a configured chain");
            var declaredResult = source switch {
                BirCallInstance call => call.AwaitResult.OrDefault(), BirCallStatic call => call.AwaitResult.OrDefault(), _ => null,
            };
            var resultType = CloseAwaitTemplate(declaredResult ?? UnitTn, awaitableType, methodArguments);
            var hasResult = resultType is not TypeNode.Fqn { Name: "kotlin.Unit" };
            var chain = configured ? plan.Configured : plan.Direct;
            var awaiterType = CloseAwaitTemplate(chain.AwaiterTemplate, awaitableType, methodArguments);
            var receiver = source is BirCallInstance callInstance ? callInstance.Recv.OrDefault() : arguments.FirstOrDefault();
            var awaitable = Rewrite(receiver, output, awaitableType);
            IBirExpression captureValue = null;
            if (configured)
            {
                // One query of the same operand decides both ordering and
                // whether its receiver must survive a resume rather than a local.
                if (LowersToStatements((BirGraphValue)captureArgument))
                {
                    var bound = "__awaitable$" + ++_awaitTarget;
                    if (LowersToSuspension((BirGraphValue)captureArgument))
                    {
                        FieldStorage(bound, awaitableType, RoleMachinery, lives: true, across: "await");
                        output.Add(SetField(bound, awaitable));
                        awaitable = FieldOf(bound, awaitableType);
                    }
                    else
                    {
                        output.Add(new BirVariable { Name = bound, Type = awaitableType, Init = SourceOperandField(awaitable) });
                        awaitable = new BirLocal { Name = bound, Sty = awaitableType };
                    }
                }
                captureValue = Rewrite(captureArgument, output, BoolTn);
            }
            var state = ++_state;
            var after = NextLabel();
            RegisterResume(state, after);
            var awaiterField = "__awaiter$" + state;
            FieldStorage(awaiterField, awaiterType, RoleMachinery, lives: true, across: "await");
            output.Add(SetField(awaiterField, BuildGetAwaiter(plan, awaitableType, awaiterType, awaitable,
                captureValue, methodArguments)));
            output.Add(BrIf(AwaiterCall(chain.IsCompleted, awaiterType, FieldOf(awaiterField, awaiterType),
                Array.Empty<TypeNode>(), Array.Empty<IBirExpression>(), BoolTn), true, after));
            output.Add(SetField(StateLabelField, IntConst(state)));
            var callback = AwaitResumeMethod("$awaitOnDone$" + state);
            _awaitResumeMethods.Add(callback);
            output.Add(new BirExpressionStatement { Expr = SourceOperandField(AwaiterCompletionCall(chain.OnCompleted, awaiterType, FieldOf(awaiterField, awaiterType),
                new TypeNode[] { ClrMemberResolution.CoreOwner(_refs, ActionFqn) }, new IBirExpression[] { new BirNewBoundDelegate {
                    FuncType = new TypeNode.Fn(false, VoidTn, Array.Empty<TypeNode>()),
                    OwnerType = _smTypeInst, CalleeOwner = _smTypeInst, Method = callback.Name.Value, Virtual = false, Recv = new BirThis(),
                    LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(callback),
                } }, VoidTn)) });
            if (_needSuspendGuard) output.Add(SetField(SuspendingField, BoolConst(true)));
            output.Add(Ret(Suspended()));
            output.Add(Label(after));
            var result = AwaiterCall(chain.GetResult, awaiterType, FieldOf(awaiterField, awaiterType),
                Array.Empty<TypeNode>(), Array.Empty<IBirExpression>(), hasResult ? resultType : VoidTn);
            if (hasResult)
            {
                var valueField = "__awval$" + state;
                FieldStorage(valueField, resultType, RoleAwaited, lives: true, across: "await");
                output.Add(SetField(valueField, result));
                return FieldOf(valueField, resultType);
            }
            output.Add(new BirExpressionStatement { Expr = result });
            return NullConst(UnitTn);
        }

        static TypeNode ReceiverParamType(BirCallStatic source) => source.ShapeTypes.OrDefault()?.FirstOrDefault()
            ?? source.ArgTypes.OrDefault()?.FirstOrDefault() ?? source.Sig.OrDefault()?.FirstOrDefault();

        static TypeNode CloseAwaitTemplate(TypeNode template, TypeNode.Fqn awaitableType, TypeNode[] methodTypeArgs) =>
            TypedExecutableFrames.SubstituteType(template, methodTypeArgs, methodTypeArgs.Length, awaitableType.Args, typeScope: true);

        IBirExpression BuildGetAwaiter(AwaitPlan plan, TypeNode awaitableType, TypeNode awaiterType,
            IBirExpression task, IBirExpression captureValue, TypeNode[] methodTypeArgs)
        {
            var awaitable = (TypeNode.Fqn)awaitableType;
            if (captureValue != null)
            {
                var configuredType = CloseAwaitTemplate(plan.ConfiguredAwaitableTemplate, awaitable, methodTypeArgs);
                var configured = new BirNativeInstance { Type = SelectedAwaitOwner(plan.ConfigureAwait, awaitable),
                    Method = AwaitMethodName(plan.ConfigureAwait), NativeMethodKey = plan.ConfigureAwait.MethodKey,
                    Recv = SourceOperandField(task), ArgTypes = new TypeNode[] { BoolTn }, Args = new[] { captureValue }, Ret = configuredType };
                var chain = plan.Configured;
                if (!chain.Extension)
                    return new BirNativeInstance { Type = CloseAwaitTemplate(plan.ConfiguredMemberOwnerTemplate, awaitable, methodTypeArgs),
                        Method = AwaitMethodName(chain.GetAwaiter),
                        NativeMethodKey = chain.GetAwaiter.MethodKey, Recv = configured,
                        ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(), Ret = awaiterType };
                if (!chain.ExtensionGeneric)
                    return new BirNativeStatic { Type = chain.GetAwaiter.Owner, Method = AwaitMethodName(chain.GetAwaiter),
                        NativeMethodKey = chain.GetAwaiter.MethodKey, ArgTypes = new[] { configuredType },
                        Args = new IBirExpression[] { configured }, Ret = awaiterType };
                return new BirGenericStatic { Type = chain.GetAwaiter.Owner, Method = AwaitMethodName(chain.GetAwaiter),
                    NativeMethodKey = chain.GetAwaiter.MethodKey,
                    TypeArgs = chain.ExtensionTypeArgs.Select(type => CloseAwaitTemplate(type, awaitable, methodTypeArgs)).ToArray(),
                    ResolvedMemberParams = new[] { chain.ExtensionOpenReceiver }, Args = new IBirExpression[] { configured }, Ret = awaiterType };
            }
            var direct = plan.Direct;
            if (direct.Extension)
            {
                if (direct.ExtensionGeneric)
                    return new BirGenericStatic { Type = direct.GetAwaiter.Owner, Method = AwaitMethodName(direct.GetAwaiter),
                        NativeMethodKey = direct.GetAwaiter.MethodKey, TypeArgs = CopyCallTypes(methodTypeArgs),
                        ResolvedMemberParams = new[] { direct.ExtensionOpenReceiver }, Args = new[] { task }, Ret = awaiterType };
                return new BirNativeStatic { Type = direct.GetAwaiter.Owner, Method = AwaitMethodName(direct.GetAwaiter),
                    NativeMethodKey = direct.GetAwaiter.MethodKey, ArgTypes = new[] { awaitableType },
                    Args = new[] { task }, Ret = awaiterType };
            }
            return new BirNativeInstance { Type = SelectedAwaitOwner(direct.GetAwaiter, awaitable),
                Method = AwaitMethodName(direct.GetAwaiter), NativeMethodKey = direct.GetAwaiter.MethodKey, Recv = SourceOperandField(task),
                ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(), Ret = awaiterType };
        }

        // A member of the awaitable is declared on the selected definition (checked against the call's awaitable
        // when the plan was bound), applied to the awaitable's arguments.
        static TypeNode.Fqn SelectedAwaitOwner(AwaitSlot slot, TypeNode.Fqn awaitable) => slot.Owner with { Args = awaitable.Args };

        // An awaiter member: its own key on the closed awaiter type.
        static BirNativeInstance AwaiterCall(AwaitSlot slot, TypeNode awaiterType, IBirExpression receiver,
            TypeNode[] argumentTypes, IBirExpression[] arguments, TypeNode result) => new() {
                Type = awaiterType, Method = AwaitMethodName(slot), NativeMethodKey = slot.MethodKey,
                Recv = OptionalField<IBirExpression>.Of(receiver),
                ArgTypes = argumentTypes, Args = arguments, Ret = result,
            };

        IBirExpression AwaiterCompletionCall(AwaitSlot slot, TypeNode awaiterType, IBirExpression receiver,
            TypeNode[] argumentTypes, IBirExpression[] arguments, TypeNode result)
        {
            // The state owns the concrete awaiter. For a value-type awaiter,
            // dispatch the interface slot on its stored address, not a box.
            if (awaiterType is TypeNode.Fqn concrete && _refs.IsValueType(concrete))
                return new BirConstrainedCall {
                    RecvType = concrete, Iface = slot.Owner, Method = AwaitMethodName(slot), NativeMethodKey = slot.MethodKey,
                    Recv = SourceOperandField(receiver), ArgTypes = argumentTypes, Args = arguments, Ret = result,
                };
            return AwaiterCall(slot, slot.Owner, receiver, argumentTypes, arguments, result);
        }

        static string AwaitMethodName(AwaitSlot slot) =>
            DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKeyName(slot.MethodKey);

        BirFunctionDeclaration AwaitResumeMethod(string name)
        {
            var intercepted = _refs.CompilerRuntimeInstanceSlot(ContinuationImplFqn, "intercepted", 0);
            var resume = ResumeContinuation(
                new BirCallInstance { OwnerType = intercepted.Owner, DeclarationId = intercepted.Identity, Virtual = true, Recv = new BirThis(),
                    Method = "intercepted", Sig = Array.Empty<TypeNode>(), Ret = ContAny(), Args = Array.Empty<IBirExpression>() },
                CompanionFactoryCall("kotlin.Result", "success", new TypeNode[] { AnyTn },
                    new TypeNode[] { new TypeNode.Tv("method", 0) }, new IBirExpression[] { NullConst(AnyTn) },
                    ResumeResult()));
            return new BirFunctionDeclaration { Name = name, Static = false, Override = false, Virtual = false, Abstract = false,
                Vis = "public", Params = Array.Empty<BirParameter>(), Ret = VoidTn,
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = resume } }, Attrs = Array.Empty<BirAttribute>() };
        }
    }
}
