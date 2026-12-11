using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    internal sealed partial class SourceFunGen
    {
        internal TypeNode ProjectedRootResult { get; private set; }
        internal bool UsesGenericTaskRoot { get; private set; }

        BirFunctionDeclaration BuildBridge(BirFunctionDeclaration cold, TypeNode view = null, string viewId = null, string viewName = null)
        {
            var isUnit = view == null && IsUnitTn(_resultType) && !_resultNullable && !_m.DotktValueReturn.OrDefault();
            var result = view ?? (IsUnitTn(_resultType) ? UnitTn : _taskResultType);
            var resultSlot = BirTypeLowering.AsReadonlyResultSlot(result);
            var taskType = new TypeNode.Fqn(_taskBcl, new[] { resultSlot });
            var taskReturn = isUnit ? new TypeNode.Fqn(_taskBcl) : taskType;
            var method = new BirFunctionDeclaration {
                Name = _name, Static = _memberAbstract ? false : !_isMember,
                Override = _memberOverride, Virtual = _memberAbstract || _memberVirtual,
                Abstract = _memberAbstract, ObjectOverride = false,
                SuspendBridge = true, SuspendResult = BirGraphValue.CopyType(_logicalSuspendResult),
                Vis = _physicalSlotBridge ? _physicalSlotVisibility ?? "private" : "public",
                Params = CloneNamedParameters(), Ret = taskReturn, Body = Array.Empty<IBirStatement>(),
                Attrs = Array.Empty<BirAttribute>(),
            };
            if (!_memberAbstract || view != null)
            {
                var tcs = new TypeNode.Fqn(_tcsBcl, new[] { resultSlot });
                bool text = StringCharSequenceBridge.CanRestoreMaterializedValue(view == null ? _resultType : AnyTn, result);
                if (text) ProjectedRootResult = result is TypeNode.Nullable nullable ? nullable.Of : result;
                else UsesGenericTaskRoot = true;
                var root = text ? new TypeNode.Fqn(TextRootFqn)
                    : new TypeNode.Fqn(RootContinuationFqn, new[] { resultSlot });
                var body = BridgePrelude(tcs, root);
                body.Add(new BirVariable { Name = BridgeResultLocal, Type = AnyTn, Init = Suspended() });
                body.Add(new BirTry {
                    Type = VoidTn,
                    Body = new IBirStatement[] { new BirSetLocal { Name = BridgeResultLocal, Value = OptionalField<IBirExpression>.Of(BridgeColdCall(cold, view != null)) } },
                    Catches = new[] { new BirCatch { ExcType = new TypeNode.Fqn("kotlin.Throwable"), Var = BridgeExceptionLocal,
                        Body = new IBirStatement[] {
                            new BirExpressionStatement { Expr = RootResumeFailure() },
                            new BirSetLocal { Name = BridgeResultLocal, Value = Suspended() },
                        } } },
                });
                var skip = NextLabel();
                body.Add(BrIf(new BirBinaryOperation { Op = "===", Lhs = Local(BridgeResultLocal), Rhs = Suspended() }, true, skip));
                IBirExpression value = ProjectColdResult(Local(BridgeResultLocal), resultSlot);
                body.Add(new BirExpressionStatement { Expr = TcsCall(tcs, "TrySetResult", resultSlot, value) });
                body.Add(Label(skip));
                IBirExpression task = ClrMemberResolution.Authored(_refs, new BirPropertyGet { Type = tcs, Name = "Task",
                    Static = false, Recv = Local(TaskCompletionSourceLocal), Ret = taskType });
                if (isUnit) task = new BirCast { Type = taskReturn, E = OptionalField<IBirExpression>.Of(task) };
                body.Add(Ret(task));
                method.Body = body.ToArray();
            }
            if (view == null) FinishBridgeDeclaration(method, taskReturn);
            else
            {
                method.ProjectedTaskView = (ProjectedCallableEntries.EntryId(_declarationId), viewId);
                method.Generated = true; method.Override = false; method.Abstract = false; method.Virtual = false; method.Vis = "private";
                method.TypeParams = _methodTypeParamDecls.Select(p => (BirTypeParameter)p.DeepClone()).ToArray();
                if (view is TypeNode.Tv)
                    method.TypeParams = method.TypeParams.Value.Append(new BirTypeParameter { Name = "TCompletion" }).ToArray();
                method.Name = viewName;
            }
            return method;
        }

        // Build the selected completion view while suspend lowering still owns root creation,
        // failure binding and result materialization. Only projected slot bodies consume it.
        IEnumerable<BirFunctionDeclaration> TaskViews(BirFunctionDeclaration cold)
        {
            if (!_isMember || _declarationId == null || _typeParams.Count == 0 || _physicalSlotBridge || _m.Overrides.OrEmpty().Length == 0) yield break;
            var names = ((SourceFunctionInput.Named)_input).Owner.Methods.OrEmpty().Select(m => m.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
            var edges = _m.Overrides.OrEmpty().Where(o => o.DeclarationId.HasValue && o.Owner.OrDefault() is TypeNode.Fqn)
                .Select(o => (Id: o.DeclarationId.Value, Owner: (TypeNode.Fqn)o.Owner.Value)).Distinct().ToArray();
            int ordinal = 0;
            foreach (var id in edges.Select(e => e.Id).Distinct(StringComparer.Ordinal))
            {
                var local = _module.TaskSlot(id);
                TypeNode result; string declaringOwner;
                if (local != null)
                {
                    declaringOwner = local.Owner.Name.Value;
                    var storage = ResultStorageTypeSource(local.Method.SuspendRet.OrDefault());
                    if (storage == null) continue;
                    result = local.Method.SuspendTaskResult.OrDefault() ?? storage;
                }
                else if (_refs.TryDeclarationSignatureSlot(id, out var slot) && slot.IsInterface &&
                    slot.Return is TypeNode.Fqn { Args: [var element] } task &&
                    ReferenceMetadataReader.StripGenericArity(task.Name) == TaskBclFqn)
                {
                    declaringOwner = slot.Owner; result = element;
                }
                else continue;
                bool usesOwner = false;
                BirGraphNameFields.VisitTypeNodes(result, t => usesOwner |= t is TypeNode.Tv { Scope: "type" });
                var views = usesOwner ? _module.TaskSlotOwners(_ownerClass, declaringOwner, id, local != null, edges)
                    .Select(s => SupertypeGraph.SubstOwnerTvs(result, s.Args ?? [])).Distinct() : new[] { result };
                // Only the final interface slot owns the physical completion type.
                // Leave the ordinary root open; text restoration is a distinct body.
                foreach (var view in views.Select(t => StringCharSequenceBridge.CanRestoreMaterializedValue(AnyTn, t)
                    ? t : new TypeNode.Tv("method", _methodTypeParamDecls.Length)).Distinct())
                {
                    string name;
                    do name = _name + "$taskView" + ordinal++; while (!names.Add(name));
                    yield return BuildBridge(cold, view, id, name);
                }
            }
        }

        List<IBirStatement> BridgePrelude(TypeNode tcs, TypeNode.Fqn root) => new() {
            new BirVariable { Name = TaskCompletionSourceLocal, Type = tcs,
                Init = ClrMemberResolution.Authored(_refs, new BirNewClr { Type = tcs, ArgTypes = Array.Empty<TypeNode>(),
                    Args = Array.Empty<IBirExpression>() }) },
            new BirVariable { Name = RootContinuationLocal, Type = root,
                Init = new BirNew { Type = root, ConstructorDeclarationId = RootConstructorIdentity(root),
                    ArgTypes = new[] { tcs }, Args = new IBirExpression[] { Local(TaskCompletionSourceLocal) } } },
        };

        void FinishBridgeDeclaration(BirFunctionDeclaration method, TypeNode.Fqn taskReturn)
        {
            method.LocalMethodDefinition = _m.LocalMethodDefinition;
            if (_typeParams.Count > 0) method.TypeParams = _methodTypeParamDecls.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
            if (_generated) method.Generated = true;
            if (!_generated && _m.SlotSourceOrigin is { Slot.ParameterIndex: null } result)
            {
                // The source-facing Task replacement preserves method parameter order, but its CLR return
                // slot is new. Transfer the lexical proof only for the logical result, not any CLR slot.
                var sourceFrame = _m.TypeParams.OrEmpty();
                var bridgeFrame = method.TypeParams.OrEmpty();
                if (sourceFrame.Length == bridgeFrame.Length)
                {
                    for (int i = 0; i < sourceFrame.Length; i++)
                        bridgeFrame[i].SlotBinderOrigin = sourceFrame[i].SlotBinderOrigin;
                    method.SlotSourceOrigin = result with { LogicalResultOnly = true };
                }
            }
            CarrySourceDeclaration(method);
            CarryKotlinDeclarationMetadata(method);
            CarryOverrideMarkers(method);
            CarryPhysicalSlotFacts(method, false);
            // The return-site carrier describes the Kotlin result, not the physical Task wrapper.
            method.RetCtxFnType = _m.RetCtxFnType;
            if (TaskReturnNullableFlags(taskReturn) is { } flags) method.RetNullableFlags = flags;
            if (_resultNullableGeneric != null) method.NullableGenericRet = BirGraphValue.CopyType(_resultNullableGeneric);
            if (_companionReceiver.HasValue) method.CompanionReceiver = BirGraphValue.CopyType(_companionReceiver.Value);
            if (_companionSourceName.HasValue) method.CompanionSourceName = _companionSourceName;
            if (_companionMemberKind.HasValue) method.CompanionMemberKind = _companionMemberKind;
            if (_declarationId != null)
            {
                method.DeclarationId = _declarationId;
                method.DeclarationSourceName = _declarationSourceName
                    ?? throw new InvalidOperationException("suspend declaration identity has no frontend source name");
            }
            if (_explicitClrName != null) method.ExplicitClrName = _explicitClrName;
            if (IsNothingTn(_resultType)) method.RetNothing = true;
            _methodProjections.Add(new(_m, method));
        }

        int[] TaskReturnNullableFlags(TypeNode.Fqn taskReturn)
        {
            if (taskReturn.Args == null) return null;
            var result = taskReturn.Args[0];
            if (_resultNullable && result is not TypeNode.Nullable) result = new TypeNode.Nullable(result);
            return NullableFlags.ComputeValues(new TypeNode.Fqn(taskReturn.Name, new[] { result }),
                _isValueFqn, NullableFlags.Convention.ClrSignature,
                type => BirTypeLowering.AnnotationArguments(type,
                    new BirTypeLowering.PhysicalTypeContext(_refs, isValue: _isValueFqn, localTypes: _localTypeFqns)));
        }

        IBirExpression BridgeColdCall(BirFunctionDeclaration cold, bool taskView = false)
        {
            var args = _params.Select(parameter => (IBirExpression)Local(parameter.Name))
                .Append(new BirCast { Type = ContAny(), E = Local(RootContinuationLocal) }).ToArray();
            var signature = _params.Select(parameter => BirGraphValue.CopyType(parameter.DeclarationType)).Append(ContAny()).ToArray();
            var typeArguments = _typeParams.Count > 0
                ? OptionalField<TypeNode[]>.Of(Enumerable.Range(0, _typeParams.Count).Select(index => (TypeNode)new TypeNode.Tv("method", index)).ToArray())
                : default;
            if (_isMember)
                return new BirCallInstance {
                    TaskBridgeColdInvocation = taskView,
                    OwnerType = _selfType, Virtual = false, ClrOwnerResolved = true, Recv = new BirThis(),
                    Method = cold.Name, Sig = signature, Args = args, Ret = AnyTn, TypeArgs = typeArguments,
                    SelectedGenericCallable = ForwarderEntry(true),
                    LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(cold),
                    DeclarationId = cold.DeclarationId,
                };
            return new BirCallStatic {
                OwnerType = _staticMember && _ownerClass != null ? OptionalField<TypeNode>.Of(_selfType) : OptionalField<TypeNode>.Null,
                CalleeOwner = _staticMember && _ownerClass != null ? _selfType : new TypeNode.Fqn(_fileClass),
                Method = cold.Name, Sig = signature, Args = args, Ret = AnyTn, TypeArgs = typeArguments,
                LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(cold),
                DeclarationId = cold.DeclarationId,
            };
        }

        BirCallInstance RootResumeFailure() => ResumeContinuation(
            new BirCast { Type = ContAny(), E = Local(RootContinuationLocal) },
            CompanionFactoryCall("kotlin.Result", "failure", new TypeNode[] { AnyTn },
                new TypeNode[] { new TypeNode.Fqn("kotlin.Throwable") }, new IBirExpression[] { Local(BridgeExceptionLocal) },
                ResumeResult()));

        BirNativeInstance TcsCall(TypeNode owner, string method, TypeNode argumentType, IBirExpression argument) =>
            ClrMemberResolution.Authored(_refs, new BirNativeInstance {
                Type = owner, Method = method, Recv = Local(TaskCompletionSourceLocal),
                ArgTypes = new[] { argumentType }, Args = new[] { argument }, Ret = BoolTn,
            });

        BirFunctionDeclaration DrainMain(BirFunctionDeclaration cold)
        {
            var tcs = new TypeNode.Fqn(_tcsBcl, new[] { UnitTn });
            var task = new TypeNode.Fqn(_taskBcl, new[] { UnitTn });
            var root = new TypeNode.Fqn(RootContinuationFqn, new[] { UnitTn });
            var plan = _refs.ResolveAwaitable(_taskBcl, 1) ?? throw new InvalidOperationException(
                $"suspend main drain: '{_taskBcl}<Unit>' has no conforming GetAwaiter in referenced metadata");
            var awaiter = CloseAwaitTemplate(plan.AwaiterTemplate, task, Array.Empty<TypeNode>());
            var body = BridgePrelude(tcs, root);
            body.Add(new BirVariable { Name = BridgeResultLocal, Type = AnyTn, Init = OptionalField<IBirExpression>.Of(BridgeColdCall(cold)) });
            var skip = NextLabel();
            body.Add(BrIf(new BirBinaryOperation { Op = "===", Lhs = Local(BridgeResultLocal), Rhs = Suspended() }, false, skip));
            var taskValue = ClrMemberResolution.Authored(_refs, new BirPropertyGet { Type = tcs, Name = "Task",
                Static = false, Recv = Local(TaskCompletionSourceLocal), Ret = task });
            var getAwaiter = BuildGetAwaiter(plan, task, awaiter, taskValue, captureValue: null,
                resultTok: UnitTn, methodTypeArgs: Array.Empty<TypeNode>());
            body.Add(new BirExpressionStatement { Expr = ClrMemberResolution.Authored(_refs, new BirNativeInstance { Type = awaiter,
                Method = "GetResult", Recv = OptionalField<IBirExpression>.Of(getAwaiter), ArgTypes = Array.Empty<TypeNode>(),
                Args = Array.Empty<IBirExpression>(), Ret = UnitTn }) });
            body.Add(Label(skip));
            return new BirFunctionDeclaration { Name = _name, EntryPoint = true, Static = true, Override = false, Virtual = false,
                DeclarationId = _m.DeclarationId, DeclarationSourceName = _m.DeclarationSourceName, ExplicitClrName = _m.ExplicitClrName,
                Abstract = false, ObjectOverride = false, Vis = "public", Params = CloneNamedParameters(),
                Ret = UnitTn, Body = body.ToArray(),
                Attrs = EntryPointApartment.ForDrain(_m, _refs) };
        }
    }
}
