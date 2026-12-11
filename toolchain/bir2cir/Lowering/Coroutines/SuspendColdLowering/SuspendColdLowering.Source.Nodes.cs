using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    internal sealed partial class SourceFunGen
    {
        static BirLocal Local(string name) => new() { Name = name };
        static BirReturn Ret(IBirExpression value) => new() { Value = OptionalField<IBirExpression>.Of(value) };
        static BirConstant IntConst(int value) => new() { Type = IntTn, Value = new BirLiteral.IntegerLiteral(value) };
        static BirConstant BoolConst(bool value) => new() { Type = BoolTn, Value = new BirLiteral.BooleanLiteral(value) };
        static BirConstant NullConst(TypeNode type) => new() { Type = type, Value = new BirLiteral.NullLiteral() };
        static BirDefaultValue DefaultOf(TypeNode type) => new() { Type = type };
        static BirLabel Label(int id) => new() { Id = id };
        static BirGoto Goto(int id) => new() { Id = id };
        static BirBranchIf BrIf(IBirExpression condition, bool on, int id) => new() {
            Cond = OptionalField<IBirExpression>.Of(condition), On = on, Id = id };
        static BirBinaryOperation BinEq(IBirExpression left, IBirExpression right) => new() {
            Op = "==", Lhs = OptionalField<IBirExpression>.Of(left), Rhs = OptionalField<IBirExpression>.Of(right) };
        static BirStaticFieldGet UnitValue() => ClrMemberResolution.RequestUnitSingleton();
        TypeNode ContAny() => _module.ContinuationOf(AnyTn);
        TypeNode NullableContAny() => new TypeNode.Nullable(_module.ContinuationOf(new TypeNode.Nullable(AnyTn)));
        TypeNode ContUnit() => _module.ContinuationOf(UnitTn);
        TypeNode ContStar() => BirGraphValue.CopyType(_module.ContinuationStar);
        TypeNode.Fqn ResumeResult() => _refs.CompilerRuntimeDeclaration("kotlin.Result") with { Args = [AnyTn] };
        BirCallInstance ResumeContinuation(IBirExpression receiver, IBirExpression result)
        {
            var target = _refs.CompilerRuntimeInstanceSlot(ContinuationFqn, "resumeWith", 1, ownerArity: 1);
            return new BirCallInstance { OwnerType = target.Owner with { Args = [AnyTn] }, DeclarationId = target.Identity,
                Virtual = true, Recv = OptionalField<IBirExpression>.Of(receiver),
                Method = "resumeWith", Sig = new TypeNode[] { ResumeResult() }, Ret = VoidTn, Args = new[] { result } };
        }
        static BirCallStatic Suspended() => LocalRuntimeStaticCalls.KotlinCall(IntrinsicsKtFqn, "get_COROUTINE_SUSPENDED",
            new TypeNode.Fn(false, AnyTn, []), new TypeNode.Fqn("System.Object"), [])
                with { PropertyName = "COROUTINE_SUSPENDED", PropertyAccessor = "get" };
        static BirCallStatic ThrowOnFailure() => LocalRuntimeStaticCalls.KotlinCall(ThrowOnFailureOwner, "throwOnFailure",
            new TypeNode.Fn(false, VoidTn, [AnyTn]), VoidTn, [new TypeNode.Fqn("System.Object")], Local(ResumeResultParameter))
                with { Sig = new TypeNode[] { new TypeNode.Nullable(AnyTn) } };

        BirSetField SetField(string name, IBirExpression value)
        {
            var assignment = new BirSetField { OwnerType = _smTypeInst, Recv = new BirThis(), Name = name,
                Value = OptionalField<IBirExpression>.Of(value) };
            if (IsExactOuterStorage(name)) assignment.Outer = true;
            return LocalFieldDefinitions.Select(assignment, _fields[name]);
        }

        BirFieldGet FieldOf(string name, TypeNode type)
        {
            var field = new BirFieldGet { OwnerType = _smTypeInst, Recv = new BirThis(), Name = name, Ret = type };
            if (IsExactOuterStorage(name)) field.Outer = true;
            return LocalFieldDefinitions.Select(field, _fields[name]);
        }

        BirCallInstance CoroutineContextValue(bool smPath)
        {
            var target = _refs.CompilerRuntimeInstanceSlot(smPath ? ContinuationImplFqn : ContinuationFqn,
                "context", 0, getter: true, ownerArity: smPath ? 0 : 1);
            return new BirCallInstance { OwnerType = target.Owner, DeclarationId = target.Identity, Method = "context",
                PropertyName = "context", PropertyAccessor = "get", Virtual = true,
                Recv = OptionalField<IBirExpression>.Of(smPath ? new BirThis() : Local(CompletionParameter)),
                Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(),
                Ret = _refs.CompilerRuntimeDeclaration(CoroutineContextFqn) };
        }

        // This is the no-SM owning path: it changes the selected read, not the
        // identity of all its surrounding source statements/callables.
        BirGraphValue ReplaceCoroutineContextDirect(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return node;
            if (node is BirCallStatic call && IsCoroutineContextRead(call, _module.SelectedStdlibDeclaration))
                return CoroutineContextValue(false);
            node.VisitChildSlots(slot => slot.Replace(ReplaceCoroutineContextDirect(slot.Value)));
            return node;
        }

        static BirGraphValue MaterializeUnitReturns(BirGraphValue node)
        {
            if (node is IBirExecutablePayload || IsSourceOtherFrame(node)) return node;
            node.VisitChildSlots(slot => slot.Replace(MaterializeUnitReturns(slot.Value)));
            if (node is BirReturn statement && !statement.Value.HasValue) statement.Value = UnitValue();
            else if (node is BirReturnExpression expression && !expression.Value.HasValue) expression.Value = UnitValue();
            return node;
        }

        IBirExpression MissingValuePlaceholder(TypeNode expectedType)
        {
            var type = expectedType ?? throw new NotSupportedException(
                $"bir2cir: suspend-lowering: a result-less suspension-bearing valueBlock in `{DiagOwner}` has no enclosing expected type.");
            return IsUnitTn(type) ? NullConst(type) : DefaultOf(type);
        }
    }
}
