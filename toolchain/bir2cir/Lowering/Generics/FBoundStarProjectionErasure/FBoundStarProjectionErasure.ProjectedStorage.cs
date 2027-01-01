using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    internal sealed record ProjectedStorageOwner(string Exact, string Carrier, string Implementation, string Outer, string OuterCarrier,
        ProjectedClassStorageFrame.InterfaceSlot[] Slots, IReadOnlyDictionary<string, MethodDefinitionIdentity> Constructors,
        ProjectedConstructorPlan Entry, StorageOverride[] Overrides);

    internal sealed record StorageOverride(string Body, string OwnSlot, string Parent, string ParentOwner, bool Suspend);

    static string StorageFactoryId(string constructorId) =>
        DeclarationIdentityBinding.PhysicalOnlyId(constructorId, DeclarationIdentityBinding.ProjectedConstructorRole);

    // The physical entry lives on a sibling carrier, so a source-private
    // constructor needs assembly access, not a new public construction path.
    // CallableVisibilityLowering has already promoted @PublishedApi entries.
    static string FactoryVisibility(BirConstructor constructor) => constructor.Vis.OrDefault("public") switch {
        "private" => "internal", "protected" => "protectedInternal", var visibility => visibility,
    };

    static void RegisterProjectedStorage(Owner owner, IBirTypeDeclaration definition, BirInterfaceDefinition carrier,
        CarrierRealizationContext context)
    {
        if (definition is not BirClassDefinition || definition.Kind.OrDefault() != "class"
            || context.Projection.StorageFrame(owner.Name) is not { } frame) return;
        var constructors = definition.Ctors.OrEmpty().Where(c => c.DeclarationId.HasValue).ToArray();
        if (constructors.Length == 0) return;
        var used = carrier.Methods.OrEmpty().Select(method => method.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
        var ids = new Dictionary<string, MethodDefinitionIdentity>(StringComparer.Ordinal);
        var entry = frame.Constructor(owner.OuterCount);
        int next = 0;
        foreach (var constructor in constructors)
        {
            var id = constructor.DeclarationId.Value;
            var factoryId = StorageFactoryId(id);
            string name;
            do name = "$projectedCtor$" + next++; while (!used.Add(name));
            var generic = frame.Declare();
            var methodFrame = Enumerable.Range(0, generic.Length).Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
            TypeNode InMethod(TypeNode type) => SupertypeGraph.SubstOwnerTvs(type, methodFrame);
            foreach (var parameter in generic) parameter.RewriteTypeFieldsInPlace(InMethod);
            var parameters = constructor.Params.OrEmpty().Select(parameter => (BirParameter)parameter.DeepClone()).ToArray();
            foreach (var parameter in parameters) parameter.RewriteTypeFieldsInPlace(InMethod);
            var factory = new BirFunctionDeclaration {
                Name = name, DeclarationSourceName = name, DeclarationId = factoryId,
                Static = true, Virtual = false, Override = false, Abstract = false, Vis = FactoryVisibility(constructor), Generated = true,
                TypeParams = generic, Params = parameters, Ret = new TypeNode.Fqn(owner.ErasedName),
                // The implementation's constructor frame exists only after physical lowering.
                Body = Array.Empty<IBirStatement>(),
            };
            var link = RuntimeMethodDefinitions.IdentityOf(factory);
            link.GeneratedFrom = (MethodRole.ConstructorFactory, id);
            ids.Add(id, link);
            context.Declarations.ProjectedConstructors.Add(factoryId,
                (owner.ErasedName, name, entry, link));
            carrier.Methods = carrier.Methods.OrEmpty().Append(factory).ToArray();
        }
        var outer = owner.Inner && owner.SemanticOwner != null && context.Owners.TryGetValue(owner.SemanticOwner, out var enclosing)
            && enclosing.Needed ? enclosing : null;
        // The source declaration and its selected override edges are released
        // before the sibling's physical entries exist. Keep their identities,
        // not a second copy of either declaration's parameter frame.
        var overrides = (from row in context.Declarations.Slots(owner).Values
            where row.Declaration.DeclarationId.HasValue && row.EmittedSlot?.DeclarationId.HasValue == true
            from edge in row.Declaration.Overrides.OrEmpty()
            where edge.DeclarationId.HasValue && edge.Owner.OrDefault() is TypeNode.Fqn
            select new StorageOverride(row.Declaration.DeclarationId.Value, row.EmittedSlot.DeclarationId.Value,
                edge.DeclarationId.Value, ((TypeNode.Fqn)edge.Owner.Value).Name, row.Declaration.Mods.OrDefault()?.Suspend.OrDefault() == true))
            .Distinct().ToArray();
        context.ProjectedStorage.Add(new(owner.Name, owner.ErasedName,
            context.Demand.AllocateTypeName(owner.Name + "$projected"), outer?.Name, outer?.ErasedName, frame.Interfaces, ids, entry, overrides));
    }

    internal static void MaterializeProjectedStorage(BirFileDeclaration[] documents, CarrierRealizationContinuation carriers,
        HashSet<string> emittedTypes, ReferenceMetadataIndex references, bool referenceBuild,
        CapturedGenericInvocation.PreparedInvocation invocations, PhysicalDelegateDeclarations delegates,
        ClrGenericScalarFacades.TaskInputs taskInputs = null)
    {
        var storageOwners = new Dictionary<string, ProjectedStorageOwner>(StringComparer.Ordinal);
        var declarations = carriers.ProjectedStorage.Count == 0 ? null : documents.SelectMany(file => file.Types.OrEmpty().Select(type => (file, type)))
            .ToLookup(row => row.type.Name.OrDefault(), StringComparer.Ordinal);
        // All overloads were declared with the same factory type parameters. Use
        // that entry's lowered formals, not the exact TypeDef: weakening an inner
        // type's captured bounds can legitimately remove its original rows.
        var frames = new Dictionary<string, BirTypeParameter[]>(StringComparer.Ordinal);
        foreach (var p in carriers.ProjectedStorage) {
            var id = p.Constructors.Values.First();
            var factory = declarations[p.Carrier].Single().type.Methods.Value.Single(m => m.LocalMethodDefinition == id);
            var frame = factory.TypeParams.Value.Select(param => CapturedGenericInvocation.CloneParameter(param, t =>
                CapturedGenericInvocation.Map(t, tv => tv.Scope == "method" ? new TypeNode.Tv("type", tv.I) : tv))).ToArray();
            frames.Add(p.Exact, frame);
            var slots = p.Slots.Select((slot, i) => slot with {
                Bound = ProjectedClassStorageFrame.DeclaredFacet(frame[p.Entry.PrimaryArity + i]),
                Evidence = frame[p.Entry.PrimaryArity + i].Constraints.OrEmpty()
            }).ToArray();
            storageOwners.Add(p.Exact, p with { Slots = slots, Entry = ProjectedConstructorPlan.From(frame, p.Entry.Captured, slots) });
        }
        // Lifted bodies capture the owning TypeDef's primary constraints.
        // Establish the owner's actual projection before planning those methods.
        var callables = new ProjectedCallableEntries(documents, references, referenceBuild, invocations, storageOwners, carriers.Values, delegates, taskInputs);
        callables.RetireReplacedOverrides(documents, emittedTypes);
        if (carriers.ProjectedStorage.Count == 0) { callables.Finish(documents, emittedTypes); return; }
        var implementations = new Dictionary<string, BirClassDefinition>(StringComparer.Ordinal);
        var baseEdges = new Dictionary<string, TypeNode.Fqn>(StringComparer.Ordinal);
        var copiedStorage = new List<IBirTypeDeclaration>();
        var copies = new Dictionary<string, IReadOnlyDictionary<MethodDefinitionIdentity, BirFunctionDeclaration>>(StringComparer.Ordinal);
        var witnessHierarchy = new Lazy<Dictionary<string, SupertypeGraph.Def>>(() => SupertypeGraph.CollectSource(documents));
        var innerFactories = new List<(ProjectedStorageOwner Plan, string Id, BirFunctionDeclaration Factory, int Prefix, int Original)>();
        foreach (var plan in storageOwners.Values)
        {
            var (file, type) = declarations[plan.Exact].Single();
            var carrier = declarations[plan.Carrier].Single().type;
            var exact = (BirClassDefinition)type;
            var storage = RuntimeMethodDefinitions.CloneForNewDefinitions(exact, out var copiedMethods);
            copies.Add(plan.Exact, copiedMethods);
            foreach (var body in storage.Methods.OrEmpty())
                if (body.RoundtripInvocationPlan is { } planPlacement)
                    body.RoundtripInvocationPlan = planPlacement with { Publish = false };
            implementations.Add(plan.Exact, storage);
            storage.Name = plan.Implementation;
            storage.Generated = true;
            var inheritable = (exact.Mods.OrDefault()?.Open.OrDefault() == true || exact.Abstract.OrDefault()) &&
                exact.Vis.OrDefault("public") is "public" or "protected" or "protectedInternal";
            storage.Vis = inheritable ? exact.Vis.OrDefault("public") : "internal";
            storage.SemanticOwner = default;
            storage.RoundtripTypeHeaderPending = default;
            storage.RoundtripSupertypesPre = default;
            // The plan uses CLR slot indices. Placement has since separated
            // an inner class's enclosing prefix from its own type parameters.
            var fullFrame = frames[plan.Exact];
            var prefix = plan.Entry.Captured;
            if (prefix != 0) storage.CapturedTypeParams = fullFrame[..prefix];
            storage.TypeParams = fullFrame[prefix..];
            // An exact interface application can require both halves on a
            // single CLR parameter. The split implementation instead implements
            // its Kotlin interface through its declaration's existing carrier.
            TypeNode ProjectInterface(TypeNode type)
            {
                if (type is not TypeNode.Fqn { Args: { } args } face) return type;
                TypeNode.Fqn erased;
                BirTypeParameter[] formal;
                // Source declarations share a Kotlin name across arities; the application's arity selects one.
                if (face.DeclarationAssembly == null && declarations[face.Name]
                        .SingleOrDefault(row => TypeParameterFrame.Count(row.type) == args.Length).type is { } local)
                {
                    if (!carriers.LocalOwners.TryGetValue(face.Name, out var localCarrier)) return type;
                    erased = new TypeNode.Fqn(localCarrier);
                    formal = TypeParameterFrame.Declarations(local).ToArray();
                }
                else
                {
                    if (!references.TryReferenceExistentialCarrier(face, out erased)) return type;
                    formal = references.SelectedOwnerTypeParametersInPhysicalFrame(face);
                }
                if (formal == null || formal.Length != args.Length) return type;
                for (var i = 0; i < args.Length; i++)
                    if (args[i] is TypeNode.Tv { Scope: "type" } actual &&
                        formal[i].Constraints.OrEmpty().Any(constraint => plan.Slots.Any(slot => slot.OwnerIndex == actual.I &&
                            references.WitnessConstraintKey(slot.Bound) ==
                            references.WitnessConstraintKey(SupertypeGraph.SubstOwnerTvs(constraint, args)))))
                        return erased;
                return type;
            }
            storage.Interfaces = storage.Interfaces.OrEmpty().Select(ProjectInterface).DistinctBy(SupertypeGraph.TypeKey).ToArray();
            callables.CloseUpperOperations(storage, plan);
            callables.BindStorageOverrides(exact, storage, plan, carriers.LocalOwners);
            ProjectNativeInterfaceStorage(storage, plan, references, emittedTypes, referenceBuild,
                owner => declarations[owner.Name].SingleOrDefault(row => TypeParameterFrame.Count(row.type) == (owner.Args?.Length ?? 0)).type,
                () => witnessHierarchy.Value);
            storage.Attrs = storage.Attrs.OrEmpty().Where(a =>
                a.Attr.OrDefault() is TypeNode.Fqn { Name: RoundtripMetadata.RuntimeClassifierAttribute }).ToArray();
            if (exact.DefinitionKey.HasValue)
                RoundtripMetadata.RecordTypeDefinition(storage, plan.Exact, "stdlib-projected-storage");
            // A lifted instance body is static only as an implementation
            // detail. Keep it with the receiver whose frame it captures.
            static bool CapturesOwner(BirFunctionDeclaration m) => m.LocalBodyEntry?.CapturedOwnerStart != null;
            storage.Methods = storage.Methods.OrEmpty().Where(m => !m.Static.OrDefault() || CapturesOwner(m)).ToArray();
            storage.Fields = storage.Fields.OrEmpty().Where(f => !f.Static.OrDefault()).ToArray();
            foreach (var field in storage.Fields.Value) field.DeclarationId = default;
            var count = fullFrame.Length;
            var exactParameters = TypeParameterFrame.Declarations(exact).ToArray();
            if (storage.Base.OrDefault() is TypeNode.Fqn { Args: { } actual } parent)
            {
                var local = parent.DeclarationAssembly == null ? storageOwners.GetValueOrDefault(parent.Name) : null;
                var entry = parent.DeclarationAssembly != null ? references.OwnerConstructorPlan(parent, nativeNames: true) : local?.Entry;
                if (entry != null && callables.ForwardConstructor(entry, actual, new(exactParameters, plan.Slots), default) is { } closed)
                {
                    baseEdges.Add(plan.Exact, parent);
                    if (local != null) storage.Base = new TypeNode.Fqn(local.Implementation, closed);
                    else foreach (var ctor in storage.Ctors.OrEmpty().Where(c => c.SelectedBaseConstructor != null))
                    {
                        var selected = references.ProjectedBaseMember(ctor.SelectedBaseConstructor)
                            ?? throw new InvalidOperationException("Selected projected superclass constructor has no implementation");
                        storage.Base = references.ScopedTypeNode(selected.DeclaringType, closed);
                        ctor.BaseCtorRef = BirMemberReference.FromPhysical(ClrMemberReferences.MemberRefOf(references, emittedTypes,
                            selected, MemberRefNode.Kinds.Ctor, selected.DeclaringType, closed));
                    }
                }
            }
            copiedStorage.Add(storage);
            TypeNode.Fqn Instance(string scope) => new(plan.Implementation,
                Enumerable.Range(0, count).Select(i => (TypeNode)new TypeNode.Tv(scope, i)).ToArray());
            if (!referenceBuild)
            {
                callables.BindExactOwnerMethods(exact, exactParameters);
                var generated = new List<IBirTypeDeclaration>();
                var ordinal = 0;
                string Allocate(string role)
                {
                    string name;
                    do name = plan.Implementation + "$" + role + ordinal++; while (!emittedTypes.Add(name));
                    return name;
                }
                // Capture the selected formal itself. Nested closures need its
                // full declaration, not a reconstruction from interface proofs.
                var bodySlots = plan.Slots.Select((slot, i) => slot.MaterialReference
                    ? slot with { MaterialFormal = fullFrame[exactParameters.Length + i] } : slot).ToArray();
                void CaptureBody(BirClassDefinition lexical)
                {
                    var helpers = new List<BirFunctionDeclaration>();
                    callables.RewriteBody(lexical, lexical, exactParameters, bodySlots, Allocate, generated, helpers);
                    if (helpers.Count != 0) lexical.Methods = lexical.Methods.OrEmpty().Concat(helpers).ToArray();
                }
                ProjectLexicalClosures(storage, plan.Exact, copiedMethods, plan.Slots.Length, fullFrame, name => declarations[name].SingleOrDefault().type as BirClassDefinition,
                    Allocate, generated, callables.RegisterOwnerCopy);
                copiedStorage.AddRange(generated);
                foreach (var closure in generated.OfType<BirClassDefinition>().ToArray()) CaptureBody(closure);
                CaptureBody(storage);
                file.Types = file.Types.Value.Concat(generated).ToArray();
            }
            storage.Visit(node => {
                // A self-receiver now belongs to the private implementation, not to
                // an exact instantiation of the original Kotlin class. Other
                // instances and unrelated calls keep their original physical owner.
                if (node is BirCallStatic call && call.LocalMethodDefinition is { } selected &&
                    copiedMethods.TryGetValue(selected, out var copy) && CapturesOwner(copy))
                    call.RewriteOwnTypeFieldsInPlace((field, _, t) => field == "owner"
                        ? RuntimeMethodDefinitions.RelocateExecutableOwner(call, field, t, Instance("type"), copiedMethods) : t);
                if (UsesThis(node)) node.RewriteOwnTypeFieldsInPlace((field, _, t) =>
                    field == "ownerType" && t is TypeNode.Fqn { DeclarationAssembly: null } owner && owner.Name == plan.Exact
                        ? RuntimeMethodDefinitions.RelocateExecutableOwner(node, field, t, Instance("type"), copiedMethods) : t);
            });
            var slotAdapters = new List<IBirTypeDeclaration>();
            foreach (var method in storage.Methods.Value) callables.FinishFixedSlot(storage, method, emittedTypes, slotAdapters);
            if (slotAdapters.Count != 0) file.Types = file.Types.Value.Concat(slotAdapters).ToArray();
            foreach (var method in storage.Methods.Value)
            {
                if (inheritable && method.Vis.OrDefault("public") != "private" &&
                    method.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault() is { } original)
                    RuntimeMethodDefinitions.IdentityOf(method).GeneratedFrom = (MethodRole.ProjectedBase, original);
                method.RoundtripDeclarationIdentity = default;
            }
            var ctors = storage.Ctors.OrEmpty();
            for (int index = 0; index < ctors.Length; index++)
            {
                var constructor = ctors[index];
                var id = constructor.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault();
                constructor.RoundtripDeclarationIdentity = default;
                if (id == null || !plan.Constructors.TryGetValue(id, out var factoryId)) continue;
                var exposed = inheritable && constructor.Vis.OrDefault("public") != "private";
                constructor.Vis = exposed ? "protectedInternal" : "internal";
                if (exposed) constructor.ProjectedFrom = id;
                var factory = carrier.Methods.Value.Single(m => m.LocalMethodDefinition == factoryId);
                // Abstract owners have no newobj entry. The lowered frame belongs
                // to the protected base constructor, not to a callable factory.
                if (exact.Abstract.OrDefault())
                {
                    carrier.Methods = carrier.Methods.Value.Where(m => m != factory).ToArray();
                    if (exposed) constructor.ProjectedFrame = RoundtripMetadata.ConstructorFrame(plan.Entry);
                    continue;
                }
                RoundtripMetadata.StampProjectedConstructor(factory, plan.Entry);
                if (plan.Outer != null && carriers.ProjectedInnerFactories.ContainsKey(ProjectedInnerFactoryId(id)))
                    innerFactories.Add((plan,id,factory,prefix,exactParameters.Length));
                if (referenceBuild) continue;
                var constructed = Instance("method");
                var creation = new BirNew { Type = constructed, LocalCtorIndex = index,
                    ArgTypes = constructor.Params.OrEmpty().Select(p => SupertypeGraph.SubstOwnerTvs(p.Type.Value, constructed.Args)).ToArray(),
                    Args = factory.Params.OrEmpty().Select(p => (IBirExpression)new BirLocal { Binding = p.Binding, Sty = p.Type }).ToArray(),
                };
                factory.Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(creation) } };
            }
            file.Types = file.Types.Value.Append(storage).ToArray();
            emittedTypes.Add(plan.Implementation);
        }
        foreach (var name in baseEdges.Keys)
            BindProjectedBaseMembers(name, implementations, baseEdges, copies, references, emittedTypes);
        LocalFieldDefinitions.BindProjectedCopies(copiedStorage);
        // The lexical receiver supplies the outer frame. Both implementations
        // need their own bridge, independent of TypeDef traversal order.
        foreach (var (inner,id,factory,prefix,original) in innerFactories)
        {
            var entryId = ProjectedInnerFactoryId(id);
            var (slotOwner, definition) = carriers.ProjectedInnerFactories[entryId];
            var slot = declarations[slotOwner.Name].Single().type.Methods.Value.Single(m => m.LocalMethodDefinition == definition);
            MaterializeProjectedInnerFactory(declarations[inner.Outer].Single().type, slot, slotOwner,
                factory, inner, prefix, original, null, referenceBuild);
            if (implementations.TryGetValue(inner.Outer, out var outer))
                MaterializeProjectedInnerFactory(outer, slot, slotOwner, factory, inner, prefix, original,
                    storageOwners[inner.Outer], referenceBuild);
        }
        callables.Finish(documents, emittedTypes);
    }

    static bool UsesThis(BirGraphValue node) => node switch {
        BirCallInstance call => call.Recv.OrDefault(), BirFieldGet read => read.Recv.OrDefault(),
        BirSetField write => write.Recv.OrDefault(), BirFieldSetExpression write => write.Recv.OrDefault(),
        BirLateinitGet read => read.Recv.OrDefault(), _ => null,
    } is BirThis;

    // Each recorded base edge was actually split. Follow those edges only,
    // after all local copies exist, so declaration order cannot affect dispatch.
    static void BindProjectedBaseMembers(string name, Dictionary<string, BirClassDefinition> implementations,
        Dictionary<string, TypeNode.Fqn> baseEdges,
        Dictionary<string, IReadOnlyDictionary<MethodDefinitionIdentity, BirFunctionDeclaration>> copies,
        ReferenceMetadataIndex references, HashSet<string> emittedTypes)
    {
        var storage = implementations[name];
        var ancestors = new Dictionary<string, TypeNode.Fqn>(StringComparer.Ordinal);
        var current = name;
        var next = (TypeNode.Fqn)storage.Base.Value;
        while (baseEdges.TryGetValue(current, out var original) && original.DeclarationAssembly == null)
        {
            ancestors.Add(original.Name, next);
            current = original.Name;
            if (!baseEdges.ContainsKey(current)) { next = null; break; }
            next = (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(implementations[current].Base.Value, next.Args);
        }
        storage.Visit(node => {
            if (node is not BirMethodImpl && !UsesThis(node)) return;
            var source = node is BirCallInstance c ? c.Target.SelectedBaseMethod : (node as BirMethodImpl)?.SelectedReferenceMethod;
            if (next?.DeclarationAssembly != null && source?.DeclaringType.IsInterface == false &&
                references.ProjectedBaseMember(source) is { } member)
            {
                var edge = references.MetadataInterfaceRoot(references.DefinitionOf(next), next.Args);
                while (edge != null && edge.Definition != member.DeclaringType && edge.Definition != source.DeclaringType)
                    edge = references.MetadataBaseOwner(edge);
                if (edge == null) throw new InvalidOperationException("Projected method is not on the selected base chain");
                // A concrete ancestor application can still use the original TypeDef.
                if (edge.Definition == source.DeclaringType) return;
                var operand = BirMemberReference.FromPhysical(ClrMemberReferences.MemberRefOf(references, emittedTypes,
                    member, MemberRefNode.Kinds.Method, member.DeclaringType, edge.Owner.Args));
                if (node is BirCallInstance call)
                {
                    call.Target = BirInstanceTarget.Lowered(edge.Owner);
                    call.MemberRef = operand;
                }
                else if (node is BirMethodImpl impl)
                {
                    impl.Owner = edge.Owner;
                    impl.SelectedReferenceMethod = member;
                    impl.MemberRef = operand;
                }
                return;
            }
            node.RewriteOwnTypeFieldsInPlace((field, _, t) => {
                if (field is not ("ownerType" or "owner") || t is not TypeNode.Fqn { DeclarationAssembly: null } owner ||
                    !ancestors.TryGetValue(owner.Name, out var target)) return t;
                if (node.LocalMethodDefinition is { } selected)
                    node.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(copies[owner.Name][selected]);
                return target;
            });
        });
    }

    // Closure placement has already captured the enclosing CLR frame. Its copy
    // under a different declaring type needs that type's frame, followed by the
    // original lambda/method slots. The original closure remains untouched.
    internal static void ProjectLexicalClosures(BirClassDefinition storage, string originalName,
        IReadOnlyDictionary<MethodDefinitionIdentity, BirFunctionDeclaration> rootCopies, int width, BirTypeParameter[] frame,
        Func<string, BirClassDefinition> definition, Func<string, string> allocate, List<IBirTypeDeclaration> generated,
        Action<string, string, IReadOnlyDictionary<MethodDefinitionIdentity, BirFunctionDeclaration>> registerCopy)
    {
        var prefix = frame.Length - width;
        var names = new Dictionary<string, string>(StringComparer.Ordinal) { [originalName] = storage.Name.Value };
        var copies = new Dictionary<string, IReadOnlyDictionary<MethodDefinitionIdentity, BirFunctionDeclaration>>(StringComparer.Ordinal) {
            [storage.Name.Value] = rootCopies,
        };
        registerCopy(originalName, storage.Name.Value, rootCopies);
        TypeNode Retarget(BirGraphValue node, string field, TypeNode oldType, TypeNode newType) =>
            newType is TypeNode.Fqn target && copies.TryGetValue(target.Name, out var declarations)
                ? RuntimeMethodDefinitions.RelocateExecutableOwner(node, field, oldType, newType, declarations) : newType;
        TypeNode[] Extend(TypeNode[] args) => args.Take(prefix)
            .Concat(Enumerable.Range(prefix, width).Select(i => (TypeNode)new TypeNode.Tv("type", i)))
            .Concat(args.Skip(prefix)).ToArray();
        bool OwnPrefix(TypeNode[] args) => args?.Length >= prefix &&
            Enumerable.Range(0, prefix).All(i => args[i] is TypeNode.Tv { Scope: "type" } tv && tv.I == i);
        void Scan(BirClassDefinition owner, bool copied)
        {
            owner.Visit(node => {
                if (copied) node.RewriteOwnTypeFieldsInPlace((field, role, type) => {
                    var shifted = CapturedGenericInvocation.Map(type, tv =>
                        tv.Scope == "type" && tv.I >= prefix ? new TypeNode.Tv("type", tv.I + width) : tv);
                    var rewritten = SourceDeclarationSignature.RewriteType(shifted, f =>
                        f.DeclarationAssembly == null && OwnPrefix(f.Args) && names.TryGetValue(f.Name, out var name)
                            ? new TypeNode.Fqn(name, Extend(f.Args)) : f);
                    return Retarget(node, field, type, rewritten);
                });
                if (node is BirFunctionDeclaration method && method.ColdEntryMachine is { } machine
                    && Place(machine.Name) is { } projectedMachine)
                {
                    foreach (var statement in method.Body.OrEmpty())
                        ((BirGraphValue)statement).Visit(n => n.RewriteOwnTypeFieldsInPlace((field, role, type) => {
                            if (role != BirGenericFrameRole.Lexical) return type;
                            var rewritten = SourceDeclarationSignature.RewriteType(type, f =>
                                f.Name == machine.Name && OwnPrefix(f.Args)
                                    ? new TypeNode.Fqn(projectedMachine, Extend(f.Args)) : f);
                            return Retarget(n, field, type, rewritten);
                        }));
                    method.ColdEntryMachine = (projectedMachine, machine.OwnerArity + width);
                }
                var target = node switch { BirNewClosure c => c.ClosureType.OrDefault() as TypeNode.Fqn,
                    BirNewSam s => s.SamType.OrDefault() as TypeNode.Fqn, _ => null };
                if (target == null || node is not BirGraphNode creation ||
                    creation.ApplicationTypeArguments.OrDefault() is not { } args || !OwnPrefix(args) ||
                    Place(target.Name) is not { } projected) return;
                creation.ApplicationTypeArguments = Extend(args);
                if (creation is BirNewClosure lambda)
                    lambda.ClosureType = Retarget(lambda, "closureType", target, new TypeNode.Fqn(projected));
                else ((BirNewSam)creation).SamType = new TypeNode.Fqn(projected);
            });
        }
        string Place(string name)
        {
            // Lexical nesting alone does not capture the enclosing frame. An
            // independent binder may receive !0 without being that owner's !0.
            if (definition(name) is not { } original || original.NestedIn.OrDefault() is not { } parent ||
                !names.TryGetValue(parent, out var projectedParent) ||
                original.CapturedTypeParams.OrEmpty().Length < prefix) return null;
            if (names.TryGetValue(name, out var projected)) return projected;
            projected = allocate("closure");
            names.Add(name, projected);
            var closure = RuntimeMethodDefinitions.CloneForNewDefinitions(original, out var methods);
            copies.Add(projected, methods);
            registerCopy(name, projected, methods);
            closure.Name = projected;
            closure.NestedIn = projectedParent;
            closure.RoundtripTypeHeaderPending = default;
            closure.RoundtripSupertypesPre = default;
            Scan(closure, true);
            closure.CapturedTypeParams = frame.Select(p => (BirTypeParameter)p.DeepClone())
                .Concat(closure.CapturedTypeParams.OrEmpty().Skip(prefix)).ToArray();
            generated.Add(closure);
            return projected;
        }
        Scan(storage, false);
    }
}
