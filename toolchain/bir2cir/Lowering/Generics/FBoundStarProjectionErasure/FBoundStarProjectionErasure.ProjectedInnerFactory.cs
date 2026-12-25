using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    static string ProjectedInnerFactoryId(string constructorId) =>
        DeclarationIdentityBinding.PhysicalOnlyId(constructorId, DeclarationIdentityBinding.ProjectedInnerConstructorRole);

    // The outer object, not the caller, owns its captured CLR type arguments.
    // Expose only the inner frame on its virtual constructor slot.
    static void RegisterProjectedInnerFactory(Owner outer, Owner inner, BirConstructor ctor, SourceInnerFactory ordinary,
        CarrierRealizationContext context, List<BirFunctionDeclaration> methods, HashSet<string> used)
    {
        if (context.Projection.StorageFrame(inner.Name) is not { } layout) return;
        var captured = inner.OuterCount;
        var full = layout.Declare();
        var indices = layout.Constructor(captured).InnerSlots();
        // The erased outer has no !i for an enclosing type parameter. An
        // instance slot weakened to object could not call the constrained
        // static factory. The ordinary bottom-specialized entry still exists.
        var capturedSlots = Enumerable.Range(0, full.Length).Except(indices).ToHashSet();
        if (indices.Any(i => full[i].Constraints.OrEmpty().Any(c =>
                ContainsInnerDependency(c, captured, capturedSlots)))) return;
        TypeNode ForSlot(TypeNode t)
        {
            var exact = CapturedGenericInvocation.Map(t, tv => tv.Scope == "type" &&
                Array.IndexOf(indices, tv.I) is var i && i >= 0 ? new TypeNode.Tv("method", i) : tv);
            return SignatureValueTypes.Of(t) is TypeNode.ByRef ? exact : EraseOwnerTv(exact, context.Owners, context.References);
        }
        var frame = indices.Select(i => CapturedGenericInvocation.CloneParameter(full[i], ForSlot)).ToArray();
        var parameters = ctor.Params.OrEmpty().Skip(1).Select(p => {
            var copy = ExecutableLocalBindings.Instantiate(p);
            copy.RewriteTypeFieldsInPlace(ForSlot);
            return copy;
        }).ToArray();
        var id = ProjectedInnerFactoryId(ctor.DeclarationId.Value);
        var slot = new BirFunctionDeclaration {
            Name = ordinary.Slot.Name.Value + "$projected", Static = false, Abstract = true, Virtual = true, Vis = FactoryVisibility(ctor),
            DeclarationId = id, DeclarationSourceName = ordinary.Slot.Name.Value + "$projected",
            Generated = true, TypeParams = frame, Params = parameters, Ret = new TypeNode.Fqn(inner.ErasedName),
            Body = Array.Empty<IBirStatement>(), Attrs = Array.Empty<BirAttribute>(),
        };
        while (!used.Add(SourceMethodKey(slot))) { slot.Name = slot.Name.Value + "$"; slot.DeclarationSourceName = slot.Name; }
        RuntimeMethodDefinitions.IdentityOf(slot).GeneratedFrom = (MethodRole.ConstructorFactory, ctor.DeclarationId.Value);
        var reference = CreateReferenceContractSource(outer, parameters, id, slot, context);
        if (reference == null) methods.Add(slot);
        context.Declarations.ProjectedInnerFactories.Add(id, reference == null
            ? new ProjectedInnerEntry.Local(new TypeNode.Fqn(outer.ErasedName), slot)
            : new ProjectedInnerEntry.Managed(reference));
    }

    static void MaterializeProjectedInnerFactory(IBirTypeDeclaration outer, BirFunctionDeclaration slot, TypeNode.Fqn slotOwner,
        BirFunctionDeclaration factory, ProjectedStorageOwner inner, int prefix, int original,
        ProjectedStorageOwner projectedOuter, bool referenceBuild)
    {
        var bridge = RuntimeMethodDefinitions.CloneForNewDefinitions(slot);
        if (slotOwner.Args is { } ownerArguments)
            bridge.RewriteTypeFieldsInPlace(type => SupertypeGraph.SubstOwnerTvs(type, ownerArguments));
        bridge.RoundtripDeclarationIdentity = default;
        bridge.Abstract = false;
        bridge.Vis = "private";
        var parameters = bridge.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType).ToArray();
        var frame = bridge.TypeParams.OrEmpty();
        bridge.ClrInterfaceImpls = new[] { new BirMethodImpl {
            LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(slot),
            Owner = BirGraphValue.CopyType(slotOwner), Member = slot.Name, Arity = frame.Length,
            TypeParams = frame.Select(p => (BirTypeParameter)p.DeepClone()).ToArray(), Params = parameters, Ret = slot.Ret,
        } };
        if (!referenceBuild)
        {
            var indices = inner.Entry.InnerSlots();
            var types = Enumerable.Range(0, original + inner.Slots.Length).Select(i => {
                if (Array.IndexOf(indices, i) is var methodIndex && methodIndex >= 0)
                    return (TypeNode)new TypeNode.Tv("method", methodIndex);
                if (i < prefix) return new TypeNode.Tv("type", i);
                var facet = inner.Slots[i - original];
                var split = projectedOuter == null ? -1 : Array.FindIndex(projectedOuter.Slots,
                    s => s.OwnerIndex == facet.OwnerIndex && s.Bound.Equals(facet.Bound));
                return new TypeNode.Tv("type", split < 0 ? facet.OwnerIndex : prefix + split);
            }).ToArray();
            var signature = factory.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType).ToArray();
            var args = new List<IBirExpression>{new BirThis()};
            for (int i=0; i < parameters.Length; i++)
            {
                IBirExpression arg = new BirLocal { Binding = bridge.Params.Value[i].Binding, Sty = parameters[i] };
                var destination = SubstituteDeclarationTypeArguments(signature[i+1], Array.Empty<TypeNode>(), types);
                if (destination is TypeNode.ByRef && parameters[i] != destination)
                    throw new InvalidOperationException("Projected inner factory does not have the selected constructor reference slot");
                args.Add(parameters[i].Equals(destination) ? arg : CapturedGenericInvocation.Cast(destination, arg));
            }
            bridge.Body = new IBirStatement[] { new BirReturn { Value = new BirCallStatic {
                Target = BirStaticTarget.Lowered(new TypeNode.Fqn(inner.Carrier)),
                Method = factory.Name, TypeArgs = types, Args = args.ToArray(),
                LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(factory),
                Sig = signature, CalleeParams = signature, Ret = factory.Ret, CalleeRet = factory.Ret,
            } } };
        }
        outer.Methods = outer.Methods.OrEmpty().Append(bridge).ToArray();
    }
}
