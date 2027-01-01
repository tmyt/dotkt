using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ProjectedCallableEntries
{
    void WriteCustomizationBodies(IBirTypeDeclaration owner, BirFunctionDeclaration projected,
        BirFunctionDeclaration core, BirFunctionDeclaration typed,
        BirFunctionDeclaration body, TypeNode[] material, HashSet<string> localTypes)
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
        static IBirStatement[] Return(IBirExpression value) => [new BirReturn { Value = OptionalField<IBirExpression>.Of(value) }];
        static IBirExpression Convert(IBirExpression value, TypeNode from, TypeNode to) =>
            from == to ? value : new BirCast { Type = to, E = OptionalField<IBirExpression>.Of(value) };
        BirCallInstance Call(BirFunctionDeclaration target, TypeNode[] types, IBirExpression[] arguments, bool dispatch) =>
            ClrMemberResolution.SelectedPhysicalInstanceCall(ownerType, target, new BirThis(), arguments,
                Signature(target), Close(target.Ret.Value, types)) with {
                    TypeArgs = types, CalleeRet = target.Ret, Virtual = dispatch, ClrOwnerResolved = true,
                };
        IBirExpression[] Arguments(BirParameter[] operands, BirParameter[] formals, TypeNode[] types) =>
            operands.Select((operand, i) => Convert(Read(operand), ValueType(operand),
                Close(ValueType(formals[i]), types))).ToArray();
        BirMemberReference DelegateMember(TypeNode.Fqn type, bool constructor) =>
            ClrMemberResolution.PhysicalDelegateMember(localTypes, references, type, constructor);

        var coreParameters = core.Params.Value;
        if (!core.Abstract.OrDefault())
        {
            var implementation = coreParameters[^1];
            var delegateType = (TypeNode.Fqn)ValueType(implementation);
            core.Body = Return(new BirDelegateInvoke {
                FuncType = delegateType, InvokeRef = DelegateMember(delegateType, constructor: false),
                Recv = Read(implementation), Args = coreParameters[..^1].Select(parameter => (IBirExpression)Read(parameter)).ToArray(),
            });
        }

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
            // The selected projected slot supplies the implementation;
            // invoking it must not re-enter either virtual entry.
            var invokeBody = Call(body, full, Arguments(typed.Params.Value, body.Params.Value, full), dispatch: false);
            typed.Body = Return(Convert(invokeBody, invokeBody.Ret.Value, typed.Ret.Value));
        }

        var operands = Arguments(projected.Params.Value, coreParameters, material)
            .Append(callback).ToArray();
        var invokeCore = Call(core, material, operands, dispatch: true);
        projected.Body = Return(Convert(invokeCore, invokeCore.Ret.Value, projected.Ret.Value));
    }
}
