using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ClrGenericScalarFacades
{
    sealed record VirtualBody(SelectedMethod Selected, BirFunctionDeclaration Surface, BirFunctionDeclaration Body);
    readonly Dictionary<MethodDefinitionIdentity, VirtualBody> virtualBodies = new();

    // An override may close an owner bound (R : T) to Any. It still belongs
    // to the original slot's material/proof dispatch contract. Do not install
    // an independent scalar dispatch slot just because the bound disappeared.
    static Func<string, bool> MaterialSlots(SelectedMethod[] methods, IEnumerable<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs, GenericRepresentationPolicy values)
    {
        // A split class/interface constraint already has a dispatch family.
        // Use the same frame decision here as when emitting ConstraintEntry;
        // an importing module sees that decision through the selected link.
        var kinds = ProjectedCallableEntries.LocalKinds(roots);
        bool HasProofFrame(BirFunctionDeclaration method) =>
            ProjectedCallableEntries.MethodFrame(method, method.NullableRepresentationFrame.OrDefault(), kinds, refs, values) != null;
        var local = methods.Select(m => m.Method)
            .Where(m => m.TypeParams.OrEmpty().Length > 0 && m.DeclarationId.HasValue)
            .ToDictionary(m => m.DeclarationId.Value, StringComparer.Ordinal);
        var decisions = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool UsesMaterialSlot(string id)
        {
            if (decisions.TryGetValue(id, out var value)) return value;
            return decisions[id] = local.TryGetValue(id, out var method)
                ? method.OwnerDependentSourceSlots is { Count: > 0 } || HasProofFrame(method)
                    || method.SignatureOverrideDeclarations.OrEmpty().Any(UsesMaterialSlot)
                : refs.ProjectedEntry(id) != null;
        }
        return UsesMaterialSlot;
    }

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
            HostedDefinitionOrigins.Forward(kotlin);
            kotlin.Body = referenceBuild ? RefBodySquash.LinkedThrowStubBody(refs)
                : ReturnTyped(kotlin, surface, TypedCall(selected, surface), refs);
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

    sealed record SlotProjection(BirMethodImpl Slot, NullableRepresentationFrame Frame, BirTypeParameter[] Parameters,
        bool[] DisallowNullInputs);

    SlotProjection ProjectEdge(BirMethodImpl edge, ReferenceMetadataIndex refs)
    {
        var owner = (TypeNode.Fqn)edge.Owner.Value;
        TypeNode Close(TypeNode type) => SupertypeGraph.SubstOwnerTvs(type, owner.Args ?? []);
        var slot = new BirMethodImpl { Owner = owner };
        NullableRepresentationFrame frame;
        BirTypeParameter[] rows;
        bool[] disallowNull;
        if (edge.LocalMethodDefinition is { } local && virtualBodies.TryGetValue(local, out var pair))
        {
            var surface = pair.Surface;
            frame = pair.Selected.Method.NullableRepresentationFrame.Value;
            rows = surface.TypeParams.OrEmpty();
            slot.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(surface);
            slot.Member = surface.Name;
            slot.Params = surface.Params.Value.Select(p => Close(FunctionSignatureIdentity.SignatureType(p))).ToArray();
            var attribute = ClrMemberResolution.CoreOwner(refs, DisallowNullType);
            disallowNull = surface.Params.Value.Select(p => HasDisallowNull(p, attribute, refs)).ToArray();
            slot.Ret = Close(surface.Ret.Value);
        }
        else if (edge.SelectedReferenceMethod is { } declaration
            && refs.GeneratedMember(declaration, MethodRole.ClrVirtual) is { } selected)
        {
            var signature = refs.LinkMethodSignature(selected, required: true);
            rows = refs.SelectedPhysicalMethodTypeParameters(selected);
            frame = refs.NullableMethodFrame(ReferenceMetadataReader.ReadMethodDefinitionId(declaration))
                ?? new NullableRepresentationFrame(rows.Length, []);
            slot.SelectedReferenceMethod = selected;
            slot.Member = selected.Name;
            slot.Params = signature.Parameters.Select(Close).ToArray();
            var attribute = refs.CoreType(DisallowNullType);
            disallowNull = selected.GetParameters().Select(p =>
                p.GetCustomAttributesData().Any(a => a.AttributeType == attribute)).ToArray();
            slot.Ret = Close(signature.Return);
        }
        else return null;
        slot.Arity = rows.Length;
        return new(slot, frame, KotlinOverrideSlotBridge.SubstituteOwnerTypeParameterConstraints(rows, owner.Args ?? []),
            disallowNull);
    }

    // The actual implementation may be an inherited forwarding method, a
    // default override or a covariant bridge. It is the MethodImpl edge, not
    // the presence of a source declaration on its body, that owns the slot.
    void ProjectImplementations(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs, bool referenceBuild,
        IReadOnlySet<string> localTypes, PhysicalDelegateDeclarations declarations)
    {
        foreach (var owner in Owners(roots))
        {
            if (owner.Type == null) continue;
            var names = owner.Methods.Select(m => m.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
            string Allocate()
            {
                for (int i = 0; ; ++i)
                    if (names.Add("dotkt$interface$" + i)) return "dotkt$interface$" + i;
            }
            foreach (var method in owner.Methods)
            {
                if (method.ClrInterfaceImpls.OrEmpty().Length == 0 && method.ClrBaseImpls.OrEmpty().Length == 0)
                    continue;
                virtualBodies.TryGetValue(RuntimeMethodDefinitions.IdentityOf(method), out var projected);
                BirFunctionDeclaration SurfaceFor(SlotProjection view, bool interfaceSlot)
                {
                    var slot = view.Slot;
                    var target = projected?.Surface;
                    var selected = new SelectedMethod(owner, method, method.Name.Value);
                    if (target == null)
                    {
                        // A concrete implementation can explicitly fill an inherited
                        // slot. An abstract one cannot: there is no body to forward
                        // to, and a private proxy would hide the CLR override point.
                        if (method.Abstract.OrDefault())
                            throw new InvalidOperationException($"Cannot expose inherited CLR virtual '{owner.Name}.{slot.Member.Value}' "
                                + $"(generic arity {view.Parameters.Length}): no unambiguous abstract override. Use a distinct @ClrName for conflicting declarations.");
                        var arguments = Enumerable.Range(0, view.Frame.PhysicalArity)
                            .Select(i => (TypeNode)new TypeNode.Tv("method", view.Frame.PhysicalSlot(i).SourceIndex)).ToArray();
                        var parameters = slot.Params.Value.Select((type, i) => new BirParameter {
                            Name = method.Params.Value[i].Name, Type = BirGraphValue.CopyType(type),
                        }).ToArray();
                        var signature = method.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray();
                        // Even when the body is a generated covariant bridge, this
                        // entry implements the selected CLR declaration's contract.
                        var checks = new List<IBirStatement>();
                        for (var i = 0; i < parameters.Length; i++)
                            if (view.DisallowNullInputs[i])
                                RequireNonNull(parameters[i], checks, refs, referenceBuild);
                        var draft = Forward(owner, method, refs, referenceBuild, view.Parameters, arguments,
                            signature, method.Ret.Value, parameters, slot.Ret.Value, checks,
                            slot.Params.Value.Select(type => SignatureValueTypes.Of(type) is TypeNode.Tv or TypeNode.Array).ToArray(), slot.Ret.Value is TypeNode.Tv, []);
                        BindArrayArguments(selected, selected.Name, draft, view.Frame, refs, _ => Allocate());
                        target = draft.Method;
                        target.Name = Allocate();
                        target.Vis = "private";
                        target.Virtual = true;
                        target.Abstract = false;
                        target.ClrFinal = interfaceSlot || method.ClrFinal.OrDefault();
                        target.Attrs = default;
                        target.RetAttrs = default;
                        publications.Add(new(selected, selected.Name, target));
                    }
                    return target;
                }

                foreach (var edge in method.ClrBaseImpls.OrEmpty())
                {
                    if (ProjectEdge(edge, refs) is not { } view) continue;
                    var target = SurfaceFor(view, false);
                    target.ClrBaseImpls = target.ClrBaseImpls.OrEmpty().Append(view.Slot).ToArray();
                }
                var retained = new List<BirMethodImpl>();
                foreach (var edge in method.ClrInterfaceImpls.OrEmpty())
                {
                    if (ProjectEdge(edge, refs) is not { } view)
                    {
                        retained.Add(edge);
                        continue;
                    }
                    var target = SurfaceFor(view, true);
                    target.ClrInterfaceImpls = target.ClrInterfaceImpls.OrEmpty().Append(view.Slot).ToArray();
                    var selected = new SelectedMethod(owner, method, method.Name.Value);
                    if (owner.Type is not BirClassDefinition type || type.Final.OrDefault())
                    {
                        retained.Add(edge);
                        continue;
                    }
                    var bridge = InterfaceDispatch(owner, Allocate(), method, target, edge, view,
                        localTypes, refs, declarations, referenceBuild);
                    publications.Add(new(selected, selected.Name, bridge));
                }
                if (retained.Count != method.ClrInterfaceImpls.OrEmpty().Length)
                    method.ClrInterfaceImpls = retained.Count == 0 ? default : OptionalField<BirMethodImpl[]>.Of(retained.ToArray());
            }
        }
    }

    // The CLR can reimplement an interface on a subclass without changing
    // the class slot. Keep the two dispatch decisions independent. A Kotlin
    // implementation receives its erased arguments only while the public
    // interface still dispatches to that same implementation.
    static BirFunctionDeclaration InterfaceDispatch(Owner owner, string name, BirFunctionDeclaration method,
        BirFunctionDeclaration expected, BirMethodImpl erased, SlotProjection view,
        IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs, PhysicalDelegateDeclarations declarations,
        bool referenceBuild)
    {
        // The MethodImpl must reproduce the interface signature, including
        // its modifiers. The implementation may have different discriminators
        // for overloads that only meet in this class.
        var parameters = erased.Params.Value.Select((type, i) => new BirParameter {
            Name = method.Params.Value[i].Name, Type = BirGraphValue.CopyType(type),
        }).ToArray();
        var bridge = new BirFunctionDeclaration {
            Name = name, Generated = true, Vis = "private", Static = false, Virtual = true, ClrFinal = true,
            Abstract = false, Ret = erased.Ret, Params = parameters, ClrInterfaceImpls = new[] { erased },
            TypeParams = method.TypeParams.Value.Select(p => (BirTypeParameter)p.DeepClone()).ToArray(),
        };
        if (referenceBuild)
        {
            bridge.Body = RefBodySquash.LinkedThrowStubBody(refs);
            return bridge;
        }
        var self = owner.Self();
        var slot = view.Slot;
        var actual = RuntimeMethodDefinitions.SelectedInterfaceDelegateTarget(slot, localTypes, refs);
        var physical = Enumerable.Range(0, view.Frame.PhysicalArity)
            .Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
        var ordinary = view.Frame.OrdinaryArguments(physical);
        var native = TypedDispatch(bridge, (TypeNode.Fqn)slot.Owner.Value, slot.Member.Value, slot.Params.Value,
            slot.Ret.Value, ordinary, slot.LocalMethodDefinition, actual);
        var direct = new BirCallInstance {
            Target = BirInstanceTarget.Lowered(self), Method = method.Name, Recv = new BirThis(),
            LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(method),
            Sig = method.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(),
            TypeArgs = physical, CalleeRet = method.Ret, Ret = method.Ret,
            Args = parameters.Select(p => (IBirExpression)new BirLocal { Binding = p.Binding }).ToArray(),
            Virtual = method.Virtual.OrDefault() && !method.ClrFinal.OrDefault(),
        };
        bridge.Body = GuardedDispatch(owner, bridge, native, expected, direct, localTypes, refs, declarations);
        return bridge;
    }

    internal void PublishVirtualBodies(IReadOnlyList<BirFileDeclaration> roots, bool referenceBuild,
        IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs, PhysicalDelegateDeclarations declarations)
    {
        ProjectImplementations(roots, refs, referenceBuild, localTypes, declarations);
        foreach (var root in roots)
            root.Visit(node => {
                if (node is BirCallInstance { LocalMethodDefinition: { } target } call && call.Super.OrDefault()
                    && virtualBodies.TryGetValue(target, out var entry) && entry.Body != null)
                    SelectBody(call, entry.Body);
            });
        foreach (var (selected, surface, body) in virtualBodies.Values)
        {
            var kotlin = selected.Method;
            if (body == null) continue;
            body.Body = kotlin.Body;
            body.HostedSourceOrigin = kotlin.HostedSourceOrigin;
            HostedDefinitionOrigins.Forward(kotlin);
            if (referenceBuild) continue;
            foreach (var parameter in kotlin.Params.Value) parameter.Binding = new BirLocalBinding();
            kotlin.Body = DispatchWithKotlinBody(selected, surface, body, localTypes, refs, declarations);
        }
        virtualBodies.Clear();
    }

    static IBirStatement[] DispatchWithKotlinBody(SelectedMethod selected, BirFunctionDeclaration surface,
        BirFunctionDeclaration body, IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs,
        PhysicalDelegateDeclarations declarations)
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
        return GuardedDispatch(selected.Owner, kotlin, TypedCall(selected, surface), surface, exact, localTypes, refs, declarations);
    }

    // Reuse the same dispatch test for a late, projected family. An ordinary
    // CLR override gets its nominal arguments. An inherited Kotlin body must
    // still receive the original storage and material witnesses.
    internal static IBirStatement[] ProjectedDispatch(BirFileDeclaration file, IBirTypeDeclaration type,
        BirFunctionDeclaration projected, BirFunctionDeclaration expected, BirFunctionDeclaration target,
        TypeNode[] ordinary, BirMethodImpl slot, IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs,
        PhysicalDelegateDeclarations declarations)
    {
        var owner = new Owner(file, type);
        var self = owner.Self();
        var dispatch = slot == null
            ? TypedDispatch(projected, self, expected.Name.Value,
                expected.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(), expected.Ret.Value,
                ordinary, RuntimeMethodDefinitions.IdentityOf(expected), default)
            : TypedDispatch(projected, (TypeNode.Fqn)slot.Owner.Value, slot.Member.Value, slot.Params.Value,
                slot.Ret.Value, ordinary, slot.LocalMethodDefinition,
                RuntimeMethodDefinitions.SelectedInterfaceDelegateTarget(slot, localTypes, refs));
        if (target == null) return ReturnTyped(projected, expected, dispatch, refs);
        var actual = projected.TypeParams.Value.Select((_, i) => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
        var direct = new BirCallInstance {
            Target = BirInstanceTarget.Lowered(self), Method = target.Name, Recv = new BirThis(),
            LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(target),
            Sig = target.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(),
            TypeArgs = actual, CalleeRet = target.Ret, Ret = target.Ret,
            Args = projected.Params.Value.Select(p => (IBirExpression)new BirLocal { Binding = p.Binding }).ToArray(),
            Virtual = target.Virtual.OrDefault() && !target.ClrFinal.OrDefault(),
        };
        return GuardedDispatch(owner, projected, dispatch, expected, direct, localTypes, refs, declarations);
    }

    static IBirStatement[] GuardedDispatch(Owner owner, BirFunctionDeclaration kotlin, BirCallInstance dispatch,
        BirFunctionDeclaration expected, BirCallInstance exact, IReadOnlySet<string> localTypes,
        ReferenceMetadataIndex refs, PhysicalDelegateDeclarations declarations)
    {
        IBirStatement[] direct = SignatureValueTypes.IsVoid(kotlin.Ret.Value)
            ? [new BirExpressionStatement { Expr = exact }, new BirReturn()]
            : [new BirReturn { Value = exact }];
        var same = SameImplementation(owner, dispatch, expected, localTypes, refs, declarations);
        return [new BirIf { Branches = new[] { new BirBranch { Cond = OptionalField<IBirExpression>.Of(same), Body = direct } } },
            .. ReturnTyped(kotlin, expected, dispatch, refs)];
    }

    internal static IBirExpression SameImplementation(BirFileDeclaration file, IBirTypeDeclaration type,
        BirCallInstance dispatch, BirFunctionDeclaration expected, IReadOnlySet<string> localTypes,
        ReferenceMetadataIndex refs, PhysicalDelegateDeclarations declarations) =>
        SameImplementation(new Owner(file, type), dispatch, expected, localTypes, refs, declarations);

    static IBirExpression SameImplementation(Owner owner, BirCallInstance dispatch,
        BirFunctionDeclaration expected, IReadOnlySet<string> localTypes,
        ReferenceMetadataIndex refs, PhysicalDelegateDeclarations declarations)
    {
        var ordinary = dispatch.TypeArgs.Value;
        var signature = dispatch.Sig.Value;
        var self = owner.Self();
        var actualOwner = dispatch.Target.OwnerType.Value;
        TypeNode Close(TypeNode type) => FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(type, [], ordinary);
        var (function, ctor) = declarations.DispatchBinding(owner.File, signature.Select(Close).ToArray(),
            Close(dispatch.CalleeRet.Value), refs);
        BirNewBoundDelegate Capture(bool actual) => new() {
            OwnerType = actual ? actualOwner : self, CalleeOwner = actual ? actualOwner : self,
            Recv = new BirThis(), Method = actual ? dispatch.Method : expected.Name,
            TypeArgs = ordinary, Sig = signature, CalleeRet = dispatch.CalleeRet,
            LocalMethodDefinition = actual ? dispatch.LocalMethodDefinition : RuntimeMethodDefinitions.IdentityOf(expected),
            MemberRef = actual && dispatch.MemberRef.HasValue
                ? OptionalField<BirMemberReference>.Of((BirMemberReference)dispatch.MemberRef.Value.DeepClone()) : default,
            Virtual = actual || (dispatch.LocalMethodDefinition != RuntimeMethodDefinitions.IdentityOf(expected)
                && expected.Virtual.OrDefault() && !expected.ClrFinal.OrDefault()),
            FuncType = function, DelegateCtorRef = (BirMemberReference)ctor.DeepClone(), SourceClrBoundary = true,
            // This binding is compared, never invoked.
            InvokeRef = OptionalField<BirMemberReference>.Null,
        };
        IBirExpression same = ClrMemberResolution.DelegateTargetEquals(localTypes, refs, Capture(false), Capture(true));
        if (owner.Type is BirClassDefinition { Abstract.HasValue: true } type && !type.Abstract.Value)
            same = new BirConditional {
                Type = new TypeNode.Fqn("System.Boolean"),
                Cond = new BirBinaryOperation { Op = "==",
                    Lhs = ClrMemberResolution.CompilerCoreInstanceCall(refs, new TypeNode.Fqn("System.Object"),
                        "GetType", new BirThis(), [], []),
                    Rhs = new BirClassReference { Type = self },
                },
                Then = new BirConstant { Type = new TypeNode.Fqn("System.Boolean"), Value = new BirLiteral.BooleanLiteral(true) },
                Else = OptionalField<IBirExpression>.Of(same),
            };
        return same;
    }

    static BirCallInstance TypedCall(SelectedMethod selected, BirFunctionDeclaration surface)
    {
        var kotlin = selected.Method;
        var frame = kotlin.NullableRepresentationFrame.Value;
        var ordinary = Enumerable.Range(0, frame.SourceArity)
            .Select(i => (TypeNode)new TypeNode.Tv("method", frame.SourcePosition(i))).ToArray();
        return TypedDispatch(kotlin, selected.Owner.Self(), surface.Name.Value,
            surface.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(), surface.Ret.Value,
            ordinary, RuntimeMethodDefinitions.IdentityOf(surface), default);
    }

    static BirCallInstance TypedDispatch(BirFunctionDeclaration kotlin, TypeNode.Fqn owner, string member,
        TypeNode[] signature, TypeNode result, TypeNode[] ordinary, MethodDefinitionIdentity definition,
        OptionalField<BirMemberReference> reference)
    {
        TypeNode Close(TypeNode type) => FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(type, [], ordinary);
        var arguments = kotlin.Params.Value.Select((p, i) => {
            var local = new BirLocal { Binding = p.Binding };
            return SignatureValueTypes.Of(signature[i]) is TypeNode.Tv or TypeNode.Array
                ? (IBirExpression)new BirCast { Type = Close(signature[i]), E = local, BoxPhysical = true } : local;
        }).ToArray();
        return new BirCallInstance {
            Target = BirInstanceTarget.Lowered(owner), LocalMethodDefinition = definition, MemberRef = reference,
            Method = member, TypeArgs = ordinary, Args = arguments,
            Sig = signature, Ret = Close(result), CalleeRet = result, Recv = new BirThis(), Virtual = true,
        };
    }

    static IBirStatement[] ReturnTyped(BirFunctionDeclaration kotlin, BirFunctionDeclaration surface, BirCallInstance call, ReferenceMetadataIndex refs)
    {
        IBirStatement[] Invoke(BirCallInstance target)
        {
            if (SignatureValueTypes.IsVoid(surface.Ret.Value))
                return [new BirExpressionStatement { Expr = target }, new BirReturn()];
            IBirExpression value = surface.Ret.Value is TypeNode.Tv
                ? new BirCast { Type = kotlin.Ret.Value, E = target, BoxPhysical = true } : target;
            return [new BirReturn { Value = OptionalField<IBirExpression>.Of(value) }];
        }

        // Only this direction crosses from Kotlin array storage to a typed
        // CLR override. Keep the normal closed call when it fits. Otherwise
        // reopen the selected CLR method at the actual vector component,
        // without first casting the array to the approximated construction.
        var vectors = new List<CapturedGenericArgument>();
        IBirExpression fits = null;
        for (var i = 0; i < call.Args.Value.Length; i++)
        {
            if (DeclaredVector(SignatureValueTypes.Of(call.Sig.Value[i])) == null
                || call.Args.Value[i] is not BirCast cast) continue;
            vectors.Add(new CapturedGenericArgument { Argument = i, OwnerPositions = Array.Empty<int>() });
            // CLR reference arrays are covariant. Assignability alone
            // would open a String[] as Object[], losing the binder.
            BirLocal Read() => new() { Binding = kotlin.Params.Value[i].Binding };
            var test = new BirConditional {
                Type = new TypeNode.Fqn("System.Boolean"),
                Cond = new BirBinaryOperation { Op = "==", Lhs = Read(),
                    Rhs = new BirConstant { Type = new TypeNode.Fqn("object"), Value = new BirLiteral.NullLiteral() } },
                Then = new BirConstant { Type = new TypeNode.Fqn("System.Boolean"), Value = new BirLiteral.BooleanLiteral(true) },
                Else = new BirBinaryOperation { Op = "==",
                    Lhs = ClrMemberResolution.CompilerCoreInstanceCall(refs, new TypeNode.Fqn("System.Object"),
                        "GetType", Read(), [], []),
                    Rhs = new BirClassReference { Type = cast.Type },
                },
            };
            fits = fits == null ? test : new BirConditional {
                Type = new TypeNode.Fqn("System.Boolean"), Cond = OptionalField<IBirExpression>.Of(fits), Then = test,
                Else = new BirConstant { Type = new TypeNode.Fqn("System.Boolean"), Value = new BirLiteral.BooleanLiteral(false) },
            };
        }
        if (fits == null) return Invoke(call);
        var captured = (BirCallInstance)call.DeepClone();
        foreach (var vector in vectors)
        {
            var index = vector.Argument.Value;
            captured.Args.Value[index] = new BirLocal { Binding = kotlin.Params.Value[index].Binding };
        }
        captured._capturedGenericArgument = vectors.ToArray();
        return [new BirIf { Branches = new[] { new BirBranch {
            Cond = OptionalField<IBirExpression>.Of(fits), Body = Invoke(call),
        } } }, .. Invoke(captured)];
    }
}
