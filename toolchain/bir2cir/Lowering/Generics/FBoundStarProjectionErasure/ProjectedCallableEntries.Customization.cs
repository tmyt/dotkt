using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ProjectedCallableEntries
{
    // A projected call can have distinct nominal and material witnesses.
    // Only the material type can describe the actual arguments of an
    // override. The optional implementation closes over the Kotlin proofs;
    // a CLR implementer never has to supply or reconstruct them.
    sealed record Customization(IBirTypeDeclaration Owner, BirFunctionDeclaration Projected, string Id, string Name,
        TypeNode.Tv[] Material, BirTypeParameter[] CoreParameters, TypeNode.Tv[] Arguments, TypeNode.Tv Result,
        BirFunctionDeclaration Ordinary = null, TypeNode[] ExactArguments = null);

    // When no value position depends on the method arguments there is no
    // conversion at the override boundary. Reuse the ordinary CLR virtual
    // slot if the projected caller can prove every one of its constraints.
    void PlanOrdinaryOverride(IBirTypeDeclaration owner, BirFunctionDeclaration exact, BirFunctionDeclaration surface)
    {
        var source = exact.RoundtripDeclarationIdentity.Value.DeclarationId.Value;
        var entry = entries[source];
        var frame = entry.Representations;
        var plan = entry.Plan;
        if (exact.OwnerDependentSourceSlots is { Count: > 0 } || plan.Facets.Length != 0 ||
            plan.AddressOperands.Length != 0 || plan.ReferenceIndices.Length != 0 || plan.RelatedArguments.Length != 0
            || plan.NativeIndices.Length == 0) return;
        var ordinary = Enumerable.Range(0, frame.SourceArity)
            .Select(i => new TypeNode.Tv("method", frame.SourcePosition(i))).ToArray();
        for (int i = 0; i < ordinary.Length; ++i)
        {
            var row = plan.Parameters[ordinary[i].I];
            var target = surface.TypeParams.Value[i];
            if (target.SpecialConstraints.OrEmpty().Except(row.SpecialConstraints.OrEmpty()).Any() ||
                target.Constraints.OrEmpty().Any(bound => !row.Constraints.OrEmpty().Any(proof =>
                    Proves(proof, FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(bound, [], ordinary))))) return;
        }
        var projected = localSlots[source].Projected.Method;
        var exactArguments = ExactFacadeArguments(exact, plan).Select(t =>
            CapturedGenericInvocation.Map(t, row => row.Scope == "method"
                ? new TypeNode.Tv("method", frame.PhysicalSlot(row.I).SourceIndex) : row)).ToArray();
        customizations.Add(entry.LocalDefinition, new(owner, projected, EntryId(source), exact.Name.Value,
            ordinary, surface.TypeParams.Value, [], null, surface, exactArguments));
    }

    readonly Dictionary<MethodDefinitionIdentity, Customization> customizations = new();
    readonly List<(IBirTypeDeclaration Owner, BirFunctionDeclaration Target, BirMethodImpl Slot)>
        customizationForwarders = [];

    void PlanCustomization(IBirTypeDeclaration owner, BirFunctionDeclaration exact, BirFunctionDeclaration projected,
        Entry entry, string id)
    {
        // An owner bound (A : K) changes when the slot is inherited on
        // a constructed owner. Its projection can require a different set
        // of constraints at every edge, not one overrideable material T.
        if (exact.OwnerDependentSourceSlots is { Count: > 0 } || exact.Static.OrDefault()
            || exact.RoundtripDeclarationIdentity.OrDefault()?.DeclarationSemanticSignature.OrDefault() is not { } signature
            || entry.Representations is not { } representations || entry.Plan.NativeIndices.Length == 0
            || signature.Parameters.Count > BirTypeLowering.CanonicalDelegateMaxArity
            || signature.Parameters.Count != projected.Params.OrEmpty().Length
            || signature.Return is not TypeNode.Tv { Scope: "method" } result
            || signature.Parameters.Any(p => p is not TypeNode.Tv { Scope: "method" })
            || projected.Params.OrEmpty().Any(p => !Erased(p.Type.Value)) || !Erased(projected.Ret.Value))
            return;
        var material = MaterialArguments(entry);
        if (material.Any(variable => variable.I < entry.Plan.PrimaryArity
            || !projected.TypeParams.Value[variable.I].SpecialConstraints.OrEmpty().Contains("class"))) return;
        // Preserve only the actual constraints of the material rows and
        // explicitly rebind references between them into the shorter frame.
        // A reference to a private proof is not a constraint on the CLR T.
        var indices = material.Select((row, i) => (row.I, Target: new TypeNode.Tv("method", i)))
            .ToDictionary(pair => pair.I, pair => pair.Target);
        var parameters = new BirTypeParameter[material.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var full = projected.TypeParams.Value[material[i].I];
            bool closed = true;
            TypeNode Rebase(TypeNode.Tv row)
            {
                if (row.Scope != "method") return row;
                if (indices.TryGetValue(row.I, out var target)) return target;
                closed = false;
                return row;
            }
            parameters[i] = new BirTypeParameter {
                Name = "T" + i, SpecialConstraints = full.SpecialConstraints,
                Constraints = full.Constraints.OrEmpty().Select(c => CapturedGenericInvocation.Map(c, Rebase)).ToArray(),
            };
            if (!closed) return;
        }
        customizations.Add(RuntimeMethodDefinitions.IdentityOf(projected), new(owner, projected, EntryId(id), exact.Name.Value,
            material, parameters, signature.Parameters.Cast<TypeNode.Tv>().ToArray(), result));
        bool Erased(TypeNode type) => SignatureValueTypes.Of(type) is TypeNode.Fqn { Name: "object" or "System.Object",
            LocalDefinition: not true, ProducerRelative: not true } root
            && FBoundStarProjectionErasure.IsReferenceRoot(root, references, physicalTypes: true);
    }

    static TypeNode.Tv[] MaterialArguments(Entry entry) =>
        Enumerable.Range(0, entry.Representations.SourceArity)
            .Select(i => (TypeNode.Tv)entry.Plan.NativeArgument(new TypeNode.Tv("method", entry.Representations.SourcePosition(i))))
            .ToArray();

    sealed record CustomizationMethods(BirFunctionDeclaration Core,
        BirFunctionDeclaration Adapter, BirFunctionDeclaration Body);

    CustomizationMethods DeclareCustomization(Customization plan)
    {
        var (owner, projected, id, name, material, rows, arguments, result, ordinary, _) = plan;
        var abstractSource = projected.Abstract.OrDefault();
        var methods = owner.Methods.OrEmpty().ToList();
        var full = projected.TypeParams.Value;
        BirFunctionDeclaration Add(string preferred, TypeNode ret, BirParameter[] args, BirTypeParameter[] variables,
            MethodRole? role, bool slot)
        {
            var declaration = new BirFunctionDeclaration {
                Name = preferred, Ret = ret, Params = args, Vis = !role.HasValue ? "private" :
                    owner is BirInterfaceDefinition ? "public" : "protected",
                TypeParams = ReferenceMetadataIndex.CloneReferencedTypeParameters(variables),
                Generated = true, Static = false, Virtual = slot, Abstract = false, Override = false,
            };
            // An unrelated overload must not move an existing override point.
            var key = ClrGenericScalarFacades.CallSignature(declaration, references);
            for (int n = 0; methods.Any(m => m.Name.OrDefault() == declaration.Name.Value &&
                ClrGenericScalarFacades.CallSignature(m, references) == key); n++)
                declaration.Name = preferred + n;
            if (slot && projected.ClrFinal.OrDefault()) declaration.ClrFinal = true;
            var identity = RuntimeMethodDefinitions.IdentityOf(declaration);
            if (role.HasValue) identity.GeneratedFrom = (role.Value, id);
            methods.Add(declaration);
            return declaration;
        }
        BirParameter Arg(TypeNode type, int i) => new() {
            Name = projected.Params.Value[i].Name, Type = type, Binding = new BirLocalBinding(),
        };
        var core = ordinary;
        if (ordinary == null)
        {
            var continuation = BirTypeLowering.SelectedDelegateCarrier(result, arguments, references);
            var callback = new BirParameter { Name = "implementation", Type = continuation, Binding = new BirLocalBinding() };
            if (abstractSource)
                callback.Attrs = new[] { RoundtripMetadata.NullableAttribute(
                    Enumerable.Repeat(1, arguments.Length + 1).Prepend(2).ToArray()) };
            core = Add(name + "Core", result, arguments.Select(Arg).Append(callback).ToArray(), rows, MethodRole.ClrMaterialVirtual, true);
        }
        else
        {
            core.Virtual = true;
            core.ClrFinal = projected.ClrFinal;
            RuntimeMethodDefinitions.IdentityOf(core).GeneratedFrom = (MethodRole.ClrVirtual, id);
            if (abstractSource) core.Body = default;
        }
        core.Abstract = abstractSource;
        BirFunctionDeclaration body = null, adapter = null;
        if (!abstractSource)
        {
            body = Add(projected.Name.Value + "$base", projected.Ret.Value, projected.Params.Value.Select(p =>
                new BirParameter { Name = p.Name, Binding = p.Binding, Type = p.Type }).ToArray(), full, MethodRole.KotlinBase, false);
            body.Body = projected.Body;
            body.HostedSourceOrigin = projected.HostedSourceOrigin;
            HostedDefinitionOrigins.Forward(projected);
            if (ordinary == null)
                adapter = Add(projected.Name.Value + "$invoke", material[result.I],
                    arguments.Select(t => material[t.I]).Select(Arg).ToArray(), full, null, false);
            else if (!referenceBuild)
                ordinary.Body = ForwardBody(owner, ordinary, body, plan.ExactArguments);
        }
        foreach (var parameter in projected.Params.Value) parameter.Binding = new BirLocalBinding();
        owner.Methods = methods.ToArray();
        return new(core, adapter, body);
    }

    void PublishCustomizations(BirFileDeclaration[] files, HashSet<string> emittedTypes)
    {
        var methods = customizations.ToDictionary(p => p.Key, p => DeclareCustomization(p.Value));
        BirMethodImpl Slot(BirMethodImpl edge)
        {
            var result = new BirMethodImpl { Owner = edge.Owner };
            TypeNode Close(TypeNode type) => SupertypeGraph.SubstOwnerTvs(type, ((TypeNode.Fqn)edge.Owner.Value).Args ?? []);
            if (edge.LocalMethodDefinition is { } local && methods.TryGetValue(local, out var pair))
            {
                var declaration = pair.Core;
                result.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(declaration);
                result.Member = declaration.Name;
                result.Arity = declaration.TypeParams.Value.Length;
                result.Params = declaration.Params.Value.Select(p => Close(p.Type.Value)).ToArray();
                result.Ret = Close(declaration.Ret.Value);
            }
            else if (edge.SelectedReferenceMethod is { } imported &&
                (references.GeneratedMember(imported, MethodRole.ClrMaterialVirtual)
                    ?? references.GeneratedMember(imported, MethodRole.ClrVirtual)) is { } selected)
            {
                var signature = references.LinkMethodSignature(selected, required: true);
                result.SelectedReferenceMethod = selected;
                result.Member = selected.Name;
                result.Arity = selected.GetGenericArguments().Length;
                result.Params = signature.Parameters.Select(Close).ToArray();
                result.Ret = Close(signature.Return);
                if (!selected.DeclaringType.IsInterface) BindBaseSlot(result, selected);
            }
            else return null;
            return result;
        }
        var filesByOwner = files.SelectMany(file => file.Types.OrEmpty().Select(type => (file, type)))
            .ToDictionary(pair => pair.type, pair => pair.file, ReferenceEqualityComparer.Instance);
        foreach (var (definition, plan) in customizations)
        {
            var projected = plan.Projected;
            var (core, typed, body) = methods[definition];
            var bases = projected.ClrBaseImpls.OrEmpty().Select(Slot).OfType<BirMethodImpl>().ToArray();
            if (bases.Length != 0) core.ClrBaseImpls = bases;
            core.Override = bases.Length != 0 && projected.Override.OrDefault();
            projected.Abstract = false;
            if (plan.Ordinary != null)
                projected.Body = referenceBuild ? RefBodySquash.LinkedThrowStubBody(references) :
                    ClrGenericScalarFacades.ProjectedDispatch(filesByOwner[plan.Owner], plan.Owner, projected,
                        core, body, plan.Material, null, emittedTypes, references, delegates);
            else WriteCustomizationBodies(plan.Owner, projected, core, typed, body, plan.Material, emittedTypes);
        }
        foreach (var (owner, target, edge) in customizationForwarders)
        {
            if (Slot(edge) is not { } slot) continue;
            var core = methods[RuntimeMethodDefinitions.IdentityOf(target)].Core;
            var bridge = NewSlotForwarder(owner, core, slot,
                ReferenceMetadataIndex.CloneReferencedTypeParameters(core.TypeParams.Value), isInterface: false);
            bridge.Body = referenceBuild ? RefBodySquash.LinkedThrowStubBody(references)
                : ForwardBody(owner, bridge, core, Enumerable.Range(0, core.TypeParams.Value.Length)
                    .Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray());
        }
        PublishInterfaceCustomizations(files, methods, Slot, emittedTypes);
        if (referenceBuild) return;
        foreach (var file in files)
            file.Visit(node => {
                if (node is BirCallInstance call && call.Super.OrDefault() && call.LocalMethodDefinition is { } local
                    && methods.TryGetValue(local, out var pair) && pair.Body != null)
                {
                    call.Method = pair.Body.Name;
                    call.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(pair.Body);
                    call.Virtual = false;
                }
            });
    }
}
