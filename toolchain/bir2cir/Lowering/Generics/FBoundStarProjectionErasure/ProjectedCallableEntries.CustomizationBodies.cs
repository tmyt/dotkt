using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ProjectedCallableEntries
{
    IBirStatement[] InvokeImplementation(BirFunctionDeclaration core, HashSet<string> localTypes)
    {
        var arguments = ForwardArguments(core);
        var callback = (TypeNode.Fqn)SignatureValueTypes.Of(core.Params.Value[^1].Type.Value);
        var invoke = new BirDelegateInvoke {
            FuncType = callback, InvokeRef = ClrMemberResolution.PhysicalDelegateMember(localTypes, references, callback, constructor: false),
            Recv = OptionalField<IBirExpression>.Of(arguments[^1]), Args = arguments[..^1],
        };
        return SignatureValueTypes.IsVoid(core.Ret.Value)
            ? [new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(invoke) }, new BirReturn()]
            : [new BirReturn { Value = OptionalField<IBirExpression>.Of(invoke) }];
    }

    void WriteCustomizationBodies(IBirTypeDeclaration owner, BirFunctionDeclaration projected,
        BirFunctionDeclaration core, BirFunctionDeclaration typed,
        BirFunctionDeclaration body, TypeNode[] material, HashSet<string> localTypes, BirMethodImpl slot = null,
        string taskSource = null)
    {
        if (referenceBuild)
        {
            projected.Body = RefBodySquash.LinkedThrowStubBody(references);
            if (!core.Abstract.OrDefault()) core.Body = RefBodySquash.LinkedThrowStubBody(references);
            if (typed != null) typed.Body = RefBodySquash.LinkedThrowStubBody(references);
            return;
        }

        var ownerType = OpenOwner(owner);
        var full = projected.TypeParams.OrEmpty().Select((_, i) => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
        static TypeNode Close(TypeNode type, TypeNode[] arguments) => CapturedGenericInvocation.Map(type,
            variable => variable.Scope == "method" ? arguments[variable.I] : variable);
        static TypeNode[] Signature(BirFunctionDeclaration method) =>
            method.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray();
        static TypeNode ValueType(BirParameter parameter) => SignatureValueTypes.Of(parameter.Type.Value);
        static BirLocal Read(BirParameter parameter) => new() { Binding = parameter.Binding };
        static IBirStatement[] Finish(IBirExpression value, TypeNode result) => SignatureValueTypes.IsVoid(result)
            ? [new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(value) }, new BirReturn()]
            : [new BirReturn { Value = OptionalField<IBirExpression>.Of(value) }];
        static IBirExpression Convert(IBirExpression value, TypeNode from, TypeNode to) =>
            from == to || SignatureValueTypes.IsVoid(from) && SignatureValueTypes.IsVoid(to) ? value
                : new BirCast { Type = to, E = OptionalField<IBirExpression>.Of(value) };
        BirCallInstance Call(BirFunctionDeclaration target, TypeNode[] types, IBirExpression[] arguments, bool dispatch) =>
            ClrMemberResolution.SelectedPhysicalInstanceCall(ownerType, target, new BirThis(), arguments,
                Signature(target), Close(target.Ret.Value, types)) with {
                    TypeArgs = types, CalleeRet = target.Ret, Virtual = dispatch, ClrOwnerResolved = true,
                };
        IBirExpression[] Arguments(BirParameter[] operands, BirParameter[] formals, TypeNode[] types, bool import) =>
            operands.Select((operand, i) => {
                if (taskSource != null && taskInputs.TryTaskInput(taskSource, i, out _, out var toKotlin, out var toClr))
                    return (import ? toKotlin : toClr)(Read(operand));
                return Convert(Read(operand), ValueType(operand), Close(ValueType(formals[i]), types));
            }).ToArray();
        BirMemberReference DelegateMember(TypeNode.Fqn type, bool constructor) =>
            ClrMemberResolution.PhysicalDelegateMember(localTypes, references, type, constructor);

        var coreParameters = core.Params.Value;
        if (!core.Abstract.OrDefault()) core.Body = InvokeImplementation(core, localTypes);

        var callbackType = (TypeNode.Fqn)Close(ValueType(coreParameters[^1]), material);
        IBirExpression callback;
        if (body == null)
            callback = new BirConstant { Type = callbackType, Value = new BirLiteral.NullLiteral() };
        else
        {
            callback = new BirNewBoundDelegate {
                Recv = new BirThis(), OwnerType = ownerType, CalleeOwner = ownerType,
                Method = typed.Name, LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(typed),
                FuncType = callbackType, TypeArgs = full, Virtual = false,
                Sig = Signature(typed), CalleeRet = typed.Ret, ClrOwnerResolved = true,
                DelegateCtorRef = DelegateMember(callbackType, constructor: true),
                InvokeRef = DelegateMember(callbackType, constructor: false),
                SourceClrBoundary = true,
            };
            // A direct core's callback always selects the nonvirtual body.
            // An interface callback instead enters the class dispatch family.
            var invokeBody = Call(body, full, Arguments(typed.Params.Value, body.Params.Value, full, true),
                dispatch: slot != null && body.Virtual.OrDefault() && !body.ClrFinal.OrDefault());
            typed.Body = Finish(Convert(invokeBody, invokeBody.Ret.Value, typed.Ret.Value), typed.Ret.Value);
        }

        var operands = Arguments(projected.Params.Value, coreParameters, material, false)
            .Append(callback).ToArray();
        var invokeCore = slot == null ? Call(core, material, operands, dispatch: true)
            : new BirCallInstance {
                Recv = new BirThis(), Virtual = true, ClrOwnerResolved = true,
                Target = BirInstanceTarget.Lowered((TypeNode.Fqn)slot.Owner.Value),
                LocalMethodDefinition = slot.LocalMethodDefinition,
                MemberRef = RuntimeMethodDefinitions.SelectedInterfaceDelegateTarget(slot, localTypes, references),
                Method = slot.Member, Sig = slot.Params, Args = operands, TypeArgs = material,
                CalleeRet = slot.Ret, Ret = Close(slot.Ret.Value, material),
            };
        projected.Body = Finish(Convert(invokeCore, invokeCore.Ret.Value, projected.Ret.Value), projected.Ret.Value);
    }
}
