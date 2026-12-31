using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ClrGenericScalarFacades
{
    sealed record VirtualBody(SelectedMethod Selected, BirFunctionDeclaration Surface, BirFunctionDeclaration Body);
    readonly Dictionary<MethodDefinitionIdentity, VirtualBody> virtualBodies = new();

    void ProjectVirtual(SelectedMethod selected, FacadeDraft draft, string kotlinName, string name,
        ReferenceMetadataIndex refs, bool referenceBuild)
    {
        var kotlin = selected.Method;
        var surface = draft.Method;
        var identity = RuntimeMethodDefinitions.IdentityOf(surface);
        identity.GeneratedFrom = (MethodRole.ClrVirtual, kotlin.DeclarationId.Value);
        surface.Virtual = kotlin.Virtual;
        surface.Override = kotlin.Override;
        surface.Abstract = kotlin.Abstract;
        surface.ClrFinal = kotlin.ClrFinal;
        if (kotlin.Abstract.OrDefault())
        {
            surface.Body = default;
            kotlin.FacadeModalityFlags |= (int)MemberFlags.FacadeAbstract;
            kotlin.Abstract = false;
            kotlin.Body = referenceBuild ? RefBodySquash.LinkedThrowStubBody(refs) : TypedDispatch(selected, surface);
            return;
        }

        var body = new BirFunctionDeclaration {
            Name = name, Vis = selected.Owner.Type.Kind.OrDefault() == "interface" ? "public" : "protected",
            Static = false, Virtual = false, Override = false, Abstract = false, Generated = true,
            Params = kotlin.Params.Value.Select(p => new BirParameter { Name = p.Name, Binding = p.Binding, Type = p.Type }).ToArray(),
            TypeParams = kotlin.TypeParams.Value.Select(p => (BirTypeParameter)p.DeepClone()).ToArray(),
            Ret = kotlin.Ret,
        };
        RuntimeMethodDefinitions.IdentityOf(body).GeneratedFrom = (MethodRole.KotlinBase, kotlin.DeclarationId.Value);
        virtualBodies.Add(RuntimeMethodDefinitions.IdentityOf(kotlin), new(selected, surface, body));
        if (draft.Forwarder is BirCallInstance call) SelectBody(call, body);
        publications.Add(new(selected, kotlinName, body));
    }

    static void SelectBody(BirCallInstance call, BirFunctionDeclaration body)
    {
        call.Method = body.Name;
        call.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(body);
        call.Virtual = false;
    }

    internal void PublishVirtualBodies(IReadOnlyList<BirFileDeclaration> roots, bool referenceBuild,
        IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs)
    {
        if (virtualBodies.Count == 0) return;
        foreach (var root in roots)
            root.Visit(node => {
                if (node is BirCallInstance { LocalMethodDefinition: { } target } call && call.Super.OrDefault()
                    && virtualBodies.TryGetValue(target, out var entry)) SelectBody(call, entry.Body);
            });
        foreach (var (selected, surface, body) in virtualBodies.Values)
        {
            var kotlin = selected.Method;
            body.Body = kotlin.Body;
            body.HostedSourceOrigin = kotlin.HostedSourceOrigin;
            HostedDefinitionOrigins.Forward(kotlin);
            if (referenceBuild) continue;
            foreach (var parameter in kotlin.Params.Value) parameter.Binding = new BirLocalBinding();
            kotlin.Body = DispatchWithKotlinBody(selected, surface, body, localTypes, refs);
        }
        virtualBodies.Clear();
    }

    static IBirStatement[] DispatchWithKotlinBody(SelectedMethod selected, BirFunctionDeclaration surface,
        BirFunctionDeclaration body, IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs)
    {
        var kotlin = selected.Method;
        var owner = new TypeNode.Fqn(selected.Owner.Name) { LocalDefinition = true };
        var exact = new BirCallInstance {
            Target = BirInstanceTarget.Lowered(owner), LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(body),
            Method = body.Name, Sig = body.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(),
            Args = kotlin.Params.Value.Select(p => (IBirExpression)new BirLocal { Binding = p.Binding }).ToArray(),
            TypeArgs = kotlin.TypeParams.Value.Select((_, i) => (TypeNode)new TypeNode.Tv("method", i)).ToArray(),
            Ret = body.Ret, CalleeRet = body.Ret, Recv = new BirThis(), Virtual = false,
        };
        IBirStatement[] direct = SignatureValueTypes.IsVoid(body.Ret.Value)
            ? [new BirExpressionStatement { Expr = exact }, new BirReturn()]
            : [new BirReturn { Value = exact }];
        if (surface.ClrFinal.OrDefault()) return direct;

        var frame = kotlin.NullableRepresentationFrame.Value;
        var ordinary = Enumerable.Range(0, frame.SourceArity)
            .Select(i => (TypeNode)new TypeNode.Tv("method", frame.SourcePosition(i))).ToArray();
        TypeNode Close(TypeNode type) => FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(type, [], ordinary);
        var signature = surface.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray();
        var function = BirTypeLowering.SelectedDelegateCarrier(Close(surface.Ret.Value), signature.Select(Close).ToArray(), refs);
        var ctor = ClrMemberResolution.DelegateConstructorReference(localTypes, refs, function);
        BirNewBoundDelegate Capture(bool dispatch) => new() {
            OwnerType = owner, CalleeOwner = owner, Recv = new BirThis(), Method = surface.Name,
            TypeArgs = ordinary, Sig = signature, CalleeRet = surface.Ret,
            LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(surface), Virtual = dispatch,
            FuncType = function, DelegateCtorRef = (BirMemberReference)ctor.DeepClone(), SourceClrBoundary = true,
        };
        var same = ClrMemberResolution.DelegateTargetEquals(localTypes, refs, Capture(false), Capture(true));
        return [new BirIf { Branches = new[] { new BirBranch { Cond = same, Body = direct } } },
            .. TypedDispatch(selected, surface)];
    }

    static IBirStatement[] TypedDispatch(SelectedMethod selected, BirFunctionDeclaration surface)
    {
        var kotlin = selected.Method;
        var frame = kotlin.NullableRepresentationFrame.Value;
        var ordinary = Enumerable.Range(0, frame.SourceArity)
            .Select(i => (TypeNode)new TypeNode.Tv("method", frame.SourcePosition(i))).ToArray();
        TypeNode Close(TypeNode type) => FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(type, [], ordinary);
        var signature = surface.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray();
        var arguments = kotlin.Params.Value.Select((p, i) => {
            var local = new BirLocal { Binding = p.Binding };
            return signature[i] is TypeNode.Tv
                ? (IBirExpression)new BirCast { Type = Close(signature[i]), E = local, BoxPhysical = true } : local;
        }).ToArray();
        var owner = new TypeNode.Fqn(selected.Owner.Name) { LocalDefinition = true };
        var call = new BirCallInstance {
            Target = BirInstanceTarget.Lowered(owner),
            LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(surface),
            Method = surface.Name, TypeArgs = ordinary, Args = arguments,
            Sig = signature, Ret = Close(surface.Ret.Value), CalleeRet = surface.Ret,
            Recv = new BirThis(), Virtual = true,
        };
        if (SignatureValueTypes.IsVoid(surface.Ret.Value))
            return [new BirExpressionStatement { Expr = call }];
        IBirExpression value = surface.Ret.Value is TypeNode.Tv
            ? new BirCast { Type = kotlin.Ret.Value, E = call, BoxPhysical = true } : call;
        return [new BirReturn { Value = OptionalField<IBirExpression>.Of(value) }];
    }
}
