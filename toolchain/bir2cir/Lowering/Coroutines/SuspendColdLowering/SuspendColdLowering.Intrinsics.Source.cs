using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    internal sealed partial class SourceFunGen
    {
        IBirExpression EmitSuspendCoroutineCall(BirGraphValue source, string method, List<IBirStatement> output)
        {
            var call = (BirCallStatic)source;
            var wrapper = method == "suspendCoroutine";
            var argument = call.Args.OrEmpty().FirstOrDefault();
            var (body, parameter, captures) = ResolveBlockLambda(argument, output);
            var blockType = TypedCallEvalLowering.StaticTypeOf(argument as BirGraphValue) as TypeNode.Fn
                ?? (argument as BirGraphValue)?.FunctionTypeStamp as TypeNode.Fn
                ?? call.Sig.OrDefault()?.FirstOrDefault() as TypeNode.Fn;
            if (body == null && (blockType == null || blockType.Suspend || blockType.DelegateParams.Length != 1))
                throw new InvalidOperationException($"malformed {method} block in '{(_ownerClass ?? _fileClass)}.{_name}': "
                    + "expected a non-suspend function argument with one delegate parameter");
            var result = TypedCallEvalLowering.StaticTypeOf(source) ?? AnyTn;
            var resultType = IsUnitTn(result) ? AnyTn : result;
            if (body == null)
            {
                var local = CallEvalLowering.FreshBindingId();
                output.Add(LocalVar(new BirVariable { Name = local, Type = blockType }, Rewrite(argument, output, blockType)));
                argument = Local(local);
            }
            var state = ++_state;
            var resume = NextLabel();
            RegisterResume(state, resume);
            var resultField = "__aw$" + state;
            FieldStorage(resultField, resultType, RoleAwaited, lives: true, across: method);
            IBirExpression tail;
            if (wrapper)
            {
                var safe = "__safe$" + state;
                FieldStorage(safe, ContAny(), RoleMachinery, lives: true, across: null);
                TypeNode[] safeParameters = [ContAny()];
                output.Add(SetField(safe, CreateAuthoredStatic(new(ThrowOnFailureOwner, "newSafeContinuation",
                    safeParameters, [CallCast(ContAny(), new BirThis())], ContAny()))));
                IBirExpression Continuation() => SmSelfField(safe, ContAny());
                if (body != null)
                    foreach (var statement in body)
                        EmitStmt((IBirStatement)SubstBlock((BirGraphValue)statement, captures, parameter, Continuation), output);
                else output.Add(new BirExpressionStatement { Expr = InvokeStoredBlock(argument, blockType, Continuation()) });
                tail = CreateAuthoredStatic(new(ThrowOnFailureOwner, "safeGetOrThrow",
                    safeParameters, [SmSelfField(safe, ContAny())], AnyTn));
            }
            else
            {
                // The unintercepted block can synchronously re-enter this SM.
                // Arm its label before executing the block, unlike SafeContinuation.
                output.Add(SetField(StateLabelField, IntConst(state)));
                if (body != null)
                {
                    var scope = SourceScopeBinding.InlineBody(body);
                    body = scope.Stmts.Value;
                    SourceScopeBinding.BeginLifted(scope, output);
                    var last = SourceScopeBinding.LastExecutable(body);
                    tail = Suspended();
                    for (var index = 0; index < body.Length; index++)
                    {
                        if (index == last && body[index] is BirReturn returned)
                        {
                            tail = returned.Value.OrDefault() ?? NullConst(AnyTn);
                            returned.Value = default;
                        }
                        else EmitStmt((IBirStatement)SubstBlock((BirGraphValue)body[index], captures, parameter, StateMachineSelf), output);
                    }
                    tail = (IBirExpression)SubstBlock((BirGraphValue)tail, captures, parameter, StateMachineSelf);
                    tail = SourceScopeBinding.FinishLifted(scope, tail);
                }
                else tail = InvokeStoredBlock(argument, blockType, StateMachineSelf());
            }
            if (body != null)
            {
                // The constructed literal is consumed; copied body/capture
                // occurrences were reported at their independent birth above.
                _module.Transitions.RetireDiscardedSubtree(call.Args.Value[0] as BirGraphValue);
                call.Args.Value[0] = null;
            }
            if (wrapper) output.Add(SetField(StateLabelField, IntConst(state)));
            output.Add(new BirSetLocal { Name = ResumeResultParameter, Value = SourceOperandField(Rewrite(tail, output, AnyTn)) });
            EmitSuspensionMerge(output, resume);
            output.Add(new BirExpressionStatement { Expr = ThrowOnFailure() });
            output.Add(SetField(resultField, IsAnyTn(resultType) ? Local(ResumeResultParameter)
                : CallCast(resultType, Local(ResumeResultParameter))));
            return FieldOf(resultField, resultType);
        }

        static BirDelegateInvoke InvokeStoredBlock(IBirExpression block, TypeNode.Fn type, IBirExpression continuation) => new() {
            FuncType = type, Recv = SourceOperandField(block),
            Args = new IBirExpression[] { CallCast(type.DelegateParams[0], continuation) },
        };

        (IBirStatement[] Body, string Parameter, Dictionary<FieldDefinitionIdentity, IBirExpression> Captures)
            ResolveBlockLambda(IBirExpression argument, List<IBirStatement> output)
        {
            var captures = new Dictionary<FieldDefinitionIdentity, IBirExpression>();
            // Suspend-lambda bodies use the ordinary stored-block invocation.
            if (_isLambda || argument is BirNewDelegate { Sig.HasValue: true }
                || _module.Transitions.LocalDelegateTarget(argument) is not ({ } invoke, var owner))
                return (null, null, null);
            IBirTypeDeclaration declaration = null;
            BirNewClosure construction = null;
            if (argument is BirNewClosure closure)
            {
                construction = closure;
                declaration = owner ?? throw new InvalidOperationException("Selected closure body has no declaring type");
                _module.ConsumedIntrinsicClosures.Add(declaration);
                var fields = declaration.Fields.OrEmpty();
                var values = closure.Captures.OrEmpty();
                // Inlining removes the closure object, not the evaluation of its captures.
                // After publishing the continuation even this same state can already be
                // running again. Keep the captured value (or shared mutable cell) locally.
                for (var index = 0; index < fields.Length && index < values.Length; index++)
                {
                    var field = fields[index];
                    // The enclosing receiver already has stable storage and its own
                    // constructed type, which need not be the erased closure field type.
                    if (field.Outer.OrDefault() || values[index] is BirThis)
                    {
                        captures.Add(LocalFieldDefinitions.IdentityOf(field), values[index]);
                        continue;
                    }
                    var type = values[index] is BirLocal local ? RequiredSlotType(local.Name.Value)
                        : TypedExecutableFrames.SubstituteType(field.Type.Value, [], 0, closure.TypeArgs.OrEmpty(), typeScope: true);
                    var name = CallEvalLowering.FreshBindingId();
                    var value = (IBirExpression)_module.Transitions.CloneIndependent((BirGraphValue)values[index]);
                    output.Add(Var(name, type, Rewrite(value, output, type)));
                    captures.Add(LocalFieldDefinitions.IdentityOf(field), Local(name));
                }
            }
            // Each copied executable occurrence is born through the shared
            // declaration/proof observer before any in-place instantiation.
            var body = invoke.Body.OrEmpty().Select(statement =>
                (IBirStatement)_module.Transitions.CloneIndependent((BirGraphValue)statement)).ToArray();
            // A copied block is a separate lexical frame, even when its
            // producer used the same local slots as the receiving machine.
            InlineExpansion.PrefixLocalsJoint(CallEvalLowering.FreshBindingId() + "$", body.Cast<BirGraphValue>().ToArray());
            if (declaration != null) InstantiateClosureBody(body, declaration, construction);
            else if (argument is BirNewDelegate lift && invoke.TypeParams.OrEmpty().Length is > 0 and var arity)
            {
                var arguments = lift.TypeArgs.OrEmpty();
                if (arguments.Length != arity) throw new InvalidOperationException("Incomplete intrinsic block method frame");
                foreach (var statement in body)
                    TypedExecutableFrames.SubstituteInPlace((BirGraphValue)statement, arguments, arity);
            }
            return (body, invoke.Params.OrEmpty().FirstOrDefault()?.Name.OrDefault(), captures);
        }

        static void InstantiateClosureBody(IBirStatement[] body, IBirTypeDeclaration declaration, BirNewClosure construction)
        {
            var arity = declaration.TypeParams.OrEmpty().Length;
            if (arity == 0) return;
            if (!construction.TypeArgs.HasValue || construction.TypeArgs.Value.Length != arity)
                throw new InvalidOperationException($"generic intrinsic closure '{declaration.Name.OrDefault()}' has {arity} type parameters "
                    + $"but its construction supplies {(construction.TypeArgs.HasValue ? construction.TypeArgs.Value.Length : 0)} arguments");
            foreach (var statement in body)
                TypedExecutableFrames.SubstituteInPlace((BirGraphValue)statement, Array.Empty<TypeNode>(), 0, construction.TypeArgs.Value);
        }

        BirGraphValue SubstBlock(BirGraphValue node, IReadOnlyDictionary<FieldDefinitionIdentity, IBirExpression> captures,
            string parameter, Func<IBirExpression> continuation)
        {
            if (node == null || node is IBirExecutablePayload) return node;
            if (node is BirFieldGet { LocalFieldDefinition: { } selected } field
                && field.Recv.OrDefault() is BirThis && captures.TryGetValue(selected, out var value))
            {
                var replacement = _module.Transitions.CloneIndependent((BirGraphValue)value);
                _module.Transitions.RetireDiscardedSubtree(field);
                return replacement;
            }
            if (node is BirLocal local && parameter != null && local.Name.OrDefault() == parameter)
                return (BirGraphValue)continuation();
            if (node is BirFunctionDeclaration or BirConstructor or BirClosureDefinition or IBirTypeDeclaration) return node;
            if (IsSourceOtherFrame(node))
                node.VisitCurrentFrameSlots(slot => slot.Replace(SubstBlock(slot.Value, captures, parameter, continuation)));
            else node.VisitOwnChildSlots((_, role, slot) => {
                if (!SourceOperandForeign(role) && role != BirGenericFrameRole.SyntheticDeclaration)
                    slot.Replace(SubstBlock(slot.Value, captures, parameter, continuation));
            });
            return node;
        }

        BirFieldGet SmSelfField(string name, TypeNode type)
        {
            var field = FieldOf(name, type);
            field.Recv = StateMachineSelf();
            return field;
        }
    }
}
