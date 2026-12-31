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
        if (kotlin.Mods.OrDefault() is { } mods && mods.Override.OrDefault()
            && !mods.Open.OrDefault() && !kotlin.Abstract.OrDefault())
            kotlin.ClrFinal = true;
        surface.ClrFinal = kotlin.ClrFinal;
        var definition = RuntimeMethodDefinitions.IdentityOf(kotlin);
        virtualBodies.Add(definition, new(selected, surface, null));
        if (kotlin.Abstract.OrDefault())
        {
            surface.Body = default;
            kotlin.FacadeModalityFlags |= (int)MemberFlags.FacadeAbstract;
            kotlin.Abstract = false;
            kotlin.Body = referenceBuild ? RefBodySquash.LinkedThrowStubBody(refs)
                : ReturnTyped(kotlin, surface, TypedCall(selected, surface));
            return;
        }

        // A sealed slot is already its own exact implementation.
        if (surface.ClrFinal.OrDefault() || selected.Owner.Type is BirClassDefinition type && type.Final.OrDefault()) return;
        var body = new BirFunctionDeclaration {
            Name = name, Vis = selected.Owner.Type.Kind.OrDefault() == "interface" ? "public" : "protected",
            Static = false, Virtual = false, Override = false, Abstract = false, Generated = true,
            Params = kotlin.Params.Value.Select(p => new BirParameter { Name = p.Name, Binding = p.Binding, Type = p.Type }).ToArray(),
            TypeParams = kotlin.TypeParams.Value.Select(p => (BirTypeParameter)p.DeepClone()).ToArray(),
            Ret = kotlin.Ret,
        };
        RuntimeMethodDefinitions.IdentityOf(body).GeneratedFrom = (MethodRole.KotlinBase, kotlin.DeclarationId.Value);
        virtualBodies[definition] = new(selected, surface, body);
        if (draft.Forwarder is BirCallInstance call) SelectBody(call, body);
        publications.Add(new(selected, kotlinName, body));
    }

    static void SelectBody(BirCallInstance call, BirFunctionDeclaration body)
    {
        call.Method = body.Name;
        call.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(body);
        call.Virtual = false;
    }

    // Project an explicit MethodImpl through the same selected declaration.
    // Implicit CLR matching is insufficient: two different interfaces may
    // publish the same CLR name and signature for distinct Kotlin members.
    OptionalField<BirMethodImpl[]> SurfaceEdges(BirMethodImpl[] edges, ReferenceMetadataIndex refs)
    {
        var projected = new List<BirMethodImpl>();
        foreach (var edge in edges)
        {
            var owner = (TypeNode.Fqn)edge.Owner.Value;
            TypeNode Close(TypeNode slot) => SupertypeGraph.SubstOwnerTvs(slot, owner.Args ?? []);
            if (edge.LocalMethodDefinition is { } local && virtualBodies.TryGetValue(local, out var pair))
            {
                var slot = pair.Surface;
                projected.Add(new BirMethodImpl {
                    LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(slot),
                    Owner = owner, Member = slot.Name, Arity = slot.TypeParams.OrEmpty().Length,
                    Params = slot.Params.Value.Select(p => Close(FunctionSignatureIdentity.SignatureType(p))).ToArray(),
                    Ret = Close(slot.Ret.Value),
                });
            }
            else if (edge.SelectedReferenceMethod is { } declaration
                && refs.GeneratedMember(declaration, MethodRole.ClrVirtual) is { } selected)
            {
                var signature = refs.LinkMethodSignature(selected, required: true);
                projected.Add(new BirMethodImpl {
                    SelectedReferenceMethod = selected,
                    Owner = owner, Member = selected.Name, Arity = selected.GetGenericArguments().Length,
                    Params = signature.Parameters.Select(Close).ToArray(), Ret = Close(signature.Return),
                });
            }
        }
        return projected.Count == 0 ? default : OptionalField<BirMethodImpl[]>.Of(projected.ToArray());
    }

    internal void PublishVirtualBodies(IReadOnlyList<BirFileDeclaration> roots, bool referenceBuild,
        IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs)
    {
        if (virtualBodies.Count == 0) return;
        foreach (var root in roots)
            root.Visit(node => {
                if (node is BirCallInstance { LocalMethodDefinition: { } target } call && call.Super.OrDefault()
                    && virtualBodies.TryGetValue(target, out var entry) && entry.Body != null)
                    SelectBody(call, entry.Body);
            });
        foreach (var (selected, surface, body) in virtualBodies.Values)
        {
            var kotlin = selected.Method;
            surface.ClrInterfaceImpls = SurfaceEdges(kotlin.ClrInterfaceImpls.OrEmpty(), refs);
            surface.ClrBaseImpls = SurfaceEdges(kotlin.ClrBaseImpls.OrEmpty(), refs);
            if (body == null) continue;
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
        var owner = selected.Owner.Self();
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

        var dispatch = TypedCall(selected, surface);
        var ordinary = dispatch.TypeArgs.Value;
        var signature = dispatch.Sig.Value;
        TypeNode Close(TypeNode type) => FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(type, [], ordinary);
        // Compare the two bindings of the same declared slot, not the class
        // of the receiver. An inheriting CLR class may still use our body.
        // Only a real override may force publication to e.g. string[].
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
            .. ReturnTyped(kotlin, surface, dispatch)];
    }

    static BirCallInstance TypedCall(SelectedMethod selected, BirFunctionDeclaration surface)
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
        var owner = selected.Owner.Self();
        return new BirCallInstance {
            Target = BirInstanceTarget.Lowered(owner),
            LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(surface),
            Method = surface.Name, TypeArgs = ordinary, Args = arguments,
            Sig = signature, Ret = Close(surface.Ret.Value), CalleeRet = surface.Ret,
            Recv = new BirThis(), Virtual = true,
        };
    }

    static IBirStatement[] ReturnTyped(BirFunctionDeclaration kotlin, BirFunctionDeclaration surface, BirCallInstance call)
    {
        if (SignatureValueTypes.IsVoid(surface.Ret.Value))
            return [new BirExpressionStatement { Expr = call }];
        IBirExpression value = surface.Ret.Value is TypeNode.Tv
            ? new BirCast { Type = kotlin.Ret.Value, E = call, BoxPhysical = true } : call;
        return [new BirReturn { Value = OptionalField<IBirExpression>.Of(value) }];
    }
}
