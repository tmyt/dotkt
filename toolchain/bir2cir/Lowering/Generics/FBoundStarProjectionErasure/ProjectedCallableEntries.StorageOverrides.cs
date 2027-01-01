using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ProjectedCallableEntries
{
    internal void BindStorageOverrides(BirClassDefinition exact, BirClassDefinition storage,
        FBoundStarProjectionErasure.ProjectedStorageOwner plan, IReadOnlyDictionary<string, string> localCarriers)
    {
        if (plan.Overrides.Length == 0 || exact.Interfaces.OrEmpty().SequenceEqual(storage.Interfaces.OrEmpty())) return;
        var methods = storage.Methods.OrEmpty();
        var bodies = methods.Where(m => m.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault() != null)
            .ToDictionary(m => m.RoundtripDeclarationIdentity.Value.DeclarationId.Value, StringComparer.Ordinal);
        TypeNode Key(TypeNode t) => ClrMemberResolution.MethodImplComparisonType(t, references);
        TypeNode.Fqn[] Faces(BirClassDefinition owner) => SupertypeGraph.Reachable(
            new SupertypeGraph.Def { Base = (TypeNode.Fqn)owner.Base.OrDefault(), Interfaces = owner.Interfaces.OrEmpty().Cast<TypeNode.Fqn>().ToArray() },
            classHierarchy.Value, references).Where(e => e.isInterface).Select(e => e.spec).ToArray();
        bool Declares(TypeNode.Fqn application, TypeNode.Fqn declaration) =>
            Key(application with { Args = null }) == Key(declaration);
        var storageFaces = Faces(storage);
        var surviving = storageFaces.Select(Key).ToHashSet();
        var removed = Faces(exact).Select(Key).ToHashSet();
        removed.ExceptWith(surviving);
        if (removed.Count == 0) return;
        var wired = new HashSet<(string Body, string Slot, TypeNode Owner)>();
        ReferencedDeclarationSlot Slot(string id, bool projected)
        {
            if (projected && localSlots.TryGetValue(id, out var companion)) return companion.Projected;
            if (!projected && originalSlots.TryGetValue(id, out var local))
                return new ReferencedDeclarationSlot.Local(local.Owner.Name.Value, local.Method, local.Owner.Kind.OrDefault() == "interface");
            return references.TryDeclarationSignatureSlot(projected ? references.ProjectedEntry(id) : id, out var slot) ? slot : null;
        }
        static TypeNode.Fqn DeclaringType(ReferencedDeclarationSlot slot)
        {
            if (slot is ReferencedDeclarationSlot.Local) return new TypeNode.Fqn(slot.Owner);
            var declaring = DeclaringReference.Of(slot.RequireReference().DeclaringType);
            return new TypeNode.Fqn(declaring.MetadataName) { KotlinAssembly = declaring.AssemblyName };
        }
        foreach (var edge in plan.Overrides)
        {
            var semantic = edge.ParentOwner;
            if (Slot(edge.Parent, false) is not { IsInterface: true } declaration) continue;
            var declarationOwner = DeclaringType(declaration);
            TypeNode.Fqn carrier;
            if (declarationOwner.DeclarationAssembly == null)
            {
                if (!localCarriers.TryGetValue(semantic, out var localCarrier)) continue;
                carrier = new TypeNode.Fqn(localCarrier);
            }
            else
            {
                if (!references.TryReferenceExistentialCarrier(declarationOwner, out carrier)) continue;
                semantic = references.SelectedExistentialSemanticOwner(carrier);
            }
            if (!surviving.Contains(Key(carrier)) || !bodies.TryGetValue(edge.Body, out var method)
                || !removed.OfType<TypeNode.Fqn>().Any(f => Declares(f, declarationOwner))) continue;
            var applications = SelectedConstructions(classHierarchy.Value, exact, method, edge.Parent, declaration.Owner,
                declaration is ReferencedDeclarationSlot.Local ? null : declaration.RequireReference()).Where(f => removed.Contains(Key(f))).ToArray();
            if (applications.Length == 0) continue;
            var external = declaration is not ReferencedDeclarationSlot.Local;
            var original = external ? declaration.RequireReference() : null;
            System.Reflection.MethodInfo projected = null;
            if (external)
            {
                if (references.TryManagedReferenceContract(applications[0], original.GetGenericArguments().Length,
                    original.GetParameters().Length, edge.Parent, out _, out var managed, out _))
                    projected = references.SelectedReferenceMethod(managed);
                else if (!references.TryProjectedMethodSlot(carrier, original, out _, out projected)) continue;
            }
            var parentSlot = external ? ReferenceMetadataReader.ReadMethodDefinitionId(projected)
                : FBoundStarProjectionErasure.ExistentialSlotIdentity(edge.Parent, semantic);
            Bind(edge.Body, edge.OwnSlot, parentSlot, edge.Parent, applications);
            if (edge.Suspend)
                Bind(edge.Body + "|cold", edge.OwnSlot + "|cold",
                    external ? ReferenceMetadataReader.ReadMethodDefinitionId(references.ReferenceColdEntry(projected)) : parentSlot + "|cold",
                    external ? ReferenceMetadataReader.ReadMethodDefinitionId(references.ReferenceColdEntry(original)) : edge.Parent + "|cold",
                    applications);
        }

        void Bind(string bodyId, string ownId, string parentId, string exactId, TypeNode.Fqn[] applications)
        {
            BindEntry(bodyId, ownId, parentId, exactId, applications, false);
            BindEntry(EntryId(bodyId), ownId, parentId, exactId, applications, true);
        }
        void BindEntry(string bodyId, string ownId, string parentId, string exactId, TypeNode.Fqn[] applications, bool projected)
        {
            if (!bodies.TryGetValue(bodyId, out var body) || Slot(parentId, projected) is not { } parent) return;
            var localSlot = Slot(ownId, projected);
            if (localSlot == null) return;
            var exactSlot = Slot(exactId, projected);
            BirMethodImpl Descriptor(ReferencedDeclarationSlot slot, TypeNode.Fqn f)
            {
                var descriptor = new BirMethodImpl {
                    Owner = f, Member = slot.Name, Arity = slot.Arity,
                    Params = slot.Parameters.Select(t => SupertypeGraph.SubstOwnerTvs(t, f.Args ?? [])).ToArray(),
                    Ret = SupertypeGraph.SubstOwnerTvs(slot.Return, f.Args ?? []),
                };
                SelectProjectedSlot(descriptor, slot);
                return descriptor;
            }
            bool IsSlot(BirMethodImpl row, string id, ReferencedDeclarationSlot slot, TypeNode.Fqn instance) =>
                MatchesProjectedSlot(row, instance, id, projected, slot, Key);
            bool Matches(BirFunctionDeclaration method, BirMethodImpl slot) =>
                method.TypeParams.OrEmpty().Length == slot.Arity.Value && Key(method.Ret.Value) == Key(slot.Ret.Value) &&
                method.Params.OrEmpty().Select(p => Key(FunctionSignatureIdentity.SignatureType(p))).SequenceEqual(slot.Params.Value.Select(Key));
            var localOwner = DeclaringType(localSlot);
            var locals = storageFaces.Where(f => Declares(f, localOwner)).ToArray();
            var previous = methods.Where(m => m.ExistentialCallable == ExistentialCallableRole.Forwarder &&
                m.ClrInterfaceImpls.OrEmpty().Any(r => locals.Any(f => IsSlot(r, ownId, localSlot, f)))).ToArray();
            var inherited = (from a in applications from m in methods
                where exactSlot != null && m.ClrInterfaceImpls.OrEmpty().Any(r => IsSlot(r, exactId, exactSlot, a))
                select (Application: a, Method: m)).ToArray();
            if (exactSlot != null)
                foreach (var m in methods.Where(m => m.ClrInterfaceImpls.HasValue))
                    m.ClrInterfaceImpls = m.ClrInterfaceImpls.Value.Where(r => !applications.Any(f => IsSlot(r, exactId, exactSlot, f))).ToArray();
            // A copied suspend adapter can itself call the erased cold slot. Bind
            // that slot to the authored body; retain the selected adapter when
            // its ABI actually converts values (e.g. distinct closed Task<T>s).
            var parentOwner = DeclaringType(parent);
            var parents = applications.SelectMany(a => SupertypeGraph.ReachableFromClass(a, classHierarchy.Value, references))
                .Where(e => e.isInterface && Declares(e.spec, parentOwner)).Select(e => e.spec).DistinctBy(Key).ToArray();
            foreach (var (slotId, slot, f) in locals.Select(f => (ownId, localSlot, f)).Concat(parents.Select(f => (parentId, parent, f))))
            {
                if (!wired.Add((bodyId, slotId, Key(f)))) continue;
                if (surviving.Add(Key(f))) storage.Interfaces = storage.Interfaces.OrEmpty().Append(f).ToArray();
                var descriptor = Descriptor(slot, f);
                if (!projected && slotId == parentId && Find(slotId) is { } parentEntry && Slot(slotId, true) is { } projectedSlot &&
                    KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(parentEntry.Original, f.Args, references.WitnessConstraintKey) !=
                    KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(body.TypeParams.OrEmpty(), [], references.WitnessConstraintKey))
                {
                    // The parent need not expose every constraint of the implementation.
                    // Its ordinary facade supplies its own proof to its projected slot.
                    var rows = parentEntry.Original.Select(p => CapturedGenericInvocation.CloneParameter(p,
                        t => SupertypeGraph.SubstOwnerTvs(t, f.Args ?? []))).ToArray();
                    var facade = NewSlotForwarder(storage, body, descriptor, rows, isInterface: true);
                    if (referenceBuild) { facade.Body = RefBodySquash.LinkedThrowStubBody(references); continue; }
                    var values = ForwardArguments(facade);
                    BirCallInstance call;
                    if (projectedSlot is ReferencedDeclarationSlot.Local local)
                        call = ClrMemberResolution.SelectedPhysicalInstanceCall(f, local.Method,
                            new BirThis(), values, projectedSlot.Parameters.ToArray(), facade.Ret);
                    else
                    {
                        var selected = projectedSlot.RequireReference();
                        call = ClrMemberResolution.SelectedPhysicalInstanceCall(
                            ClrMemberReferences.MethodOnPhysicalOwner(references, null, selected, selected.DeclaringType, f.Args ?? []),
                            new BirThis(), values, facade.Ret.Value) with { Sig = projectedSlot.Parameters.ToArray() };
                    }
                    facade.Body = ForwardBody(call, facade, projectedSlot.Return, ExactFacadeArguments(facade, parentEntry.Plan));
                    continue;
                }
                var target = Matches(body, descriptor) ? body : previous.SingleOrDefault(m => Matches(m, descriptor));
                ProjectedMethodPlan selectedPlan = null;
                if (projected && slotId == parentId)
                    foreach (var (application, selected) in inherited)
                    {
                        if (MethodEntry(selected) != null || !Matches(selected, descriptor) ||
                            !SupertypeGraph.ReachableFromClass(application, classHierarchy.Value, references)
                                .Any(e => e.isInterface && Key(e.spec) == Key(f))) continue;
                        // Reuse the selected MethodImpl: it already transports witnesses
                        // that this interface, unlike the implementation, does not expose.
                        target = selected;
                        selectedPlan = Find(exactId).Plan.OnOwner(application.Args ?? []);
                        if (CompletionInvocation(selected.Body.OrEmpty()) is { } call && call.OwnerType.OrDefault() is { } before && Key(before) == Key(application))
                            WireCompletionInvocation(call, selected, f, selectedPlan, slotId);
                        break;
                    }
                // Modifier allocation can already have split the selected MethodImpl
                // from its author. A signature bridge is bound to its own slot;
                // it need not be an existential forwarder for the local face.
                if (target == null && methods.Any(m => m.ClrInterfaceImpls.OrEmpty()
                    .Any(r => IsSlot(r, slotId, slot, f)) && Matches(m, descriptor))) continue;
                if (target == null && !projected)
                {
                    TypeNode Value(TypeNode t)
                    {
                        while (t is TypeNode.Mod { Req: false } modifier) t = modifier.Of;
                        return Key(t);
                    }
                    bool CanForward(BirFunctionDeclaration method) =>
                        method.TypeParams.OrEmpty().Length == slot.Arity && Key(method.Ret.Value) == Key(descriptor.Ret.Value) &&
                        method.Params.OrEmpty().Select(p => Value(FunctionSignatureIdentity.SignatureType(p)))
                            .SequenceEqual(descriptor.Params.Value.Select(Value));
                    var selectedBody = CanForward(body) ? body : previous.SingleOrDefault(CanForward);
                    if (selectedBody != null)
                    {
                        var bridge = NewSlotForwarder(storage, selectedBody, descriptor,
                            ReferenceMetadataIndex.CloneReferencedTypeParameters(selectedBody.TypeParams.OrEmpty()), isInterface: true);
                        bridge.Body = referenceBuild ? RefBodySquash.LinkedThrowStubBody(references) :
                            ForwardBody(storage, bridge, selectedBody, Enumerable.Range(0, slot.Arity)
                                .Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray());
                        continue;
                    }
                }
                if (target == null) throw new InvalidOperationException($"No compatible implementation of projected storage slot '{slot.Owner}.{slot.Name}'");
                foreach (var bridge in previous)
                    if (bridge != target) bridge.ClrInterfaceImpls = bridge.ClrInterfaceImpls.OrEmpty().Where(r => !IsSlot(r, slotId, slot, f)).ToArray();
                if (projected)
                {
                    var contract = Find(slotId).Plan.OnOwner(f.Args ?? []);
                    var destination = selectedPlan ?? MethodEntry(target).Plan;
                    if (contract.ForwardTo(destination, references.WitnessConstraintKey) is { } arguments)
                    {
                        target.ClrInterfaceImpls = target.ClrInterfaceImpls.OrEmpty().Where(r => !IsSlot(r, slotId, slot, f)).ToArray();
                        AddSlotForwarder(storage, target, descriptor, contract, arguments, isInterface: true, slotId);
                        continue;
                    }
                }
                if (!target.ClrInterfaceImpls.OrEmpty().Any(r => IsSlot(r, slotId, slot, f)))
                    target.ClrInterfaceImpls = target.ClrInterfaceImpls.OrEmpty().Append(descriptor).ToArray();
                if (!target.Virtual.OrDefault()) { target.Virtual = true; target.ClrFinal = true; }
            }
        }
    }
}
