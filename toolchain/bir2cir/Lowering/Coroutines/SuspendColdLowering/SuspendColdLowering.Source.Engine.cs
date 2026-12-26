using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    internal sealed partial class SourceFunGen
    {
        const string RoleLocal = "local variable", RoleParam = "parameter", RoleCapture = "captured variable",
            RoleMachinery = "state-machine slot", RoleAwaited = "awaited value", RoleCondResult = "conditional-result temporary", RoleReturn = "result";

        internal SourceBuildResult Build()
        {
            var methods = new List<BirFunctionDeclaration>();
            var types = new List<IBirTypeDeclaration>();
            CheckSuspendAbi();
            if (_memberAbstract)
            {
                var cold = ColdEntryAbstract();
                methods.Add(cold);
                if (WantsBridge)
                {
                    var task = BuildBridge(cold);
                    PublishInheritedSuspendEntries(task, cold);
                    methods.Add(task);
                    methods.AddRange(TaskViews(cold));
                }
                return Finish();
            }
            if (_stubReason is { } reason)
            {
                if (_isLambda)
                {
                    _module.Diagnostic?.Invoke(new(BirLoweringDiagnosticKind.Warning,
                        $"bir2cir: WARNING suspend-lowering: suspend lambda '{_smType}' is not segmentable "
                        + $"({reason}) — emitting a call-time-throw SuspendLambda state machine. The lambda COMPILES; invoking it throws NotSupportedException."));
                    AllocateLambdaCaptures();
                    foreach (var parameter in _params) Spill(parameter.Binding, parameter.Name, parameter.ValueType, RoleParam);
                    var stub = new List<IBirStatement> { new BirExpressionStatement { Expr = ThrowOnFailure() } };
                    stub.AddRange(UnsupportedThrowBody($"{_smType}: {reason} — this suspend lambda is not supported by bir2cir's cold-lowering."));
                    types.Add(SmTypeLambda(stub.ToArray()));
                    return Finish();
                }
                _module.Diagnostic?.Invoke(new(BirLoweringDiagnosticKind.Warning,
                    $"bir2cir: WARNING suspend-lowering: '{(_ownerClass ?? _fileClass)}.{_name}' is not segmentable "
                    + $"({reason}) — emitting a call-time-throw cold entry. The suspend fun COMPILES; invoking it throws NotSupportedException."));
                AddColdEntry(ColdEntryStub(reason));
                return Finish();
            }

            // The transition owns the one move (or registered independent birth
            // for a retained runtime original), before any body transformation.
            var body = _module.AcquireBody(_input);
            if (IsUnitTn(_resultType))
                for (var index = 0; index < body.Length; index++) body[index] = (IBirStatement)MaterializeUnitReturns((BirGraphValue)body[index]);
            var hasSuspension = body.Any(statement => HasSuspensionSource((BirGraphValue)statement));
            if (hasSuspension)
            {
                _label = MaxLabelId(body) + 1000;
                body = FlattenSuspendingLoops(body);
                TypedEscapingFinally.ApplyOwned(TypedProtectedRegions.Statements(body), IsUnitTn(_resultType) ? AnyTn : _resultType,
                    _refs, physicalMembers: false);
                _label = Math.Max(_label, MaxLabelId(body) + 1000);
                body = HoistSuspendingCatches(body);
            }
            _needSuspendGuard = hasSuspension && HasSuspendingFinally(body);
            if (!_isLambda && !hasSuspension)
            {
                AddColdEntry(ColdEntryDirect(body)); return Finish();
            }
            if (!hasSuspension) _label = MaxLabelId(body) + 1000;
            var mutableBody = body.ToList();
            TypedPhysicalValueCoercion.AllocateNativeLocals(body.Cast<BirGraphValue>(),
                _params.Select(parameter => parameter.Declaration).ToArray(), mutableBody);
            body = mutableBody.ToArray();
            var live = SuspendLiveness.Analyze(body);
            _stateField = AllocateField(StateLabelField, IntTn, RoleMachinery);
            if (_isMember) _receiverField = AllocateField(ThisField, _selfType, RoleMachinery, outer: true);
            if (_isLambda) AllocateLambdaCaptures();
            foreach (var parameter in _params) Spill(parameter.Binding, parameter.Name, RequiredParamType(parameter), RoleParam);
            foreach (var (binding, name, type, role) in live.DeclaredVars)
            {
                _localTypes[binding] = type;
                if (live.LivesAcrossSuspension(binding))
                    Spill(binding, name, type, role ?? RoleLocal, live.FirstSuspensionAcross(binding), roleNamesIt: role != null);
            }
            var lowered = new List<IBirStatement>();
            foreach (var statement in body) EmitStmt(statement, lowered);
            if (IsUnitTn(_resultType)) lowered.Add(Ret(UnitValue()));
            var invoke = new List<IBirStatement>();
            if (_needSuspendGuard) invoke.Add(Var(SuspendingLocal, BoolTn, BoolConst(false)) with { Binding = _suspending });
            if (_dispatch.Count > 0)
            {
                // Suspension points arm the field for the next invocation. This invocation
                // keeps its incoming route until it reaches the final resume label.
                invoke.Add(Var(ResumeStateLocal, IntTn, FieldOf(_stateField)) with { Binding = _resumeState });
                invoke.AddRange(_dispatch.Select(ResumeBranch));
            }
            invoke.Add(new BirExpressionStatement { Expr = ThrowOnFailure() });
            invoke.AddRange(lowered);
            // Resume labels are physical invocation boundaries, not new source
            // declarations. Never publish a pre-resume slot's default value.
            var invokeBody = invoke.ToArray();
            invokeBody = SourceScopeBinding.SplitRangesAtLabels(invokeBody, _dispatch.Select(route => route.label).ToHashSet(), IsSourceOtherFrame);
            AssertLocalsResolved(invokeBody);
            if (_isLambda) types.Add(SmTypeLambda(invokeBody));
            else
            {
                types.Add(SmType(invokeBody, out var machineEntry));
                AddColdEntry(ColdEntrySm(machineEntry));
            }
            return Finish();

            void AddColdEntry(BirFunctionDeclaration cold)
            {
                methods.Add(cold);
                if (IsEntryPoint) methods.Add(DrainMain(cold));
                if (WantsBridge) { methods.Add(BuildBridge(cold)); methods.AddRange(TaskViews(cold)); }
            }
            SourceBuildResult Finish() => new(methods, types, NeedsRootContinuation, _methodProjections);
        }

        string DiagOwner => _isLambda ? _smType : (_ownerClass ?? _fileClass) + "." + _name;
        string PositionPrefix
        {
            get
            {
                var position = _m?.Pos.OrDefault();
                return FieldLegality.PosPrefix(position?.F.OrDefault(), position?.L.HasValue == true ? position.L.Value : null);
            }
        }
        bool IsByRefLikeFqn(TypeNode.Fqn type) => _refs?.IsByRefLikeFqn(type) == true;
        void Spill(BirLocalBinding binding, string name, TypeNode type, string role, string across = null,
            bool roleNamesIt = false)
            => _spills.Add(binding, AllocateField(name, type, role, across, roleNamesIt: roleNamesIt));

        void AllocateLambdaCaptures()
        {
            // Capture operands and machine constructor fields share the descriptor order.
            // The enclosing receiver has a selected field, but no local binding in the donor body.
            _captureFields = new BirFieldDeclaration[_captures.Length];
            for (var index = 0; index < _captures.Length; index++)
            {
                var capture = _captures[index];
                var outer = capture.Outer.OrDefault();
                var field = AllocateField(capture.Name.OrDefault(), capture.Type.OrDefault(), RoleCapture, outer: outer);
                _captureFields[index] = field;
                if (outer) _capturedOuter = field;
                else _spills.Add(capture.Binding.Value, field);
            }
        }

        BirFieldDeclaration AllocateField(string name, TypeNode type, string role, string across = null,
            bool outer = false, bool roleNamesIt = false)
        {
            name ??= "slot";
            var why = FieldLegality.Classify(type, IsByRefLikeFqn, out var offending);
            if (why != FieldRejection.None)
                throw new NotSupportedException(FieldLegality.SuspendMessage(PositionPrefix, DiagOwner, role,
                    roleNamesIt ? null : name, type, offending, why, across));
            if (type == null) throw new NotSupportedException(
                $"bir2cir: {PositionPrefix}suspend-lowering: in `{DiagOwner}`, the {role} `{name}` lives across a suspension but carries no static type, "
                + "so its state-machine field would be untyped — an earlier lowering dropped the type.");
            var physical = name;
            for (var suffix = 1; !_allocatedFieldNames.Add(physical); suffix++) physical = name + "$" + suffix;
            var field = new BirFieldDeclaration { Name = physical, Type = BirGraphValue.CopyType(type), Vis = "internal" };
            if (outer) field.Outer = true;
            _fieldDecls.Add(field);
            return field;
        }
        void CheckSuspendAbi()
        {
            void Check(string role, string name, TypeNode type)
            {
                var why = FieldLegality.Classify(type, IsByRefLikeFqn, out var offending);
                if (why != FieldRejection.None) throw new NotSupportedException(
                    FieldLegality.SuspendAbiMessage(PositionPrefix, DiagOwner, role, name, type, offending, why));
            }
            foreach (var parameter in _params) Check(RoleParam, parameter.Name, RequiredParamType(parameter));
            if (_captures != null)
                foreach (var capture in _captures) Check(RoleCapture, capture.Name.OrDefault(), capture.Type.OrDefault());
            Check(RoleReturn, "<result>", _resultType);
        }
        TypeNode VarType(BirVariable variable) => variable.Type.OrDefault() ?? throw new NotSupportedException(
            $"bir2cir: {PositionPrefix}suspend-lowering: in `{DiagOwner}`, the local `{variable.Name.OrDefault()}` is declared with no type, "
            + "so the slot that holds it across a suspension would be untyped — an earlier lowering dropped the type.");
        TypeNode RequiredParamType(SourceParameter parameter) => parameter.ValueType ?? throw new NotSupportedException(
            $"bir2cir: {PositionPrefix}suspend-lowering: in `{DiagOwner}`, parameter `{parameter.Name}` carries no static type — an earlier lowering dropped it.");
        BirVariable LocalVar(BirVariable variable, IBirExpression value)
        {
            variable.Type = BirGraphValue.CopyType(VarType(variable)); variable.Init = OptionalField<IBirExpression>.Of(value);
            variable.Role = default; variable.Outer = default; variable.JoinNullBranch = default; variable.SuspendFnTypePre = default;
            if (!variable._callEvalTemporary.OrDefault()) variable._callEvalTemporary = default;
            return variable;
        }

        void EmitStmt(IBirStatement statement, List<IBirStatement> output)
        {
            switch (statement)
            {
                case BirVariable variable:
                {
                    var type = VarType(variable);
                    // Intrinsic blocks can introduce fresh locals after liveness ran.
                    _localTypes[variable.Binding.Value] = type;
                    var value = variable.Init.HasValue ? Rewrite(variable.Init.Value, output, type) : DefaultOf(type);
                    if (HasFieldStorage(variable.Binding.OrDefault()))
                    {
                        var store = SetField(variable.Binding.Value, value);
                        if (variable._callEvalTemporary.OrDefault()) store._callEvalTemporary = true;
                        output.Add(store);
                    }
                    else output.Add(LocalVar(variable, value));
                    return;
                }
                case BirSetLocal store:
                {
                    var value = Rewrite(store.Value.OrDefault(), output, RequiredSlotType(store.Binding.Value));
                    if (HasFieldStorage(store.Binding.OrDefault())) output.Add(SetField(store.Binding.Value, value));
                    else { store.Value = OptionalField<IBirExpression>.Of(value); output.Add(store); }
                    return;
                }
                case BirReturn result:
                    result.Value = result.Value.HasValue ? OptionalField<IBirExpression>.Of(Rewrite(result.Value.Value, output,
                        IsUnitTn(_resultType) ? UnitTn : _resultType)) : UnitValue(); output.Add(result); return;
                case BirExpressionStatement expression:
                    expression.Expr = OptionalField<IBirExpression>.Of(Rewrite(expression.Expr.OrDefault(), output, UnitTn)); output.Add(expression); return;
                case BirBlock block: foreach (var child in block.Body.OrEmpty()) EmitStmt(child, output); return;
                case BirLabel or BirGoto: output.Add(statement); return;
                case BirBranchIf branch:
                    branch.Cond = OptionalField<IBirExpression>.Of(Rewrite(branch.Cond.OrDefault(), output, BoolTn)); output.Add(branch); return;
                case BirTry region: EmitTry(region, output); return;
                default: output.Add((IBirStatement)RewriteNode((BirGraphValue)statement, output)); return;
            }
        }

        void EmitTry(BirTry region, List<IBirStatement> output)
        {
            if (!HasOwnSuspensionSource(region.Body.OrEmpty())) { output.Add((BirTry)RewriteNoSpill(region)); return; }
            var entry = NextLabel(); output.Add(Label(entry));
            output.Add(new BirExpressionStatement { Expr = NullConst(AnyTn) });
            var inner = new List<(int state, int label)>(); _tryStack.Push((inner, entry));
            var body = new List<IBirStatement>();
            foreach (var statement in region.Body.OrEmpty()) EmitStmt(statement, body);
            _tryStack.Pop();
            var dispatch = inner.Select(ResumeBranch).ToList();
            dispatch.AddRange(body); region.Body = dispatch.ToArray();
            foreach (var handler in region.Catches.OrEmpty())
            {
                var statements = new List<IBirStatement>();
                foreach (var statement in handler.Body.OrEmpty()) EmitStmt(statement, statements);
                handler.Body = statements.ToArray();
            }
            if (region.Finally.HasValue)
            {
                var statements = new List<IBirStatement>();
                foreach (var statement in region.Finally.Value) EmitStmt(statement, statements);
                if (_needSuspendGuard)
                {
                    var skip = NextLabel(); statements.Insert(0, BrIf(Local(_suspending), true, skip)); statements.Add(Label(skip));
                }
                region.Finally = statements.ToArray();
            }
            region.Catches = region.Catches.OrEmpty(); region.SuspendFnTypePre = default;
            output.Add(region);
        }

        IBirExpression RewriteNoSpill(IBirExpression expression) => (IBirExpression)RewriteNoSpill((BirGraphValue)expression);
        BirGraphValue RewriteNoSpill(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return node;
            if (node is BirThis self && _stateMachineSelf.Contains(self)) return self;
            if (IsSuspendedRead(node)) return Suspended();
            if (node is BirLocal local && HasFieldStorage(local.Binding.OrDefault())) return FieldOf(local.Binding.Value);
            if (node is BirSetLocal store && HasFieldStorage(store.Binding.OrDefault())) return SetField(store.Binding.Value, RewriteNoSpill(store.Value.OrDefault()));
            if (node is BirVariable variable)
            {
                var value = variable.Init.HasValue ? RewriteNoSpill(variable.Init.Value) : DefaultOf(VarType(variable));
                return HasFieldStorage(variable.Binding.OrDefault()) ? SetField(variable.Binding.Value, value) : LocalVar(variable, value);
            }
            if (node is BirThis) return _isMember ? FieldOf(_receiverField) : (BirGraphValue)CapturedOuterField() ?? node;
            if (VisitOuterCaptureInputs(node, slot => slot.Replace(RewriteNoSpill(slot.Value)))) return node;
            if (IsContextRead(node)) return CoroutineContextValue(true);
            node.VisitChildSlots(slot => slot.Replace(RewriteNoSpill(slot.Value)));
            return node;
        }

        IBirExpression Rewrite(IBirExpression expression, List<IBirStatement> output, TypeNode expectedType = null) =>
            (IBirExpression)RewriteNode((BirGraphValue)expression, output, expectedType);
        BirGraphValue RewriteNode(BirGraphValue node, List<IBirStatement> output, TypeNode expectedType = null)
        {
            if (node == null || node is IBirExecutablePayload) return node;
            if (node is BirThis self && _stateMachineSelf.Contains(self)) return self;
            if (IsSuspendedRead(node)) return Suspended();
            if (node is BirLocal local && HasFieldStorage(local.Binding.OrDefault())) return FieldOf(local.Binding.Value);
            if (node is BirSetLocal store && HasFieldStorage(store.Binding.OrDefault()))
                return SetField(store.Binding.Value, Rewrite(store.Value.OrDefault(), output, RequiredSlotType(store.Binding.Value)));
            if (node is BirVariable variable)
            {
                var value = variable.Init.HasValue ? Rewrite(variable.Init.Value, output, VarType(variable)) : DefaultOf(VarType(variable));
                return HasFieldStorage(variable.Binding.OrDefault()) ? SetField(variable.Binding.Value, value) : LocalVar(variable, value);
            }
            if (node is BirThis) return _isMember ? FieldOf(_receiverField) : (BirGraphValue)CapturedOuterField() ?? node;
            if (VisitOuterCaptureInputs(node, slot => slot.Replace(RewriteNode(slot.Value, output)))) return node;
            if (IsContextRead(node)) return CoroutineContextValue(true);
            if (SuspendIntrinsic(node) is { } intrinsic) return (BirGraphValue)EmitSuspendCoroutineCall(node, intrinsic, output);
            // Only a suspension moves statements out of an expression. A return, throw
            // or jump stays at its evaluation site: TypedPhysicalOperandNormalization
            // gives it an empty stack after the operands before it have run.
            if (node is BirValueBlock block && HasOwnSuspensionSource(block))
            {
                SourceScopeBinding.BeginLifted(block, output);
                foreach (var statement in block.Stmts.OrEmpty()) EmitStmt(statement, output);
                var result = block.Result.HasValue ? Rewrite(block.Result.Value, output, expectedType) : MissingValuePlaceholder(expectedType);
                return (BirGraphValue)SourceScopeBinding.FinishLifted(block, result);
            }
            if (IsAwaitMarkerSource(node)) return (BirGraphValue)EmitAwaitPoint(node, output);
            if (node is BirCallStatic or BirCallInstance or BirFunctionInvoke or BirNativeStatic or BirNativeInstance or BirGenericStatic or BirGenericInstance
                && TrySourceSuspension(node, out _)) return (BirGraphValue)EmitSuspensionPoint(node, output, expectedType);
            if (node is BirConditional conditional && HasOwnSuspensionSource(conditional))
                return (BirGraphValue)EmitCondValue(conditional, output, expectedType);
            var slots = new List<(string Field, BirGraphSlot Slot)>();
            node.VisitOwnChildSlots((field, _, slot) => slots.Add((field, slot)));
            // A type test or reference comparison observes the Kotlin value, not
            // an adapter that might be needed for a later interface invocation.
            var operandType = node is BirIsInstance || node is BirBinaryOperation op && op.Op.OrDefault() is "===" or "!=="
                ? AnyTn : null;
            foreach (var (_, slot) in slots.OrderBy(item => SuspendLiveness.OperandRank(item.Field)))
                slot.Replace(RewriteNode(slot.Value, output, operandType));
            return node;
        }

        IBirExpression EmitCondValue(BirConditional conditional, List<IBirStatement> output, TypeNode destination)
        {
            var type = FrameType((BirGraphValue)conditional) ?? throw new NotSupportedException(
                $"bir2cir: suspend-lowering: a conditional expression in `{(_ownerClass ?? _fileClass)}.{_name}` carries no result type of its own "
                + $"and neither branch yields one (`then` = {Kind((BirGraphValue)conditional.Then.OrDefault())}, `else` = {Kind((BirGraphValue)conditional.Else.OrDefault())}), "
                + "so the temporary that carries its value through the lowering would be untyped. An earlier lowering dropped a branch's type, or a branch's node kind needs an arm in bir-common/NodeType.cs.");
            var field = AllocateField("__cond$" + ++_condCounter, type, RoleCondResult, SuspendedCalleeInSource(conditional));
            var otherwise = NextLabel(); var end = NextLabel();
            output.Add(BrIf(Rewrite(conditional.Cond.OrDefault(), output, BoolTn), false, otherwise));
            EmitCondBranch(conditional.Then.OrDefault(), output, field, type); output.Add(Goto(end)); output.Add(Label(otherwise));
            EmitCondBranch(conditional.Else.OrDefault(), output, field, type); output.Add(Label(end));
            return FieldOf(field);
        }

        void EmitCondBranch(IBirExpression branch, List<IBirStatement> output, BirFieldDeclaration field, TypeNode type)
        {
            IBirExpression value;
            var scope = branch as BirValueBlock;
            if (branch is BirValueBlock block)
            {
                SourceScopeBinding.BeginLifted(block, output);
                foreach (var statement in block.Stmts.OrEmpty()) EmitStmt(statement, output);
                value = block.Result.HasValue ? Rewrite(block.Result.Value, output, type) : NullConst(type);
            }
            else value = Rewrite(branch, output, type);
            switch (value)
            {
                case BirThrowExpression thrown: output.Add(new BirThrow { Value = OptionalField<IBirExpression>.Of(SourceScopeBinding.FinishLifted(scope, thrown.Value.Value)) }); return;
                case BirReturnExpression result: output.Add(new BirReturn { Value = OptionalField<IBirExpression>.Of(SourceScopeBinding.FinishLifted(scope, result.Value.OrDefault() ?? UnitValue())) }); return;
            }
            value = SourceScopeBinding.FinishLifted(scope, value);
            output.Add(SetField(field, value));
        }

        bool IsSuspendedRead(BirGraphValue node) => node is BirCallStatic call
            && IsSelectedCoroutineGetter(call, _module.SelectedStdlibDeclaration, IntrinsicsKtFqn, "COROUTINE_SUSPENDED");
        bool IsContextRead(BirGraphValue node) => node is BirCallStatic call
            && IsCoroutineContextRead(call, _module.SelectedStdlibDeclaration);
        TypeNode FrameType(IBirExpression expression) => FrameType((BirGraphValue)expression);
        TypeNode FrameType(BirGraphValue node)
        {
            if (node is BirLocal local && SlotType(local.Binding.OrDefault()) is { } type) return type;
            return BirNodeType.Of(node as BirGraphNode, child => FrameType((BirGraphValue)child),
                BirTypeLowering.PrimitiveArrayElement, _module.References);
        }
        static string Kind(BirGraphValue node) => (node as BirGraphNode)?.Tag ?? "<none>";
        bool HasFieldStorage(BirLocalBinding binding) => binding != null && _spills.ContainsKey(binding);
        TypeNode SlotType(BirLocalBinding binding) => binding == null ? null
            : _spills.TryGetValue(binding, out var field) ? field.Type.Value : _localTypes.GetValueOrDefault(binding);
        TypeNode RequiredSlotType(BirLocalBinding binding) => SlotType(binding) ?? throw new NotSupportedException(
            $"bir2cir: suspend-lowering: selected local slot in `{DiagOwner}` carries no static type.");
        IBirExpression CapturedOuterField()
        {
            if (!_isLambda) return null;
            if (_capturedOuter != null) return FieldOf(_capturedOuter);
            throw new NotSupportedException($"bir2cir: suspend-lowering: lambda `{DiagOwner}` reads its enclosing receiver but carries no outer:true capture descriptor");
        }
    }
}
