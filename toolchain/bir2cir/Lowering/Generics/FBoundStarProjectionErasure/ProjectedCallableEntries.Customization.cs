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
        TypeNode.Tv[] Material, BirTypeParameter[] CoreParameters, TypeNode[] Arguments, TypeNode Result,
        BirFunctionDeclaration Ordinary = null, TypeNode[] ExactArguments = null, string TaskSource = null);

    // Prefer the ordinary CLR virtual when the selected projected arguments
    // prove its constraints, including the material types of its value slots.
    void PlanOrdinaryOverride(IBirTypeDeclaration owner, BirFunctionDeclaration exact, BirFunctionDeclaration surface, bool available)
    {
        if (!available)
        {
            blockedOrdinarySurfaces.Add((owner, exact, surface));
            return;
        }
        var source = exact.RoundtripDeclarationIdentity.Value.DeclarationId.Value;
        var entry = entries[source];
        var plan = entry.Plan;
        if (exact.OwnerDependentSourceSlots is { Count: > 0 } || plan.Facets.Length != 0 ||
            plan.AddressOperands.Length != 0 || plan.RelatedArguments.Length != 0 || plan.NativeIndices.Length == 0)
            return;
        var ordinary = OrdinaryDispatchArguments(entry, surface.Params.Value.Select(p => p.Type.Value), surface.Ret.Value);
        for (int i = 0; i < ordinary.Length; ++i)
        {
            var row = plan.Parameters[ordinary[i].I];
            var target = surface.TypeParams.Value[i];
            if (target.SpecialConstraints.OrEmpty().Except(row.SpecialConstraints.OrEmpty()).Any() ||
                target.Constraints.OrEmpty().Any(bound => !row.Constraints.OrEmpty().Any(proof =>
                    Proves(proof, FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(bound, [], ordinary))))) return;
        }
        var projected = localSlots[source].Projected.Method;
        customizations[entry.LocalDefinition] = new(owner, projected, EntryId(source), exact.Name.Value,
            ordinary, surface.TypeParams.Value, [], null, surface, OrdinaryProjectedArguments(entry));
    }

    // The ordinary CLR slot gets the argument that satisfies its direct
    // constraint. In a value position or for a value-capable independent
    // binder this must be the material argument, not another witness.
    static TypeNode.Tv[] OrdinaryDispatchArguments(Entry entry, IEnumerable<TypeNode> parameters, TypeNode result)
    {
        var frame = entry.Representations;
        var plan = entry.Plan;
        var valueSlots = parameters.Append(result).Select(SignatureValueTypes.Of).OfType<TypeNode.Tv>()
            .Where(v => v.Scope == "method").Select(v => v.I).ToHashSet();
        return Enumerable.Range(0, frame.SourceArity).Select(i => {
            var primary = new TypeNode.Tv("method", frame.SourcePosition(i));
            return valueSlots.Contains(i) || plan.ReferenceIndices.Contains(primary.I)
                ? (TypeNode.Tv)plan.NativeArgument(primary) : primary;
        }).ToArray();
    }

    // In the other direction the caller supplies one exact CLR type per
    // source binder. Close all projected formals, including weak witnesses.
    static TypeNode[] OrdinaryProjectedArguments(Entry entry)
    {
        var plan = entry.Plan;
        var primary = Enumerable.Range(0, plan.PrimaryArity).Select(i =>
            (TypeNode)new TypeNode.Tv("method", entry.Representations.PhysicalSlot(i).SourceIndex)).ToArray();
        return ExactFacadeArguments(plan, primary, []);
    }

    readonly Dictionary<MethodDefinitionIdentity, Customization> customizations = new();
    readonly List<(IBirTypeDeclaration Owner, BirFunctionDeclaration Exact, BirFunctionDeclaration Surface)>
        blockedOrdinarySurfaces = [];
    readonly List<(IBirTypeDeclaration Owner, BirFunctionDeclaration Target, BirMethodImpl Slot)>
        customizationForwarders = [];

    void CheckInheritedOrdinarySurfaces()
    {
        bool RequiresOrdinarySurface(string id)
        {
            if (localSlots.TryGetValue(id, out var local))
                return !local.Projected.IsInterface
                    && customizations.GetValueOrDefault(RuntimeMethodDefinitions.IdentityOf(local.Projected.Method))?.Ordinary != null;
            return TryReferencedOverrideSlot(references, id, out _, out var referenced) && !referenced.IsInterface
                && references.GeneratedMember(referenced.RequireReference(), MethodRole.ClrVirtual) != null;
        }
        foreach (var (owner, exact, surface) in blockedOrdinarySurfaces)
            // An optional C# call facade may be omitted. A class override
            // cannot: leaving the ancestor's slot open breaks CLR dispatch.
            if (exact.SelectedGenericOverrides?.Any(RequiresOrdinarySurface) == true)
                throw new InvalidOperationException($"CLR signature collision at '{owner.Name.Value}.{surface.Name.Value}' " +
                    $"(generic arity {surface.TypeParams.Value.Length}): this signature implements an inherited CLR virtual. " +
                    "Assign a distinct @ClrName to the conflicting declaration.");
    }

    void PlanCustomization(IBirTypeDeclaration owner, BirFunctionDeclaration exact, BirFunctionDeclaration projected,
        Entry entry, string id)
    {
        // An owner bound (A : K) changes when the slot is inherited on
        // a constructed owner. Its projection can require a different set
        // of constraints at every edge, not one overrideable material T.
        // A suspend override must select the cold and Task implementations
        // together. Non-generic Task happening to be scalar is not sufficient.
        if (exact.SuspendBridge.OrDefault() || exact.OwnerDependentSourceSlots is { Count: > 0 } || exact.Static.OrDefault()
            || exact.RoundtripDeclarationIdentity.OrDefault()?.DeclarationSemanticSignature.OrDefault() is not { } signature
            || entry.Representations == null || entry.Plan.NativeIndices.Length == 0
            || signature.Parameters.Count > BirTypeLowering.CanonicalDelegateMaxArity
            || signature.Parameters.Count != projected.Params.OrEmpty().Length)
            return;
        // A callback carries an unchanged physical scalar, or the material
        // value of one erased method binder. Other shapes need their own
        // representation proof and do not enter the scalar dispatch family.
        TypeNode Slot(TypeNode logical, TypeNode physical) => logical is TypeNode.Tv { Scope: "method", DefinitelyNotNull: not true }
            ? Erased(physical) ? logical : null
            : ClrGenericScalarFacades.ConcreteScalar(logical) && ClrGenericScalarFacades.ConcreteScalar(physical)
                && FieldLegality.Classify(physical, references.IsByRefLikeFqn, out _) == FieldRejection.None ? physical : null;
        var arguments = signature.Parameters.Zip(projected.Params.Value, (logical, parameter) => Slot(logical, parameter.Type.Value)).ToArray();
        var result = Slot(signature.Return, projected.Ret.Value);
        if (result == null || arguments.Any(a => a == null)) return;
        var material = MaterialArguments(entry);
        if (!arguments.Append(result).OfType<TypeNode.Tv>().Any()) return;
        if (material.Any(variable => variable.I < entry.Plan.PrimaryArity
            || !projected.TypeParams.Value[variable.I].SpecialConstraints.OrEmpty().Contains("class"))) return;
        // The callback closes over the full projected frame. The core only
        // needs the declared bounds that also hold on the material row.
        // In particular, an interface inherited through the nominal base
        // is storage evidence, not a new obligation on a C# implementer.
        var indices = material.Select((row, i) => (row.I, Target: new TypeNode.Tv("method", i)))
            .ToDictionary(pair => pair.I, pair => pair.Target);
        var parameters = new BirTypeParameter[material.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var full = projected.TypeParams.Value[material[i].I];
            var primary = entry.Representations.SourcePosition(i);
            var declared = entry.Plan.Parameters[primary].Constraints.OrEmpty()
                .Concat(entry.Plan.Facets.Where(f => f.OwnerIndex == primary).Select(f => f.Bound))
                .Select(bound => CapturedGenericInvocation.Map(bound, entry.Plan.NativeArgument));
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
                Constraints = full.Constraints.OrEmpty().Intersect(declared)
                    .Select(c => CapturedGenericInvocation.Map(c, Rebase)).ToArray(),
            };
            if (!closed) return;
        }
        customizations.Add(RuntimeMethodDefinitions.IdentityOf(projected), new(owner, projected, EntryId(id), exact.Name.Value,
            material, parameters, arguments, result));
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

    CustomizationMethods DeclareCustomization(BirFileDeclaration file, Customization plan)
    {
        var (owner, projected, id, name, material, rows, arguments, result, ordinary, _, _) = plan;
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
            if (abstractSource && NullableFlags.ComputeValues(new TypeNode.Nullable(continuation),
                type => references.IsValueType(type) || kinds.GetValueOrDefault(type.Name) is "struct" or "enum",
                NullableFlags.Convention.ClrSignature) is { } flags)
                callback.Attrs = new[] { RoundtripMetadata.NullableAttribute(flags) };
            core = Add(MaterialCoreName(name), result, arguments.Select(Arg).Append(callback).ToArray(), rows, MethodRole.ClrMaterialVirtual, true);
            if (plan.TaskSource != null)
            {
                core.RoundtripMetadataPending = true;
                core.RetNullableFlags = projected.RetNullableFlags;
            }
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
            // The CLR link targets the projected slot. The edit session
            // instead tracks the authored body through both moves.
            if (body.HostedSourceOrigin is { Kind: BirDefinitionOriginKind.Declaration, OwnsBody: true } source)
                body.HostedGeneratedOrigin = (source.SourceId, MethodRole.KotlinBase.ToString());
            HostedDefinitionOrigins.Forward(projected);
            if (ordinary == null)
            {
                TypeNode Close(TypeNode type) => CapturedGenericInvocation.Map(type,
                    row => row.Scope == "method" ? material[row.I] : row);
                adapter = Add(projected.Name.Value + "$invoke", Close(result),
                    arguments.Select(Close).Select(Arg).ToArray(), full, null, false);
            }
            else if (!referenceBuild)
                ordinary.Body = ClrGenericScalarFacades.ForwardOrdinarySlot(file, owner, ordinary, body, plan.ExactArguments, references);
        }
        foreach (var parameter in projected.Params.Value) parameter.Binding = new BirLocalBinding();
        owner.Methods = methods.ToArray();
        return new(core, adapter, body);
    }

    void PublishCustomizations(BirFileDeclaration[] files, HashSet<string> emittedTypes)
    {
        CheckInheritedOrdinarySurfaces();
        var filesByOwner = files.SelectMany(file => file.Types.OrEmpty().Select(type => (file, type)))
            .ToDictionary(pair => pair.type, pair => pair.file, ReferenceEqualityComparer.Instance);
        var methods = customizations.ToDictionary(p => p.Key, p => DeclareCustomization(filesByOwner[p.Value.Owner], p.Value));
        var superBodies = new Dictionary<MethodDefinitionIdentity, BirFunctionDeclaration>();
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
        foreach (var (definition, plan) in customizations)
        {
            var projected = plan.Projected;
            var (core, typed, body) = methods[definition];
            if (body != null) superBodies.Add(definition, body);
            var bases = projected.ClrBaseImpls.OrEmpty().Select(Slot).OfType<BirMethodImpl>().ToArray();
            if (bases.Length != 0) core.ClrBaseImpls = bases;
            core.Override = bases.Length != 0 && projected.Override.OrDefault();
            projected.Abstract = false;
            if (plan.Ordinary != null)
                projected.Body = referenceBuild ? RefBodySquash.LinkedThrowStubBody(references) :
                    ClrGenericScalarFacades.ProjectedDispatch(filesByOwner[plan.Owner], plan.Owner, projected,
                        core, body, plan.Material, null, emittedTypes, references, delegates);
            else WriteCustomizationBodies(plan.Owner, projected, core, typed, body, plan.Material, emittedTypes,
                taskSource: plan.TaskSource);
            if (plan.TaskSource != null)
                PublishColdCustomization(filesByOwner[plan.Owner], plan, core, body, emittedTypes, superBodies);
        }
        foreach (var (owner, target, edge) in customizationForwarders)
        {
            if (Slot(edge) is not { } slot) continue;
            var core = methods[RuntimeMethodDefinitions.IdentityOf(target)].Core;
            var bridge = NewSlotForwarder(owner, core, slot,
                ReferenceMetadataIndex.CloneReferencedTypeParameters(core.TypeParams.Value), isInterface: false);
            if (customizations[RuntimeMethodDefinitions.IdentityOf(target)].TaskSource != null
                && ClrMemberResolution.MethodImplComparisonType(slot.Ret.Value, references) !=
                    ClrMemberResolution.MethodImplComparisonType(core.Ret.Value, references))
            {
                // The completion bridge already dispatches through the narrower
                // cold override. Task<R> is invariant: the wider callback cannot
                // implement that override. Close the inherited hook explicitly.
                bridge.Name = slot.Member;
                bridge.Vis = "protected";
                bridge.Override = true;
                if (referenceBuild) bridge.Body = RefBodySquash.LinkedThrowStubBody(references);
                else
                {
                    var arguments = ForwardArguments(bridge);
                    var callback = (TypeNode.Fqn)SignatureValueTypes.Of(bridge.Params.Value[^1].Type.Value);
                    bridge.Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(
                        new BirDelegateInvoke {
                            FuncType = callback, InvokeRef = ClrMemberResolution.PhysicalDelegateMember(emittedTypes, references, callback, constructor: false),
                            Recv = OptionalField<IBirExpression>.Of(arguments[^1]), Args = arguments[..^1],
                        }) } };
                }
                continue;
            }
            bridge.Body = referenceBuild ? RefBodySquash.LinkedThrowStubBody(references)
                : ForwardBody(owner, bridge, core, Enumerable.Range(0, core.TypeParams.Value.Length)
                    .Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray());
        }
        PublishInterfaceCustomizations(files, methods, Slot, emittedTypes);
        if (referenceBuild) return;
        foreach (var file in files)
            file.Visit(node => {
                if (node is BirCallInstance call && call.Super.OrDefault() && call.LocalMethodDefinition is { } local
                    && superBodies.TryGetValue(local, out var body))
                {
                    call.Method = body.Name;
                    call.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(body);
                    call.Virtual = false;
                }
            });
    }
}
