using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    internal static string SuspendedCalleeInSource(BirGraphValue node)
    {
        if (node == null || node is IBirExecutablePayload || IsSourceOtherFrame(node)) return null;
        // This query consumes order only; location/address flags are immaterial.
        if (SourceEvalOrderOf(node, _ => false) is { } order)
            foreach (var operand in order.Operands)
                if (SuspendedCalleeInSource(operand as BirGraphValue) is { } selected) return selected;
        if (TrySourceSuspension(node, out var callee)) return callee;
        string result = null;
        node.VisitSourceChildren((_, role, slot) => {
            if (result == null && !SourceOperandForeign(role)) result = SuspendedCalleeInSource(slot.Value);
        }, region => {
            foreach (var statement in region.Statements)
                if (result == null) result = SuspendedCalleeInSource((BirGraphValue)statement);
            if (result == null && region.Result is { } value) result = SuspendedCalleeInSource(value.Value);
        });
        return result;
    }

    internal sealed partial class SourceFunGen
    {
        static BirCast CallCast(TypeNode type, IBirExpression value) => new() {
            Type = type, E = SourceOperandField(value),
        };

        IBirExpression EmitSuspensionPoint(BirGraphValue callNode, List<IBirStatement> output, TypeNode destination)
        {
            var method = SourceOperandMethod(callNode);
            var resultType = TypedCallEvalLowering.StaticTypeOf(callNode)
                ?? throw new InvalidOperationException($"bir2cir: suspend-lowering: '{method}' has no selected result type");
            // An object destination can carry the original Kotlin value. In particular a
            // forwarding return must not replace a String with its CharSequence interface adapter.
            if (IsUnitTn(resultType) || StringCharSequenceBridge.CanRestoreMaterializedValue(destination, resultType))
                resultType = AnyTn;
            var state = ++_state;
            var resume = NextLabel();
            RegisterResume(state, resume);
            var field = "__aw$" + state;
            FieldStorage(field, resultType, RoleAwaited, lives: true, across: method);
            output.Add(SetField(StateLabelField, IntConst(state)));
            output.Add(new BirSetLocal { Name = ResumeResultParameter, Value = SourceOperandField(ColdCall(callNode, output)) });
            EmitSuspensionMerge(output, resume);
            output.Add(new BirExpressionStatement { Expr = ThrowOnFailure() });
            output.Add(SetField(field, ProjectColdResult(Local(ResumeResultParameter), resultType, _refs)));
            return FieldOf(field, resultType);
        }

        void EmitSuspensionMerge(List<IBirStatement> output, int resume)
        {
            output.Add(BrIf(new BirBinaryOperation { Op = "===", Lhs = Local(ResumeResultParameter), Rhs = Suspended() }, false, resume));
            if (_needSuspendGuard) output.Add(SetField(SuspendingField, BoolConst(true)));
            output.Add(Ret(Suspended()));
            EmitResumeLabel(output, resume);
        }

        static void EmitResumeLabel(List<IBirStatement> output, int resume)
        {
            output.Add(Label(resume));
            output.Add(SetLocal(ResumeStateLocal, IntConst(0)));
        }

        static IBirStatement ResumeBranch((int state, int label) route) =>
            BrIf(BinEq(Local(ResumeStateLocal), IntConst(route.state)), true, route.label);

        void RegisterResume(int state, int resume)
        {
            if (_tryStack.Count == 0) _dispatch.Add((state, resume));
            else
            {
                var target = resume;
                foreach (var frame in _tryStack)
                {
                    frame.inner.Add((state, target));
                    target = frame.tryEntry;
                }
                _dispatch.Add((state, target));
            }
        }

        IBirExpression ColdCall(BirGraphValue source, List<IBirStatement> output)
        {
            if (source is BirFunctionInvoke { InvokedType.Value: TypeNode.Fn { Suspend: true } } invoke)
                return SuspendValueColdCall(invoke, output);
            var order = EvalOrderOf((IBirExpression)source, _isValueFqn).Value;
            var rewritten = order.Operands.Select(operand => operand == null ? null : Rewrite(operand, output)).ToArray();
            var receiver = order.HasReceiver ? rewritten[0] : null;
            var arguments = rewritten.Skip(order.ArgumentStart).Append(CallCast(ContAny(), new BirThis())).ToArray();
            var typeArguments = SourceCallTypeArguments(source);
            IBirExpression result;
            switch (source)
            {
                case BirNativeStatic call:
                    result = new BirNativeStatic { Type = ExplicitCallType(call.Type), Args = arguments, Ret = AnyTn };
                    LinkNative(call.Type, call.NativeMethodKey, call.MemberRef, call.ResolvedMemberParams.OrDefault() ?? call.ArgTypes.OrEmpty(), false, false);
                    break;
                case BirNativeInstance call:
                    result = new BirNativeInstance { Type = ExplicitCallType(call.Type),
                        Recv = SourceOperandField(receiver), Args = arguments, Ret = AnyTn };
                    LinkNative(call.Type, call.NativeMethodKey, call.MemberRef, call.ResolvedMemberParams.OrDefault() ?? call.ArgTypes.OrEmpty(),
                        true, call.Super.OrDefault(), call.Dispatch.OrDefault());
                    break;
                case BirGenericStatic call:
                    result = new BirGenericStatic { Type = ExplicitCallType(call.Type),
                        Args = arguments, Ret = AnyTn, TypeArgs = typeArguments };
                    LinkNative(call.Type, call.NativeMethodKey, call.MemberRef, call.ResolvedMemberParams.OrEmpty(), false, false);
                    break;
                case BirGenericInstance call:
                    result = new BirGenericInstance { Type = ExplicitCallType(call.Type),
                        Recv = SourceOperandField(receiver), Args = arguments, Ret = AnyTn, TypeArgs = typeArguments };
                    LinkNative(call.Type, call.NativeMethodKey, call.MemberRef, call.ResolvedMemberParams.OrEmpty(),
                        true, call.Super.OrDefault(), call.Dispatch.OrDefault(), call.ReceiverMode.OrDefault());
                    break;
                case BirCallInstance call:
                    var target = NamedColdTarget(call.OwnerType.OrDefault());
                    var instance = new BirCallInstance { Target = BirInstanceTarget.Kotlin(ExplicitCallType(call.OwnerType), target.Id), Virtual = call.Virtual.OrDefault(),
                        Method = target.Method, LocalMethodDefinition = target.Definition,
                        Recv = SourceOperandField(receiver), Args = arguments, Ret = AnyTn, TypeArgs = typeArguments };
                    if (call.ClrOwnerResolved.OrDefault()) instance.ClrOwnerResolved = true;
                    if (call.Super.HasValue)
                    {
                        instance.Super = call.Super;
                        if (call.MemberMethodTypeParams.HasValue)
                            instance.MemberMethodTypeParams = call.MemberMethodTypeParams.Value.Select(parameter =>
                                (BirTypeParameter)_module.Transitions.CloneIndependent(parameter)).ToArray();
                    }
                    if (call._exactExistentialBridgeOwnerCall.OrDefault())
                    {
                        instance._exactExistentialBridgeOwnerCall = true;
                        // The state machine can share its captured receiver through a carrier.
                        // A forwarding call on lexical this still targets this exact construction.
                        if (call.Recv.OrDefault() is BirThis && call.OwnerType.OrDefault() is { } exactOwner)
                            instance.Recv = new BirCast { Type = BirGraphValue.CopyType(exactOwner),
                                E = SourceOperandField(receiver), _exactBridgeCast = true };
                    }
                    var instanceSignature = SelectedColdSignature(call.CalleeParams, call.Sig, call.ArgTypes, call.ShapeTypes,
                        arguments.Length - 1, call.NullableWitnessCount.OrDefault());
                    instance.Sig = instanceSignature;
                    if (call.CalleeParams.HasValue) instance.CalleeParams = CopyCallTypes(instanceSignature);
                    result = instance;
                    break;
                case BirCallStatic call:
                    var entry = NamedColdTarget(call.Owner.OrDefault() ?? call.CalleeOwner.OrDefault());
                    var plain = new BirCallStatic {
                        Target = BirStaticTarget.Kotlin(entry.Id, owner: ExplicitCallType(call.Owner), calleeOwner: call.CalleeOwner),
                        Method = entry.Method, LocalMethodDefinition = entry.Definition,
                        Args = arguments, Ret = AnyTn, TypeArgs = typeArguments };
                    _module.ProjectCallSignature(call, plain, ContStar());
                    var staticSignature = SelectedColdSignature(call.CalleeParams, call.Sig, call.ArgTypes, call.ShapeTypes,
                        arguments.Length - 1, call.NullableWitnessCount.OrDefault());
                    plain.Sig = staticSignature;
                    if (call.CalleeParams.HasValue) plain.CalleeParams = CopyCallTypes(staticSignature);
                    result = plain;
                    break;
                default: throw new InvalidOperationException("A named cold call has no supported source call descriptor");
            }
            // Appending the continuation changes the operands, not the method's
            // generic arguments or the witnesses already selected for them.
            if (source.MethodWitnessFacts.HasValue)
                ((BirGraphValue)result).MethodWitnessFacts = source.MethodWitnessFacts.Value
                    .Select(witness => (BirMethodWitness)_module.Transitions.CloneIndependent(witness)).ToArray();
            if (source.MaterialMethodArguments is { } material)
                ((BirGraphValue)result).MaterialMethodArguments = material.ToDictionary(
                    entry => entry.Key, entry => BirGraphValue.CopyType(entry.Value));
            return result;

            // A Kotlin cold entry is the image of the selected hot declaration.
            // Native calls instead use the published entry of their linked MethodDef.
            (string Method, OptionalField<string> Id, MethodDefinitionIdentity Definition) NamedColdTarget(TypeNode owner)
            {
                var id = source.DeclarationIdentityFact.OrDefault();
                var local = source.LocalMethodDefinition;
                if (id == null && local == null)
                    throw new InvalidOperationException("Named suspend call has no selected hot declaration");
                if (local == null && _refs?.SelectedSuspendEntry(owner, id) is { } hot)
                {
                    var cold = _refs.ReferenceColdEntry(hot);
                    return (cold.Name, ReferenceMetadataReader.ReadMethodDefinitionId(cold), null);
                }
                return (SourceOperandMethod(source) + "$dotkt_suspend",
                    id == null ? default(OptionalField<string>) : id + "|cold",
                    local == null ? null : _module.ColdDefinitionOf(local));
            }

            void LinkNative(OptionalField<TypeNode> owner, OptionalField<string> key,
                OptionalField<BirMemberReference> linked, TypeNode[] signature, bool instance, bool superCall,
                string dispatch = null, string receiverMode = null)
                => ClrMemberResolution.LinkReferencedColdCall(_module.EmittedTypeNames, _refs, (BirGraphValue)result,
                    owner.OrDefault(), key.OrDefault(), linked.OrDefault(), AppendCompletion(signature), arguments,
                    instance, superCall, dispatch, receiverMode);
        }

        static OptionalField<TypeNode> ExplicitCallType(OptionalField<TypeNode> type) => type.HasValue
            ? OptionalField<TypeNode>.Of(BirGraphValue.CopyType(type.Value)) : OptionalField<TypeNode>.Null;
        static TypeNode[] CopyCallTypes(IEnumerable<TypeNode> types) => types.Select(BirGraphValue.CopyType).ToArray();
        // Preserve the source slots of the selected callable. The appended slot,
        // unlike those operands, belongs to the compiler's physical cold ABI.
        TypeNode[] AppendCompletion(IEnumerable<TypeNode> parameters) => CopyCallTypes(parameters).Append(ContStar()).ToArray();
        TypeNode[] SelectedColdSignature(OptionalField<TypeNode[]> selected, OptionalField<TypeNode[]> signature,
            OptionalField<TypeNode[]> arguments, OptionalField<TypeNode[]> shape, int argumentCount, int witnessCount)
        {
            var parameters = selected.OrDefault() ?? signature.OrDefault() ?? arguments.OrDefault() ?? shape.OrEmpty();
            // The selected descriptor can predate witness materialization. These slots belong
            // to the original argument list, before the cold entry's completion parameter.
            if (witnessCount > 0)
                parameters = ReifiedNullabilityWitnessLowering.FinalizeWitnessVector(parameters, "cold signature",
                    argumentCount, witnessCount, _refs).Value;
            return AppendCompletion(parameters);
        }
        static OptionalField<TypeNode[]> SourceCallTypeArguments(BirGraphValue source) => source.ApplicationTypeArguments.HasValue
            ? OptionalField<TypeNode[]>.Of(CopyCallTypes(source.ApplicationTypeArguments.Value)) : default;

        IBirExpression SuspendValueColdCall(BirFunctionInvoke call, List<IBirStatement> output)
        {
            if (!IsSuspendFunctionType(TypedCallEvalLowering.StaticTypeOf((BirGraphValue)call.Recv.Value))
                && !(call.Recv.Value is BirLocal { Name.HasValue: true } local && IsSuspendFunctionType(FieldType(local.Name.Value))))
                throw new InvalidOperationException("bir2cir: suspend invocation has no suspend function storage");
            var order = EvalOrderOf(call, _isValueFqn).Value;
            var values = order.Operands.Select(operand => operand == null ? null : Rewrite(operand, output)).ToArray();
            var receiver = values[0];
            var invokeArguments = values.Skip(order.ArgumentStart).ToArray();
            var completion = CallCast(ContAny(), new BirThis());
            if (invokeArguments.Length >= 2)
                return CreateAuthoredStatic(new(StartSuspendOwner, "startSuspendUninterceptedOrReturnN",
                    [new TypeNode.Nullable(AnyTn), new TypeNode.Array(new TypeNode.Nullable(AnyTn)),
                        _module.ContinuationOf(new TypeNode.Tv("method", 0))],
                    [receiver, new BirNewArray { Elem = AnyTn, Elems = invokeArguments }, completion], AnyTn, [AnyTn]));
            var parameters = new List<TypeNode> { new TypeNode.Nullable(AnyTn) };
            if (invokeArguments.Length == 1) parameters.Add(new TypeNode.Tv("method", 0));
            parameters.Add(_module.ContinuationOf(new TypeNode.Tv("method", invokeArguments.Length)));
            return CreateAuthoredStatic(new(StartSuspendOwner, "startSuspendUninterceptedOrReturn",
                parameters.ToArray(), [receiver, .. invokeArguments, completion], AnyTn,
                Enumerable.Repeat(AnyTn, invokeArguments.Length + 1).ToArray()));
        }
    }
}
