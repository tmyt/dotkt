using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    // BuildMachine emits one constructor, also used by lambda create and by
    // callers allocating the machine. Carry that slot, not an overload query.
    internal static BirNew AllocateMachine(TypeNode type, TypeNode[] argumentTypes, IBirExpression[] arguments) => new() {
        Type = type, LocalCtorIndex = 0, ArgTypes = argumentTypes, Args = arguments,
    };

    internal sealed partial class SourceFunGen
    {
        BirClassDefinition SmType(IBirStatement[] invokeBody) => BuildMachine(invokeBody, lambda: false);
        BirClassDefinition SmTypeLambda(IBirStatement[] invokeBody) => BuildMachine(invokeBody, lambda: true);

        BirClassDefinition BuildMachine(IBirStatement[] invokeBody, bool lambda)
        {
            var fields = _fieldDecls.ToArray();
            var parameters = new List<BirParameter>();
            var assignments = new List<IBirStatement>();
            void Capture(BirFieldDeclaration field, string name, TypeNode type)
            {
                var parameter = new BirParameter { Name = name, Type = BirGraphValue.CopyType(type) };
                var value = Local(parameter);
                if (field.Outer.OrDefault()) { parameter.Outer = true; value.Outer = true; }
                parameters.Add(parameter); assignments.Add(SetField(field, value));
            }
            if (lambda)
            {
                for (var index = 0; index < _captures.Length; index++)
                {
                    var field = _captureFields[index];
                    Capture(field, _captures[index].Name.OrDefault(), field.Type.Value);
                }
            }
            else
            {
                if (_isMember) Capture(_receiverField, ThisField, _selfType);
                foreach (var parameter in _params) Capture(_spills[parameter.Binding], parameter.Name, parameter.ValueType);
            }
            var completion = new BirParameter { Name = CompletionParameter, Type = ContAny() };
            parameters.Add(completion);
            var invoke = new BirFunctionDeclaration {
                Name = "invokeSuspend", Static = false, Override = true, Virtual = false, Abstract = false,
                Vis = "public", Params = new[] { new BirParameter { Name = ResumeResultParameter, Type = AnyTn, Binding = _resumeResult } },
                Ret = AnyTn, Body = invokeBody, Attrs = Array.Empty<BirAttribute>(),
            };
            BindRuntimeBaseOverride(invoke, _module.InvokeSuspendSlot);
            var methods = new List<BirFunctionDeclaration> { invoke };
            if (lambda) methods.AddRange(CreateMethods());
            methods.AddRange(_awaitResumeMethods);
            var baseArguments = new List<IBirExpression>();
            var baseSignature = new List<TypeNode>();
            if (lambda) { baseArguments.Add(IntConst(_arity)); baseSignature.Add(IntTn); }
            baseArguments.Add(Local(completion)); baseSignature.Add(NullableContAny());
            var baseName = lambda ? _restrictedBase ? RestrictedSuspendLambdaFqn : SuspendLambdaFqn : ContinuationImplFqn;
            var delegation = baseSignature.ToArray();
            // Named machines use ContinuationImpl's completion-only secondary;
            // lambda machines use the (arity, completion) primary.
            var selectedBase = _module.References.CompilerRuntimeConstructor(baseName, primary: lambda);
            var type = new BirClassDefinition {
                Name = _smType, Kind = "class", Generated = true, Abstract = false, Vis = "public",
                Base = selectedBase.Owner,
                Interfaces = Array.Empty<TypeNode>(), Fields = fields,
                Ctors = new[] { new BirConstructor { Params = parameters.ToArray(), BaseArgs = baseArguments.ToArray(),
                    DelegationSig = delegation, ThisArgs = OptionalField<IBirExpression[]>.Null,
                    DelegationDeclarationId = selectedBase.Identity == null ? default(OptionalField<string>) : selectedBase.Identity,
                    Vis = "public", Body = assignments.ToArray() } },
                Methods = methods.ToArray(), Properties = Array.Empty<BirPropertyDeclaration>(), Attrs = Array.Empty<BirAttribute>(),
            };
            if (!lambda) type.SemanticOwner = _ownerClass ?? _fileClass;
            if (_smAllTps.Count != 0)
                type.TypeParams = _ownerTypeParamDecls.Concat(_methodTypeParamDecls)
                    .Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
            if (_ownerTypeParams.Count != 0) type.OuterTypeParamCount = _ownerTypeParams.Count;
            RebindMethodTypeVariablesToSm(type, _ownerTypeParams.Count);
            if (type.TypeParams.HasValue) OwnerConstrainedMethodLowering.PreserveDispatchBounds(type, type.TypeParams.Value);
            return type;
        }

        IEnumerable<BirFunctionDeclaration> CreateMethods()
        {
            var completion = new BirParameter { Name = CompletionParameter, Type = ContStar() };
            if (_arity == 0)
            {
                yield return CreateMethod([completion], [Ret(NewSm(completion))]);
                yield break;
            }
            var state = Var(StateMachineLocal, _smTypeInst, NewSm(completion));
            var body = new List<IBirStatement>();
            BirParameter values;
            if (_arity >= 2)
            {
                values = new BirParameter { Name = "args", Type = new TypeNode.Array(new TypeNode.Nullable(AnyTn)) };
                // All N-ary values share the same create slot. Its signature
                // cannot reject an erased call with missing or extra arguments.
                body.Add(new BirIf { Branches = new[] { new BirBranch {
                    Cond = Bin("!=", new BirArrayLength { Array = Local(values) }, IntConst(_arity)),
                    Body = new IBirStatement[] { new BirThrow { Value = ClrMemberResolution.CoreConstruction(_refs,
                        "System.ArgumentException", [], []) } },
                } } });
            }
            else values = new BirParameter { Name = "value", Type = AnyTn };
            body.Add(state);
            for (var index = 0; index < _params.Length; index++)
                Store(index, _arity == 1 ? Local(values)
                    : new BirArrayGet { Elem = AnyTn, Array = Local(values), Index = IntConst(index) });
            body.Add(Ret(Local(state)));
            yield return CreateMethod([values, completion], body.ToArray());

            void Store(int index, IBirExpression value)
            {
                var parameter = _params[index];
                var parameterType = RequiredParamType(parameter);
                // create receives erased values. Restore the selected parameter
                // view here, independent of the invoking module's storage policy.
                value = ProjectColdResult(value, BirGraphValue.CopyType(parameterType));
                var field = _spills[parameter.Binding];
                body.Add(LocalFieldDefinitions.Select(new BirSetField {
                    OwnerType = _smTypeInst, Recv = Local(state), Name = field.Name,
                    Value = OptionalField<IBirExpression>.Of(value),
                }, field));
            }
        }

        BirNew NewSm(BirParameter completion)
        {
            var arguments = new List<IBirExpression>();
            var types = new List<TypeNode>();
            foreach (var field in _captureFields)
            {
                var type = field.Type.Value;
                arguments.Add(FieldOf(field, type)); types.Add(BirGraphValue.CopyType(type));
            }
            arguments.Add(new BirCast { Type = ContAny(), E = Local(completion) }); types.Add(ContAny());
            return AllocateMachine(_smTypeInst, types.ToArray(), arguments.ToArray());
        }

        BirFunctionDeclaration CreateMethod(BirParameter[] parameters, IBirStatement[] body)
        {
            var method = new BirFunctionDeclaration { Name = "create", Static = false, Override = true,
                Virtual = false, Abstract = false, Vis = "public", Params = parameters,
                Ret = ContUnit(), Body = body, Attrs = Array.Empty<BirAttribute>() };
            BindRuntimeBaseOverride(method, _module.CreateSlot(_arity));
            return method;
        }

        // Carry the selected Kotlin declaration (local or imported) through physical MethodImpl binding.
        void BindRuntimeBaseOverride(BirFunctionDeclaration method, ReferenceMetadataIndex.RuntimeInstanceSlot slot) =>
            method.ClrBaseImpls = new[] { slot.Bind(new BirMethodImpl {
                Member = slot.Reference is { } selected ? _refs.EmittedMethodOf(selected).Name : slot.Member,
                Arity = 0, Params = method.Params.Value.Select(parameter => BirGraphValue.CopyType(parameter.Type.Value)).ToArray(),
                Ret = BirGraphValue.CopyType(method.Ret.Value),
            }) };

        // This is the original lexical move, not generic callee substitution.
        // In particular a donor lambda declaration keeps its separate frame.
        static void RebindMethodTypeVariablesToSm(BirGraphValue node, int ownerArity)
        {
            if (node == null || node is IBirExecutablePayload) return;
            TypeNode Rebind(TypeNode type) => TypedExecutableFrames.RewriteType(type,
                variable => variable.Scope == "method" ? new TypeNode.Tv("type", ownerArity + variable.I) : null);
            if (node is BirMemberReference reference)
            {
                // The declaring application belongs to the caller. The open
                // parameter and return signatures belong to the linked member.
                if (reference.DeclaringType.HasValue) reference.DeclaringType = Rebind(reference.DeclaringType.Value);
                return;
            }
            if (node is BirNewSuspendLambda { _suspendDeclarationTypeArgs.HasValue: true } lambda)
            {
                if (lambda.TypeArgs.HasValue) lambda.TypeArgs = lambda.TypeArgs.Value.Select(Rebind).ToArray();
                foreach (var value in lambda.CapValues.OrEmpty()) if (value != null) RebindMethodTypeVariablesToSm((BirGraphValue)value, ownerArity);
                if (lambda.FuncType.HasValue) lambda.FuncType = Rebind(lambda.FuncType.Value);
                if (lambda.Sty.HasValue) lambda.Sty = Rebind(lambda.Sty.Value);
                return;
            }
            node.RewriteOwnTypeFieldsInPlace((_, role, type) =>
                IsCalleeFrame(role) ? type : Rebind(type));
            if (node.MaterialMethodArguments is { } material)
                node.MaterialMethodArguments = material.ToDictionary(entry => entry.Key, entry => Rebind(entry.Value));
            node.VisitOwnChildSlots((_, role, slot) => {
                if (!IsCalleeFrame(role)) RebindMethodTypeVariablesToSm(slot.Value, ownerArity);
            });

            static bool IsCalleeFrame(BirGenericFrameRole role) => role is
                BirGenericFrameRole.ReferencedDeclaration or BirGenericFrameRole.ResolvedDeclaration;
        }
    }
}
