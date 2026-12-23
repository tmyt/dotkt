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
        BirClassDefinition SmType(IBirStatement[] invokeBody, out BirFunctionDeclaration invoke) =>
            BuildMachine(invokeBody, lambda: false, out invoke);
        BirClassDefinition SmTypeLambda(IBirStatement[] invokeBody) => BuildMachine(invokeBody, lambda: true, out _);

        BirClassDefinition BuildMachine(IBirStatement[] invokeBody, bool lambda, out BirFunctionDeclaration invoke)
        {
            var fields = _fieldDecls.ToArray();
            foreach (var field in fields)
                if (IsExactOuterStorage(field.Name.Value)) field.Outer = true;
            var parameters = new List<BirParameter>();
            var assignments = new List<IBirStatement>();
            void Capture(string name, TypeNode type, bool outer)
            {
                var parameter = new BirParameter { Name = name, Type = BirGraphValue.CopyType(type) };
                var value = Local(name);
                if (outer) { parameter.Outer = true; value.Outer = true; }
                parameters.Add(parameter); assignments.Add(SetField(name, value));
            }
            if (lambda)
            {
                foreach (var (name, captureType) in _captures) Capture(name, captureType, IsExactOuterStorage(name));
            }
            else
            {
                if (_isMember) Capture(ThisField, _selfType, true);
                foreach (var parameter in _params) Capture(parameter.Name, parameter.ValueType, false);
            }
            parameters.Add(new BirParameter { Name = CompletionParameter, Type = ContAny() });
            invoke = new BirFunctionDeclaration {
                Name = "invokeSuspend", Static = false, Override = _baseIsLocal, Virtual = false, Abstract = false,
                Vis = "public", Params = new[] { new BirParameter { Name = ResumeResultParameter, Type = AnyTn } },
                Ret = AnyTn, Body = invokeBody, Attrs = Array.Empty<BirAttribute>(),
            };
            if (!_baseIsLocal) PendRuntimeBaseOverride(invoke);
            var methods = new List<BirFunctionDeclaration> { invoke };
            if (lambda) methods.AddRange(CreateMethods());
            methods.AddRange(_awaitResumeMethods);
            var baseArguments = new List<IBirExpression>();
            var baseSignature = new List<TypeNode>();
            if (lambda) { baseArguments.Add(IntConst(_arity)); baseSignature.Add(IntTn); }
            baseArguments.Add(Local(CompletionParameter)); baseSignature.Add(NullableContAny());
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
            if (_arity == 0)
            {
                yield return CreateMethod(new[] { new BirParameter { Name = CompletionParameter, Type = ContStar() } },
                    new IBirStatement[] { Ret(NewSm()) });
                yield break;
            }
            var body = new List<IBirStatement> {
                new BirVariable { Name = StateMachineLocal, Type = _smTypeInst, Init = NewSm() },
            };
            var parameters = new List<BirParameter>();
            var inputs = (_lambda.FuncType.OrDefault() as TypeNode.Fn)?.DelegateParams;
            if (_arity >= 2)
            {
                parameters.Add(new BirParameter { Name = "args", Type = new TypeNode.Array(new TypeNode.Nullable(AnyTn)) });
                for (var index = 0; index < _params.Length; index++)
                    Store(index, new BirArrayGet { Elem = AnyTn, Array = Local("args"), Index = IntConst(index) });
            }
            else
            {
                parameters.Add(new BirParameter { Name = "value", Type = AnyTn });
                Store(0, Local("value"));
            }
            parameters.Add(new BirParameter { Name = CompletionParameter, Type = ContStar() });
            body.Add(Ret(Local(StateMachineLocal)));
            yield return CreateMethod(parameters.ToArray(), body.ToArray());

            void Store(int index, IBirExpression value)
            {
                var parameter = _params[index];
                var parameterType = RequiredParamType(parameter);
                // create receives erased values. Restore the selected parameter
                // view here, independent of the invoking module's storage policy.
                value = CharSeqStringLowering.SnapshotErasedArgument(value, inputs?[index], parameterType)
                    ?? ProjectColdResult(value, BirGraphValue.CopyType(parameterType), _refs);
                body.Add(LocalFieldDefinitions.Select(new BirSetField {
                    OwnerType = _smTypeInst, Recv = Local(StateMachineLocal), Name = parameter.Name,
                    Value = OptionalField<IBirExpression>.Of(value),
                }, _fields[parameter.Name]));
            }
        }

        BirNew NewSm()
        {
            var arguments = new List<IBirExpression>();
            var types = new List<TypeNode>();
            foreach (var (name, type) in _captures)
            { arguments.Add(FieldOf(name, type)); types.Add(BirGraphValue.CopyType(type)); }
            arguments.Add(new BirCast { Type = ContAny(), E = Local(CompletionParameter) }); types.Add(ContAny());
            return AllocateMachine(_smTypeInst, types.ToArray(), arguments.ToArray());
        }

        BirFunctionDeclaration CreateMethod(BirParameter[] parameters, IBirStatement[] body)
        {
            var method = new BirFunctionDeclaration { Name = "create", Static = false, Override = _baseIsLocal,
                Virtual = false, Abstract = false, Vis = "public", Params = parameters,
                Ret = ContUnit(), Body = body, Attrs = Array.Empty<BirAttribute>() };
            if (!_baseIsLocal) PendRuntimeBaseOverride(method);
            return method;
        }

        // The machine overrides a slot the compiler names on the configured
        // stdlib's continuation base. Select that slot where it is authored.
        void PendRuntimeBaseOverride(BirFunctionDeclaration method)
        {
            var owner = _refs.CompilerRuntimeDeclaration(BaseContinuationImplFqn);
            method.PendingOverrideOwner = owner;
            method.PendingOverrideNativeKey = ClrMemberResolution.AuthoredMethodKey(_refs, owner, method.Name.Value, true, 0,
                method.Params.Value.Select(parameter => parameter.Type.Value).ToArray());
        }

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
