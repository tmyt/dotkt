using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using Scope = CallableWitnessScope;

// Exact Kotlin declarations keep their CLR constraints. Projected callers
// may select a companion body with separate class and interface witnesses.
// Both entries are published by the producer; callers use declaration IDs,
// never a search for a matching member name or the runtime type of a value.
sealed partial class ProjectedCallableEntries
{
    sealed record Entry(string Name, ProjectedMethodPlan Plan, BirTypeParameter[] Original,
        NullableRepresentationFrame Representations, TypeNode[] Signature)
    {
        internal MethodDefinitionIdentity LocalDefinition { get; init; }
    }
    sealed record Body(IBirTypeDeclaration Owner, BirFunctionDeclaration Method, Entry Entry);
    readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    readonly Dictionary<string, Entry> referencedEntries = new(StringComparer.Ordinal);
    readonly Dictionary<string, (IBirTypeDeclaration Owner, BirFunctionDeclaration Method)> originalSlots = new(StringComparer.Ordinal);
    readonly Dictionary<BirFunctionDeclaration, ProjectedMethodPlan> declarationPlans = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<string, Entry> emittedEntries = new(StringComparer.Ordinal);
    readonly Dictionary<BirFunctionDeclaration, Entry> fixedRelatedBodies = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<string, IReadOnlyDictionary<MethodDefinitionIdentity, BirFunctionDeclaration>> ownerCopies = new(StringComparer.Ordinal);
    readonly Dictionary<string, (ReferencedDeclarationSlot.Local Projected, BirFunctionDeclaration Ordinary)> localSlots = new(StringComparer.Ordinal);
    readonly HashSet<string> exactFacades = new(StringComparer.Ordinal);
    readonly Dictionary<string, BirFunctionDeclaration> constrainedSlots = new(StringComparer.Ordinal);
    readonly Dictionary<(string Name, string Scope), BirTypeParameter[]> ownerConstraints = new();
    readonly Dictionary<string, string> kinds;
    readonly Dictionary<string, BirClassDefinition> classes;
    readonly ReferenceMetadataIndex references;
    readonly IReadOnlyDictionary<string, FBoundStarProjectionErasure.ProjectedStorageOwner> storageOwners;
    readonly Lazy<IReadOnlyDictionary<string, SupertypeGraph.Def>> classHierarchy;
    readonly bool referenceBuild;
    readonly PhysicalDelegateDeclarations delegates;
    readonly CapturedGenericInvocation.PreparedInvocation invocations;

    internal static string EntryId(string id) => DeclarationIdentityBinding.PhysicalOnlyId(id, "constraint-call");
    internal static string ProjectedName(string name) => name + "Projected";
    internal static string MaterialCoreName(string name) => name + "Core";

    string ProjectedName(BirFunctionDeclaration method, ProjectedMethodPlan plan)
    {
        var stem = ProjectedName(method.Name.Value);
        if (plan.AddressOperands.Length == 0) return stem;
        // A fresh location variable replaces the entire pointee. Distinct
        // overloads may therefore have identical projected MethodDefs. Use the
        // displaced signature, never the source ordinal or a transient ID.
        var locations = plan.AddressOperands.Select(i => FunctionSignatureIdentity.SignatureType(method.Params.Value[i]));
        var signature = DeclarationIdentityBinding.PhysicalSignature(method.TypeParams.OrEmpty().Length, locations, null, references);
        return stem + "_" + DeclarationIdentityBinding.StableSuffix(signature);
    }

    // Use the physical entry published for this declaration, or its ordinary
    // interface MethodDef when it has no separate projected entry.
    internal static bool TryReferencedOverrideSlot(ReferenceMetadataIndex references, string id,
        out string slotId, out ReferencedDeclarationSlot slot)
    {
        slotId = references.ProjectedEntry(id);
        if (references.TryDeclarationSignatureSlot(slotId, out slot)) return true;
        slotId = id;
        return references.TryDeclarationSignatureSlot(slotId, out slot) && slot.IsInterface;
    }
    static string ConstrainedSlotId(string id) => DeclarationIdentityBinding.PhysicalOnlyId(id, "constraint-dispatch");
    readonly GenericRepresentationPolicy values;

    internal static bool HasFixedAbi(BirFunctionDeclaration local, string id, ReferenceMetadataIndex references) =>
        local != null ? local.HasNativeOverrideSlot || local.RequiresClrOverride.OrDefault()
        : references.TryDeclarationIdentity(id, out _, out _, out _, out _) &&
          references.ProjectedEntry(id) == null;

    readonly ClrGenericScalarFacades.TaskInputs taskInputs;

    internal ProjectedCallableEntries(BirFileDeclaration[] files, ReferenceMetadataIndex references, bool referenceBuild,
        CapturedGenericInvocation.PreparedInvocation invocations,
        IReadOnlyDictionary<string, FBoundStarProjectionErasure.ProjectedStorageOwner> storageOwners,
        GenericRepresentationPolicy values, PhysicalDelegateDeclarations delegates = null,
        ClrGenericScalarFacades.TaskInputs taskInputs = null)
    {
        this.taskInputs = taskInputs;
        this.delegates = delegates;
        this.references = references;
        this.invocations = invocations;
        this.storageOwners = storageOwners;
        this.values = values;
        classHierarchy = new(() => SupertypeGraph.CollectSource(files));
        this.referenceBuild = referenceBuild;
        classes = files.SelectMany(f => f.Types.OrEmpty()).OfType<BirClassDefinition>()
            .Where(t => t.Name.HasValue).ToLookup(t => t.Name.Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        kinds = LocalKinds(files);
        var bodies = new List<Body>();
        foreach (var type in files.SelectMany(f => f.Types.OrEmpty()))
            foreach (var method in type.Methods.OrEmpty())
                if (method.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault() is string identity)
                    originalSlots.Add(identity, (type, method));

        foreach (var file in files)
        {
            if (file.Methods.HasValue) file.Methods = Declare(file, file.Methods.Value, null, bodies);
            foreach (var type in file.Types.OrEmpty())
                // The reference contract publishes one slot and its exact invoker.
                // A split entry belongs to the implementing declaration, not this interface.
                if (type.Methods.HasValue && type is not BirInterfaceDefinition { ManagedReferenceContract.HasValue: true })
                    type.Methods = Declare(file, type.Methods.Value, type, bodies);
        }
        // Access stubs must describe the selected projected MethodDef exactly,
        // including its extra generic witnesses. Keep the target private.
        BirFunctionDeclaration[] DeclareAccessors(BirFunctionDeclaration[] methods)
        {
            List<BirFunctionDeclaration> result = null;
            foreach (var m in methods)
            {
                if (m.ProjectedAccessBinding is not { } binding) continue;
                var target = binding.Referenced
                    ? FindReferenced(binding.Target)
                    : entries.GetValueOrDefault(binding.Target);
                if (target == null) continue;
                result ??= new(methods);
                var name = m.Name.Value + "Projected";
                for (var i = 0; result.Any(f => f.Name.OrDefault() == name); i++) name = m.Name.Value + "Projected" + i;
                // Method UnsafeAccessors (instance and static) prefix the target owner.
                var plan = target.Plan with { AddressOperands = target.Plan.AddressOperands.Select(i => i + 1).ToArray() };
                var copy = RuntimeMethodDefinitions.CloneForNewDefinitions(m);
                var entry = target with { Name = name, Plan = plan, Signature = AddressSignature(plan, m),
                    LocalDefinition = RuntimeMethodDefinitions.IdentityOf(copy) };
                var id = EntryId(binding.Accessor);
                entries.Add(binding.Accessor, entry);
                emittedEntries.Add(id, entry);
                copy.Name = name;
                copy.TypeParams = entry.Plan.CloneParameters();
                entry.Plan.ApplyAddressFormals(copy.Params.OrEmpty());
                ApplyNativeSignature(copy, plan);
                RoundtripMetadata.StampProjectedMethod(copy, entry.Plan);
                copy.ProjectedAccessBinding = null;
                if (copy.Extern.OrDefault()) DeclarationIdentityBinding.RewriteUnsafeAccessorTarget(copy, target.Name);
                else copy.RoundtripDeclarationIdentity = new BirRoundtripDeclarationIdentity { DeclarationId = id, DeclarationSourceName = name };
                result.Add(copy);
            }
            return result?.ToArray() ?? methods;
        }
        foreach (var file in files)
        {
            if (file.Methods.HasValue) file.Methods = DeclareAccessors(file.Methods.Value);
            foreach (var type in file.Types.OrEmpty())
                if (type.Methods.HasValue) type.Methods = DeclareAccessors(type.Methods.Value);
        }
        var hierarchy = bodies.Any(b => b.Method.SelectedGenericOverrides is { Count: > 0 })
            ? classHierarchy.Value : null;
        foreach (var (owner, method, entry) in bodies)
        {
            if (owner == null || method.SelectedGenericOverrides is not { Count: > 0 } slots) continue;
            foreach (var id in slots.Distinct(StringComparer.Ordinal))
            {
                bool local = localSlots.TryGetValue(id, out var localSlot);
                ReferencedDeclarationSlot slot = localSlot.Projected;
                if (!local)
                {
                    if (!TryReferencedOverrideSlot(references, id, out var slotId, out slot)) continue;
                    if (slotId == id)
                    {
                        if (entry != null)
                            DeclareOrdinaryInterfaceBridge(files, hierarchy, owner, method, entry, id, ordinarySlot: slot);
                        continue;
                    }
                }
                if (entry == null && !slot.IsInterface) continue;
                foreach (var constructed in SelectedConstructions(hierarchy, owner, method, id, slot.Owner, local ? null : slot.RequireReference()))
                {
                    TypeNode Close(TypeNode t) => SupertypeGraph.SubstOwnerTvs(t, constructed.Args ?? []);
                    var descriptor = new BirMethodImpl { Owner = constructed, Member = slot.Name, Arity = slot.Arity,
                        Params = slot.Parameters.Select(Close).ToArray(), Ret = Close(slot.Return) };
                    SelectProjectedSlot(descriptor, slot);
                    if (!local && !slot.IsInterface) BindBaseSlot(descriptor, slot.RequireReference());
                    if (local && slot.IsInterface && !localSlot.Ordinary.Virtual.OrDefault())
                        RetireSlotForwarder(owner, constructed, new ReferencedDeclarationSlot.Local(slot.Owner, localSlot.Ordinary, true), id);
                    else if (!local && references.TryDeclarationSignatureSlot(id, out var facade)
                        && references.EmittedMethodOf(facade.RequireReference()) is { IsVirtual: false } or { IsFinal: true })
                        RetireSlotForwarder(owner, constructed, facade, id);
                    var contract = (local ? entries[id].Plan : references.ProjectedMethod(references.ProjectedEntry(id), id)).OnOwner(constructed.Args ?? []);
                    if (entry == null)
                    {
                        ImplementConstrainedSlot(files, owner, method, constructed, id, contract.AddressOperands, local ? entries[id].Representations :
                            references.NullableMethodFrame(contract.RepresentationDeclaration ?? id));
                        DeclareFixedSlotForwarder(files, owner, method, descriptor, contract, local ? entries[id].Representations :
                            references.NullableMethodFrame(contract.RepresentationDeclaration ?? id), id);
                        continue;
                    }
                    if (slot.IsInterface && !Supplies(contract, entry.Plan))
                    {
                        ReferencedDeclarationSlot ordinary;
                        if (local) ordinary = new ReferencedDeclarationSlot.Local(slot.Owner, localSlot.Ordinary, true);
                        else if (!references.TryDeclarationSignatureSlot(id, out ordinary)) continue;
                        DeclareOrdinaryInterfaceBridge(files, hierarchy, owner, method, entry, id, ordinary, slot, contract, constructed);
                        continue;
                    }
                    var arguments = contract.ForwardTo(entry.Plan, references.WitnessConstraintKey);
                    TypeNode PhysicalSlot(TypeNode t) => ClrMemberResolution.MethodImplComparisonType(t, references);
                    if (owner.Kind.OrDefault() == "interface" ||
                        !descriptor.Params.Value.Select(PhysicalSlot).SequenceEqual(method.Params.OrEmpty().Select(p => PhysicalSlot(FunctionSignatureIdentity.SignatureType(p))))
                        || PhysicalSlot(descriptor.Ret.Value) != PhysicalSlot(method.Ret.Value))
                        arguments ??= Enumerable.Range(0, contract.Parameters.Length).Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
                    if (arguments != null)
                    {
                        AddSlotForwarder(owner, method, descriptor, contract, arguments, slot.IsInterface, id);
                        continue;
                    }
                    if (slot.IsInterface)
                    {
                        // A final Kotlin method can fill a carrier slot directly.
                        // MethodImpl needs a virtual body, not a new override point.
                        if (!method.Virtual.OrDefault()) { method.Virtual = true; method.ClrFinal = true; }
                        method.ClrInterfaceImpls = method.ClrInterfaceImpls.OrEmpty().Append(descriptor).ToArray();
                    }
                    else
                    {
                        method.ClrBaseImpls = method.ClrBaseImpls.OrEmpty().Append(descriptor).ToArray();
                        if (method.Name.Value == slot.Name) method.Override = true;
                    }
                }
            }
        }
    }

    void BindBaseSlot(BirMethodImpl descriptor, System.Reflection.MethodInfo selected) =>
        descriptor.MemberRef = BirMemberReference.FromPhysical(ClrMemberResolution.MemberRefOf(null, references,
            selected, "method", selected.DeclaringType, ((TypeNode.Fqn)descriptor.Owner.Value).Args));

    static void SelectProjectedSlot(BirMethodImpl descriptor, ReferencedDeclarationSlot slot)
    {
        if (slot is ReferencedDeclarationSlot.Local local)
            descriptor.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(local.Method);
        else
            descriptor.SelectedReferenceMethod = slot.RequireReference();
    }

    bool Supplies(ProjectedMethodPlan from, ProjectedMethodPlan to) =>
        to.NativeIndices.All(from.NativeIndices.Contains) && to.ReferenceIndices.All(from.ReferenceIndices.Contains) &&
        from.RelatedForwarding(to, references.WitnessConstraintKey) != null &&
        to.Facets.All(t => from.Facets.Any(s => s.OwnerIndex == t.OwnerIndex &&
            references.WitnessConstraintKey(s.Bound) == references.WitnessConstraintKey(t.Bound)));

    TypeNode.Fqn[] SelectedConstructions(IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy,
        IBirTypeDeclaration owner, BirFunctionDeclaration method, string id, string declaringOwner, System.Reflection.MethodInfo reference)
        => SupertypeGraph.SelectedOverrideOwners(hierarchy[owner.Name.Value], hierarchy, references,
            method.ConstructedOverrideOwners, id, declaringOwner, reference);

    void DeclareFixedSlotForwarder(BirFileDeclaration[] files, IBirTypeDeclaration owner, BirFunctionDeclaration method,
        BirMethodImpl descriptor, ProjectedMethodPlan contract, NullableRepresentationFrame frame, string id, int[] exactLocations = null)
    {
        // Forward in the target MethodDef's physical order. A companion is a
        // representation of its source argument, not another Kotlin parameter.
        var rows = method.TypeParams.Value;
        var targetFrame = RepresentationsFor(method) ?? new NullableRepresentationFrame(rows.Length, []);
        var slotFrame = frame ?? new NullableRepresentationFrame(contract.PrimaryArity, []);
        var primary = Enumerable.Range(0, rows.Length).Select(i => {
            var slot = targetFrame.PhysicalSlot(i);
            return slotFrame.Variable(new TypeNode.Tv("method", slot.SourceIndex), slot.Representation);
        }).ToArray();
        var fixedBody = !method.Abstract.OrDefault() && (!method.Virtual.OrDefault() || method.ClrFinal.OrDefault() ||
            owner is BirClassDefinition type && type.Final.OrDefault());
        BirFunctionDeclaration projectedBody = null;
        if (contract.RelatedArguments.Length != 0 && !method.Abstract.OrDefault()
            && (fixedBody || !referenceBuild && owner is BirClassDefinition cls && !cls.Abstract.OrDefault()))
        {
            // The authored body can run under the Kotlin interface frame even
            // when no single CLR binder can represent its argument groups.
            // It is the implementation only for a final slot or an exact
            // receiver. Never use it in place of a more derived override.
            projectedBody = NewSlotForwarder(owner, method, descriptor, contract.CloneParameters(), true, helper: !fixedBody);
            projectedBody.HasProjectedAddressFrame = contract.AddressOperands.Length != 0;
            var copy = RuntimeMethodDefinitions.CloneForNewDefinitions(method);
            TypedExecutableFrames.RewriteDeclarationFrameInPlace(copy, t =>
                TypedExecutableFrames.RewriteType(t, v => v.Scope == "method" ? primary[v.I] : v));
            for (var i = 0; i < projectedBody.Params.Value.Length; i++)
                projectedBody.Params.Value[i].Binding = copy.Params.Value[i].Binding;
            projectedBody.Body = referenceBuild ? RefBodySquash.LinkedThrowStubBody(references) : copy.Body;
            RoundtripMetadata.StampProjectedMethod(projectedBody, contract);
            projectedBody.RoundtripInvocationPlan = projectedBody.RoundtripInvocationPlan with { Publish = false };
            fixedRelatedBodies.Add(projectedBody, new(projectedBody.Name.Value, contract, contract.Parameters[..contract.PrimaryArity],
                slotFrame, descriptor.Params.Value));
            if (fixedBody) return;
        }
        var actual = primary.Select(contract.NativeArgument).ToArray();
        // An overridable native slot must be dispatched even when the Kotlin
        // interface provides independent argument groups. The target has a
        // single CLR frame; close it at the crossing.
        var crossing = contract.CloseNativeCrossing(method.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType).ToArray(),
            method.Ret.Value, OpenOwner(owner).Args ?? [], primary, references);
        var proofs = new List<BirMethodWitness>();
        var missing = new List<(int Position, TypeNode Bound)>();
        for (int i = 0; i < rows.Length; i++)
        {
            var required = rows[i].Constraints.OrEmpty().Select(t =>
                FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(t, [], actual)).ToArray();
            var position = ((TypeNode.Tv)actual[i]).I;
            var available = contract.Parameters[position].Constraints.OrEmpty();
            var unproved = required.Where(b => actual[i] != b && !available.Any(t => Proves(t, b))).ToArray();
            if (unproved.Length == 0) continue;
            missing.AddRange(unproved.Select(b => (position, b)));
            // The dynamic path reopens the nominal argument; it no longer has
            // the constraints that were statically proved on the material row.
            proofs.Add(new() { Argument = i, Primary = primary[i], Interfaces = required });
        }
        if (crossing == null && (proofs.Count == 0 || NeedsTaskView(method, descriptor.Ret.Value, actual)))
        {
            AddSlotForwarder(owner, method, descriptor, contract, actual, true, id);
            return;
        }
        var bridge = NewSlotForwarder(owner, method, descriptor, contract.CloneParameters(), true);
        bridge.HasProjectedAddressFrame = contract.AddressOperands.Length != 0;
        bridge.Body = referenceBuild ? RefBodySquash.LinkedThrowStubBody(references) : ForwardBody(owner, bridge, method, actual);
        var fallback = bridge.Body.Value[0];
        if (projectedBody != null)
        {
            var receiver = ClrMemberResolution.CompilerCoreInstanceCall(references, new TypeNode.Fqn("System.Object"),
                "GetType", new BirThis(), [], []);
            var arguments = Enumerable.Range(0, contract.Parameters.Length).Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
            bridge.Body = new IBirStatement[] { new BirIf { Branches = new[] { new BirBranch {
                Cond = new BirBinaryOperation { Op = "===", Lhs = receiver, Rhs = new BirClassReference { Type = OpenOwner(owner) } },
                Body = ForwardBody(owner, bridge, projectedBody, arguments),
            } } } }.Concat(bridge.Body.Value).ToArray();
        }
        void DeferFallback()
        {
            if (!referenceBuild) bridge.FixedSlotFallback = (Array.IndexOf(bridge.Body.Value, fallback),
                method.RoundtripDeclarationIdentity.Value.DeclarationId.Value, proofs.ToArray(), exactLocations ?? contract.AddressOperands, crossing);
        }
        if (crossing != null) { DeferFallback(); return; }

        // A concrete nominal witness can satisfy the whole conjunction even if
        // its published row cannot express it. Only genuinely split calls need
        // the same runtime intersection operation as a direct native call.
        var anchors = missing.Distinct().ToArray();
        bool open = false;
        foreach (var (_, bound) in anchors) BirGraphNameFields.VisitTypeNodes(bound, t => open |= t is TypeNode.Tv { Scope: "method" });
        if (open) { DeferFallback(); return; }
        BirFunctionDeclaration Operation(TypeNode.Fqn op, BirFunctionDeclaration slot, BirTypeParameter[] parameters) =>
            NewSlotForwarder(owner, method, new BirMethodImpl {
                Owner = op, Member = slot.Name, Arity = parameters.Length, Params = descriptor.Params, Ret = descriptor.Ret,
                LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(slot),
            }, parameters, true);
        var exact = WithConstraintEvidence(files, owner, method, bridge, anchors, Operation, otherwise: bridge.Body.Value);
        DeferFallback();
        exact.HasProjectedAddressFrame = bridge.HasProjectedAddressFrame;
        exact.Body = referenceBuild ? RefBodySquash.LinkedThrowStubBody(references) : ForwardBody(owner, exact, method, actual);
    }

    void AddSlotForwarder(IBirTypeDeclaration owner, BirFunctionDeclaration target, BirMethodImpl descriptor,
        ProjectedMethodPlan contract, TypeNode[] arguments, bool isInterface, string id)
    {
        // The MethodImpl keeps the selected declaration's ABI. Dispatch to the
        // Kotlin body with its own value parameters and witness ordering.
        var bridge = NewSlotForwarder(owner, target, descriptor, contract.CloneParameters(), isInterface);
        if (!isInterface && customizations.ContainsKey(RuntimeMethodDefinitions.IdentityOf(target)))
            customizationForwarders.Add((owner, target, descriptor));
        bridge.HasProjectedAddressFrame = contract.AddressOperands.Length != 0;
        bridge.Body = referenceBuild ? RefBodySquash.LinkedThrowStubBody(references) :
            NeedsTaskView(target, descriptor.Ret.Value, arguments)
                ? ProjectedTaskBody(owner, bridge, target, (TypeNode.Fqn)descriptor.Owner.Value, contract, id)
                : ForwardBody(owner, bridge, target, arguments);
    }

    // Only an authored suspend bridge materializes a completed value; an ordinary
    // Kotlin method returning Task<T> must retain that task and its identity.
    bool NeedsTaskView(BirFunctionDeclaration target, TypeNode result, TypeNode[] arguments) =>
        target.SuspendBridge.OrDefault() && result is TypeNode.Fqn { Args.Length: 1 } task
        && SuspendColdLowering.DenotesSuspendTask(references, task) &&
        result != FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(target.Ret.Value, [], arguments);

    IBirStatement[] ProjectedTaskBody(IBirTypeDeclaration owner, BirFunctionDeclaration bridge, BirFunctionDeclaration target,
        TypeNode.Fqn instance, ProjectedMethodPlan contract, string id)
    {
        var implementation = target.LocalBodyEntry?.Id ?? target.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault();
        var completion = ((TypeNode.Fqn)bridge.Ret.Value).Args.Single();
        var template = owner.Methods.Value.Single(m => m.ProjectedTaskView is { } view && view == (implementation, id) &&
            m.Ret.OrDefault() is TypeNode.Fqn { Args: [var result] } && result is TypeNode.Tv);
        var body = template.Body.Value.Select(s => (IBirStatement)((BirGraphValue)s).DeepClone()).ToArray();
        if (((TypeNode.Fqn)template.Ret.Value).Args[0] is TypeNode.Tv variable)
            foreach (var s in body) TypedExecutableFrames.RewriteDeclarationFrameInPlace((BirGraphValue)s,
                t => TypedExecutableFrames.RewriteType(t, v => v == variable ? completion : v));
        var call = CompletionInvocation(body) ?? throw new InvalidOperationException("Missing cold call in suspend completion view");
        WireCompletionInvocation(call, bridge, instance, contract, id);
        return body;
    }

    static BirCallInstance CompletionInvocation(IBirStatement[] body)
    {
        BirCallInstance call = null;
        foreach (var s in body) ((BirGraphValue)s).Visit(n => {
            if (n is BirCallInstance { TaskBridgeColdInvocation: true } c)
            {
                if (call != null) throw new InvalidOperationException("Ambiguous cold call in suspend completion view");
                call = c;
            }
        });
        return call;
    }

    void WireCompletionInvocation(BirCallInstance c, BirFunctionDeclaration bridge, TypeNode.Fqn instance, ProjectedMethodPlan contract, string id)
    {
        var hot = references.SelectedSuspendEntry(instance, id);
        var linked = hot == null ? null : references.ReferenceColdEntry(hot);
        var coldId = linked == null ? id + "|cold" : ReferenceMetadataReader.ReadMethodDefinitionId(linked);
        var projection = contract == null ? null : Find(coldId);
        var physicalId = projection == null ? coldId : linked == null ? EntryId(coldId) : references.ProjectedEntry(coldId);
        ReferencedDeclarationSlot cold = projection != null ? localSlots.GetValueOrDefault(coldId).Projected
            : originalSlots.TryGetValue(coldId, out var original)
                ? new ReferencedDeclarationSlot.Local(original.Owner.Name.Value, original.Method, true) : null;
        if (cold == null && !references.TryDeclarationSignatureSlot(physicalId, out cold,
            selectedMethod: projection == null ? linked : null))
            throw new InvalidOperationException($"Projected suspend declaration '{instance.Name}' lacks its selected cold slot '{physicalId}'");
        var selected = cold is ReferencedDeclarationSlot.Local ? null : cold.RequireReference();
        var actual = (projection == null ? null : contract.ForwardTo(projection.Plan.OnOwner(instance.Args ?? []), references.WitnessConstraintKey)) ??
            Enumerable.Range(0, cold.Arity).Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
        var continuation = c.Args.Value[^1];
        if (selected != null) importedCompletions[c] = selected;
        c.Recv = new BirThis(); c.Method = cold.Name; c.Virtual = true;
        c.TypeArgs = actual; c.Sig = cold.Parameters.Select(t => SupertypeGraph.SubstOwnerTvs(t, instance.Args ?? [])).ToArray();
        c.CalleeParams = cold.Parameters; c.CalleeRet = cold.Return;
        c.LocalMethodDefinition = cold is ReferencedDeclarationSlot.Local local ? RuntimeMethodDefinitions.IdentityOf(local.Method) : null;
        // The template's own selection does not describe the wired cold slot: the
        // local definition or the member reference below is the recorded new target.
        c.Target = BirInstanceTarget.Lowered(instance);
        if (c.SelectedGenericCallable != null) c.SelectedGenericCallable = physicalId;
        c.MemberRef = selected == null ? default(OptionalField<BirMemberReference>) :
            BirMemberReference.FromPhysical(ClrMemberResolution.MemberRefOf(null, references, selected, "method", selected.DeclaringType, instance.Args));
        c.Args = bridge.Params.Value.Select(p => (IBirExpression)new BirLocal { Binding = p.Binding }).Append(continuation).ToArray();
    }

    static BirFunctionDeclaration NewSlotForwarder(IBirTypeDeclaration owner, BirFunctionDeclaration target,
        BirMethodImpl descriptor, BirTypeParameter[] parameters, bool isInterface, bool helper = false)
    {
        var names = owner.Methods.Value.Select(m => m.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
        var name = target.Name.Value + "$forward";
        for (int suffix = 0; names.Contains(name); suffix++) name = target.Name.Value + "$forward" + suffix;
        var bridge = new BirFunctionDeclaration {
            Name = name, Params = descriptor.Params.Value.Select((type, i) => new BirParameter {
                Name = i < target.Params.Value.Length ? target.Params.Value[i].Name : "implementation", Type = BirGraphValue.CopyType(type) }).ToArray(),
            Ret = descriptor.Ret, TypeParams = parameters,
            Vis = "private", Virtual = !helper, Abstract = false, ClrFinal = !helper, Static = false, Generated = true,
        };
        if (!helper)
        {
            if (isInterface) bridge.ClrInterfaceImpls = new[] { descriptor };
            else bridge.ClrBaseImpls = new[] { descriptor };
        }
        if (owner.Kind.OrDefault() == "interface") bridge.ClrInterfaceSlotBridge = true;
        owner.Methods = owner.Methods.Value.Append(bridge).ToArray();
        return bridge;
    }

    ProjectedClassStorageFrame Frame(BirTypeParameter[] parameters, bool locations = false,
        Func<int, bool> splitInterfaceConjunction = null) => ProjectedClassStorageFrame.Plan(parameters,
        (_, bound) => (bound, BoundKind(bound)), locations, splitInterfaceConjunction)
        ?.WithDeclaredProofs(values, references.PhysicalConstraintType);

    internal static Dictionary<string, string> LocalKinds(IEnumerable<BirFileDeclaration> files) =>
        files.SelectMany(f => f.Types.OrEmpty()).Where(t => t.Name.HasValue)
            .ToLookup(t => t.Name.Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Kind.OrDefault(), StringComparer.Ordinal);

    string BoundKind(TypeNode.Fqn bound) => values.IsMethodProofBound(bound) ? BoundKind(bound, kinds, references) : null;

    internal static string BoundKind(TypeNode.Fqn bound, IReadOnlyDictionary<string, string> kinds,
        ReferenceMetadataIndex references)
    {
        if (FBoundStarProjectionErasure.IsReferenceRoot(bound, references, physicalTypes: true)) return null;
        if (bound.DeclarationAssembly != null)
        {
            var selected = references.PhysicalTypeForProof(bound);
            return selected?.IsInterface == true ? "interface" : selected?.IsClass == true ? "class" : null;
        }
        return kinds.GetValueOrDefault(bound.Name) ?? (references.IsInterfaceType(bound) ? "interface" :
            references.IsClassType(bound) || references.PhysicalTypeForProof(bound)?.IsClass == true ? "class" : null);
    }

    NullableRepresentationFrame RepresentationsFor(BirFunctionDeclaration m) =>
        m.LocalBodyEntry?.Frame ?? m.ColdRepresentation?.Frame ?? m.RoundtripDeclarationIdentity.OrDefault()?.NullableRepresentationFrame.OrDefault()
        ?? (m.MaterialFrameOrigin is { } id && originalSlots.TryGetValue(id, out var origin) ? RepresentationsFor(origin.Method) : null);

    // A storage-capable binder can need its own material argument independently
    // of how the body or an override uses it. Use the declaring bounds, including
    // dependent edges, for both virtual and nonvirtual entries.
    BirFunctionDeclaration FrameDeclaration(BirFunctionDeclaration method) =>
        method.MaterialFrameOrigin is { } id && originalSlots.TryGetValue(id, out var origin)
            ? origin.Method : method;

    IEnumerable<int> IndependentMaterialArguments(BirFunctionDeclaration method) =>
        IndependentMaterialArguments(method, RepresentationsFor(method), FrameDeclaration(method),
            RepresentationsFor(FrameDeclaration(method)), values);

    static IEnumerable<int> IndependentMaterialArguments(BirFunctionDeclaration method, NullableRepresentationFrame frame,
        BirFunctionDeclaration declaration, NullableRepresentationFrame declaredFrame, GenericRepresentationPolicy values)
    {
        if (method.Extern.OrDefault() || frame == null || declaredFrame == null) yield break;
        var parameters = declaration.TypeParams.OrEmpty();
        foreach (var source in frame.StorageIndices.Order())
        {
            if (source >= declaredFrame.SourceArity) continue;
            var constraints = parameters[declaredFrame.SourcePosition(source)].Constraints.OrEmpty();
            if (declaration.OwnerDependentSourceSlots?.ContainsKey(source) == true ||
                constraints.OfType<TypeNode.Tv>().Any(v => v.Scope == "type") ||
                values.NeedsOpenMethodStorage(NullableRepresentationMaterialization.StorageClassifierBounds(
                    parameters, source, "method", declaredFrame, null, null)))
                yield return frame.SourcePosition(source);
        }
    }

    ProjectedClassStorageFrame MethodFrame(BirFunctionDeclaration method) =>
        MethodFrame(method, RepresentationsFor(method), kinds, references, values, IndependentMaterialArguments(method));

    // Both the CLR scalar surface and the projected callable publisher need
    // this decision before either can move a virtual body. A slot with no
    // interface facets can still require a separate material argument.
    internal static ProjectedClassStorageFrame MethodFrame(BirFunctionDeclaration m, NullableRepresentationFrame representations,
        IReadOnlyDictionary<string, string> kinds, ReferenceMetadataIndex references, GenericRepresentationPolicy values,
        IEnumerable<int> independent = null)
    {
        var parameters = m.TypeParams.OrEmpty();
        independent ??= IndependentMaterialArguments(m, representations, m, representations, values);
        string Kind(TypeNode.Fqn type) => values.IsMethodProofBound(type) ? BoundKind(type, kinds, references) : null;
        bool Nominal(BirTypeParameter row) => row.Constraints.OrEmpty().OfType<TypeNode.Fqn>().Any(bound => Kind(bound) == "class");
        bool NeedsIndependentOrdinary(int source)
        {
            if (source >= m.LocalBodyEntry?.CapturedOwnerStart) return false;
            var ordinary = new TypeNode.Tv("method", representations.SourcePosition(source));
            var nullable = representations.NullableVariable(new TypeNode.Tv("method", source));
            bool Mentions(TypeNode type, TypeNode variable)
            {
                var found = false;
                BirGraphNameFields.VisitTypeNodes(type, t => found |= t == variable);
                return found;
            }
            // A function-signature modifier identifies an overload but does not
            // store the argument. Only the value inside it can require a witness.
            var signature = m.Params.OrEmpty().Select(p => SignatureValueTypes.Of(p.Type.Value))
                .Append(SignatureValueTypes.Of(m.Ret.Value));
            if (!signature.Any(t => Mentions(t, nullable))) return false;
            // An otherwise unbounded, erased argument can use its nullable
            // witness directly. A nominal bound or an observable CLR signature
            // (for example List<B> as well as List<B?>) fixes B independently.
            return parameters[ordinary.I].Constraints.OrEmpty().Any(c => c != nullable && !FBoundStarProjectionErasure.IsReferenceRoot(c, references, physicalTypes: true)) ||
                parameters[ordinary.I].SpecialConstraints.OrEmpty().Length != 0 ||
                parameters.Any(p => p.Constraints.OrEmpty().Any(t => Mentions(t, ordinary))) ||
                signature.Any(t => Mentions(t, ordinary));
        }
        bool NativeClassArgument()
        {
            if (!parameters.Any(Nominal)) return false;
            foreach (var type in ProjectedMethodPlan.MaterialSignature(m.Params.OrEmpty(), m.Ret.OrDefault()))
            {
                bool needs = false;
                ProjectedMethodPlan.NativeUses(type, references, (v, _, _, invariant) => {
                    needs |= invariant && v.Scope == "method" && Nominal(parameters[v.I]);
                    return null;
                });
                if (needs) return true;
            }
            return false;
        }
        return ProjectedClassStorageFrame.Plan(parameters, (_, bound) => (bound, Kind(bound)),
            !m.Extern.OrDefault() && (independent.Any() || representations?.NullableIndices.Any(NeedsIndependentOrdinary) == true ||
                m.Params.OrEmpty().Any(p => ProjectedMethodPlan.HasMethodLocation(p, references)) || NativeClassArgument()))
            ?.WithDeclaredProofs(values, references.PhysicalConstraintType);
    }

    bool IsRootConstraint(TypeNode bound) => FBoundStarProjectionErasure.IsReferenceRoot(bound, references, physicalTypes: true);

    bool IsNominalClassBound(TypeNode.Fqn bound) => BoundKind(bound) == "class";

    bool Nominal(BirTypeParameter p) => p.Constraints.OrEmpty().OfType<TypeNode.Fqn>().Any(IsNominalClassBound);

    bool ProvesReference(TypeNode.Fqn bound) => IsNominalClassBound(bound) && !values.AdmitsValueArgument(bound);

    ProjectedMethodPlan DeclarationPlan(IBirTypeDeclaration owner, BirFunctionDeclaration method, ProjectedClassStorageFrame frame)
    {
        if (declarationPlans.TryGetValue(method, out var plan)) return plan;
        if (method.ImplicitExistentialImplementationId is string origin)
        {
            var implementation = originalSlots[origin];
            return declarationPlans[method] = DeclarationPlan(implementation.Owner, implementation.Method, MethodFrame(implementation.Method));
        }
        // A CLR class has only one inherited base slot. Keep it as the
        // override point; interface MethodImpls can adapt to that frame.
        bool IsInterface(string id) => originalSlots.TryGetValue(id, out var local)
            ? local.Owner.Kind.OrDefault() == "interface" :
                references.TryDeclarationSignatureSlot(references.ProjectedEntry(id), out var slot) && slot.IsInterface;
        var interfaces = new List<ProjectedMethodPlan>();
        IEnumerable<string> contracts = method.SelectedGenericOverrides ?? [];
        // An inherited forwarding body calls the selected base MethodDef;
        // it must meet that entry's constraints without overriding its slot.
        if (method.LocalBodyEntry.HasValue && method.MaterialFrameOrigin is { } body &&
            references.TryDeclarationSignatureSlot(references.ProjectedEntry(body), out var selectedBody) && !selectedBody.IsInterface)
            contracts = contracts.Prepend(body);
        foreach (var id in contracts.OrderBy(IsInterface))
        {
            string declaringOwner;
            System.Reflection.MethodInfo reference = null;
            if (originalSlots.TryGetValue(id, out var local))
            {
                // This slot mirrors our declaration, so it cannot supply an
                // independent inherited contract when choosing our plan.
                if (local.Method.ImplicitExistentialImplementationId is string implementationId
                    && ReferenceEquals(originalSlots[implementationId].Method, method)) continue;
                plan = DeclarationPlan(local.Owner, local.Method, MethodFrame(local.Method));
                if (plan == null) continue;
                declaringOwner = local.Owner.Name.Value;
            }
            else if (references.ProjectedEntry(id) is { } projected && references.TryDeclarationSignatureSlot(projected, out var slot))
            {
                plan = references.ProjectedMethod(projected, id);
                declaringOwner = slot.Owner;
                reference = slot.RequireReference();
            }
            else continue;
            var graph = classHierarchy.Value;
            foreach (var application in SelectedConstructions(graph, owner, method, id, declaringOwner, reference))
            {
                var closed = plan.OnOwner(application.Args ?? []);
                if (!IsInterface(id)) return declarationPlans[method] = closed;
                interfaces.Add(closed);
            }
        }
        if (interfaces.Count != 0)
        {
            if (interfaces.FirstOrDefault(p => interfaces.All(q => Supplies(p, q))) is { } covering)
                return declarationPlans[method] = covering;
            // Independent interfaces may each publish only part of the evidence
            // available to the implementing body. Split the combined requirements
            // once; neither interface's declaration order selects the body's ABI.
            var parameters = interfaces[0].Parameters.Take(interfaces[0].PrimaryArity)
                .Select(p => (BirTypeParameter)p.DeepClone()).ToArray();
            for (int i = 0; i < parameters.Length; ++i)
                parameters[i].Constraints = interfaces.SelectMany(p => p.Parameters[i].Constraints.OrEmpty()
                    .Concat(p.Facets.Where(f => f.OwnerIndex == i).Select(f => f.Bound))).Distinct().ToArray();
            frame = Frame(parameters, true);
        }
        if (frame != null && owner != null && method.LocalBodyEntry is { CapturedOwnerStart: int start } bodyFrame)
        {
            // A lifted receiver is already constructed. Splitting a constraint
            // onto an independent interface witness cannot weaken its primary
            // TypeDef argument (including an inner class's captured prefix).
            var projection = storageOwners.GetValueOrDefault(owner.Name.Value);
            var layout = (owner as BirClassDefinition)?.RoundtripSupertypesPre.OrDefault()?.NullableFrame;
            frame = frame.WithForwardedPrimaryBounds(slot => {
                var source = bodyFrame.Frame.SourceIndex(slot.OwnerIndex);
                if (source is not int index || index < start) return [];
                if (projection == null) return [slot.Bound];
                var primary = layout?.SourcePosition(index - start) ?? index - start;
                return projection.Entry.PrimaryParameters[primary].Constraints.OrEmpty()
                    .Select(t => TypedExecutableFrames.RewriteType(t, v => {
                        if (v.Scope != "type") return null;
                        var captured = layout?.PhysicalSlot(v.I) ?? new NullableRepresentationFrame.Slot(v.I, NullableRepresentationFrame.Role.Ordinary);
                        return bodyFrame.Frame.Variable(new TypeNode.Tv("method", start + captured.SourceIndex), captured.Representation);
                    }));
            });
        }
        return declarationPlans[method] = frame == null ? null : ProjectedMethodPlan.Declare(frame, method.Params.OrEmpty(), references,
            RepresentationsFor(method),
            method.Ret.OrDefault(), Nominal, values,
            IndependentMaterialArguments(method).Concat(interfaces.SelectMany(p => p.NativeIndices)), classHierarchy.Value,
            method.LocalBodyEntry?.CapturedOwnerStart);
    }

    BirFunctionDeclaration[] Declare(BirFileDeclaration file, BirFunctionDeclaration[] source,
        IBirTypeDeclaration owner, List<Body> bodies)
    {
        var result = new List<BirFunctionDeclaration>(source);
        var names = source.Select(m => m.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
        List<(BirFunctionDeclaration Exact, BirFunctionDeclaration TaskCaller)> exactCalls = null;
        foreach (var m in source)
        {
            var identity = m.RoundtripDeclarationIdentity.OrDefault();
            var bodyEntry = m.LocalBodyEntry;
            var carrierSlot = m.ExistentialCallable == ExistentialCallableRole.Slot;
            var carrierBridge = m.ExistentialCallable == ExistentialCallableRole.Forwarder;
            if (bodyEntry == null && carrierBridge && m.SelectedGenericOverrides is { Count: > 0 } implemented)
                bodyEntry = new(DeclarationIdentityBinding.InheritedProjectionId(owner.Name.Value, implemented), null);
            if (HasFixedAbi(m, null, references))
            {
                if (owner != null && m.TypeParams.OrEmpty().Length != 0 && m.SelectedGenericOverrides is { Count: > 0 })
                    bodies.Add(new(owner, m, null));
                continue;
            }
            if ((bodyEntry?.Id ?? identity?.DeclarationId.OrDefault()) is not string id ||
                bodyEntry == null && !carrierSlot && id.Contains(DeclarationIdentityBinding.PhysicalOnlySuffix, StringComparison.Ordinal) ||
                m.TypeParams.OrEmpty() is not { Length: > 0 } parameters) continue;
            var contractSource = m.ImplicitExistentialImplementationId is string origin ? originalSlots[origin].Method : m;
            if (!ReferenceEquals(contractSource, m))
                m.TypeParams = parameters = contractSource.TypeParams.Value.Select(p => (BirTypeParameter)p.DeepClone()).ToArray();
            var ownFrame = MethodFrame(m);
            var plan = DeclarationPlan(owner, m, ownFrame);
            if (plan == null) continue;
            // A published role keeps its ABI name even when an unrelated sibling
            // uses the same stem. The final physical signature check rejects
            // actual collisions; overloads are not collisions.
            var stem = ProjectedName(m, plan);
            var name = stem;
            if (bodyEntry != null && identity == null)
            {
                // An unpublished body helper has no external name contract.
                for (var i = 0; !names.Add(name); i++) name = stem + i;
            }
            else names.Add(name);
            if (contractSource.SelectedGenericOverrides is { Count: > 0 })
            {
                for (var i = 0; i < plan.PrimaryArity; i++)
                {
                    var row = parameters[i];
                    foreach (var required in plan.Parameters[i].Constraints.OrEmpty().OfType<TypeNode.Fqn>())
                        if (!row.Constraints.OrEmpty().Any(c => c == required || Proves(c, required)))
                            row.Constraints = row.Constraints.OrEmpty().Where(c => !Proves(required, c)).Append(required).ToArray();
                }
                foreach (var facet in plan.Facets)
                {
                    // The exact facade supplies this same argument for each nominal
                    // facet. These are the requirements of its selected virtual ABI.
                    var row = parameters[facet.OwnerIndex];
                    row.Constraints = row.Constraints.OrEmpty().Concat(facet.Evidence).Distinct().ToArray();
                }
            }
            var methodFrame = RepresentationsFor(contractSource);
            // The downstream entry must consult the same ordinary/nullable/storage
            // frame as local calls. A mirrored slot has no semantic frame of its own.
            plan = plan with { RepresentationDeclaration = contractSource.ColdRepresentation?.Id ?? m.ImplicitExistentialImplementationId ?? m.MaterialFrameOrigin };
            var copy = RuntimeMethodDefinitions.CloneForNewDefinitions(m);
            // The projected owner may copy this declaration before selecting
            // any of its uses. Publish its definition as part of its birth.
            var entry = new Entry(name, plan, parameters, methodFrame, AddressSignature(plan, m)) {
                LocalDefinition = RuntimeMethodDefinitions.IdentityOf(copy) };
            if (contractSource.SelectedGenericOverrides is { Count: > 0 } && entry.Representations is { } representations)
                foreach (var sourceIndex in representations.StorageIndices)
                {
                    // The exact forwarder passes its storage unchanged to the inherited
                    // projected slot. Its constraints belong to that slot, not to the
                    // overriding source spelling (which may now name one concrete class).
                    var row = representations.Variable(new TypeNode.Tv("method", sourceIndex), NullableRepresentationFrame.Role.Storage).I;
                    parameters[row].Constraints = plan.Parameters[row].Constraints;
                }
            if (contractSource.SelectedGenericOverrides is { Count: > 0 } && m.ColdEntryMachine is { } machine &&
                classes.TryGetValue(machine.Name, out var sm))
            {
                var captured = TypeParameterFrame.Declarations(sm).Skip(machine.OwnerArity).ToArray();
                for (int i = 0; i < parameters.Length; ++i)
                    captured[i].Constraints = parameters[i].Constraints.OrEmpty().Select(t => TypedExecutableFrames.RewriteType(t,
                        v => v.Scope == "method" ? new TypeNode.Tv("type", machine.OwnerArity + v.I) : v)).ToArray();
            }
            entries.Add(id, entry);
            emittedEntries.Add(EntryId(id), entry);
            copy.Name = name;
            copy.Generated = true;
            copy.TypeParams = entry.Plan.CloneParameters();
            entry.Plan.ApplyAddressFormals(copy.Params.OrEmpty());
            ApplyNativeSignature(copy, plan);
            copy.ClrInterfaceImpls = default;
            copy.ClrBaseImpls = default;
            copy.ClrOverrideRef = default;
            copy.RequiresClrOverride = default;
            copy.Override = false;
            // The new entry carries the selected plan, not the copied declaration's source association.
            copy.Attrs = default;
            copy.RoundtripCallableVisibility = default;
            copy.RoundtripMemberOrigin = default;
            RoundtripMetadata.StampProjectedMethod(copy, entry.Plan);
            RuntimeMethodDefinitions.IdentityOf(copy).GeneratedFrom = (MethodRole.ConstraintEntry, id);
            if (bodyEntry is { } local)
            {
                copy.LocalBodyEntry = local with { Id = EntryId(id) };
                // A copy of a published local body owns a distinct MethodDef.
                if (identity != null) RoundtripMetadata.PublishPhysicalMethodDefinition(copy, EntryId(id));
            }
            else copy.RoundtripDeclarationIdentity = new BirRoundtripDeclarationIdentity {
                DeclarationId = EntryId(id), DeclarationSourceName = name };
            if (owner != null && !m.Static.OrDefault())
            {
                if (carrierSlot || carrierBridge) { copy.Virtual = true; copy.ClrFinal = carrierBridge; }
                else if (m.SourceCallableVirtual)
                {
                    exactFacades.Add(id);
                    MakeExactFacade(owner, m, copy, entry.Plan);
                    PlanCustomization(owner, m, copy, entry, id);
                    (exactCalls ??= []).Add((m, TaskCaller(owner, m, copy, id, entry)));
                    if (owner.Kind.OrDefault() == "interface" && m.TypeParams.Value.Any(p => p.Constraints.OrEmpty().Any(HasMethodVariable)))
                        result.Add(DeclareConstrainedSlot(owner, m, names, id));
                }
                else if (m.Virtual.OrDefault())
                {
                    // A non-overridable source method can implement a carrier
                    // slot directly. Its projected entry implements the matching
                    // projected slot, with the same final virtual dispatch.
                    m.ClrFinal = true;
                    copy.Virtual = m.ExistentialCallable == ExistentialCallableRole.DirectImplementation;
                    copy.ClrFinal = copy.Virtual;
                }
            }
            result.Add(copy);
            bodies.Add(new(owner, copy, entry));
            if (owner != null && !copy.Static.OrDefault())
                localSlots.Add(id, (new(owner.Name.Value, copy, owner.Kind.OrDefault() == "interface"), m));
        }
        if (exactCalls != null) ClrGenericScalarFacades.AppendSplitExactCalls(file, owner, result, exactCalls, references, referenceBuild, Proves,
            (exact, surface, available) => PlanOrdinaryOverride(owner, exact, surface, available));
        return result.ToArray();
    }

    static bool HasMethodVariable(TypeNode type)
    {
        bool found = false;
        BirGraphNameFields.VisitTypeNodes(type, t => found |= t is TypeNode.Tv { Scope: "method" });
        return found;
    }

    // The exact entry still owns the joint constraints. Dispatch before the
    // default body splits them into independently constrained projected rows.
    BirFunctionDeclaration DeclareConstrainedSlot(IBirTypeDeclaration owner, BirFunctionDeclaration exact,
        HashSet<string> names, string id)
    {
        var name = exact.Name.Value + "$constraintDispatch";
        names.Add(name);
        var slot = new BirFunctionDeclaration {
            Name = name, Params = exact.Params.Value.Select(p => (BirParameter)p.DeepClone()).ToArray(),
            Ret = exact.Ret, TypeParams = ReferenceMetadataIndex.CloneReferencedTypeParameters(exact.TypeParams.Value),
            Body = exact.Body, Generated = true, Abstract = false, Virtual = true, Vis = "public", RoundtripMetadataPending = true,
            RoundtripDeclarationIdentity = new BirRoundtripDeclarationIdentity {
                DeclarationId = ConstrainedSlotId(id), DeclarationSourceName = name },
        };
        RuntimeMethodDefinitions.IdentityOf(slot).GeneratedFrom = (MethodRole.ConstraintDispatch, id);
        constrainedSlots.Add(id, slot);
        slot.HostedSourceOrigin = exact.HostedSourceOrigin;
        HostedDefinitionOrigins.Forward(exact);
        if (!referenceBuild)
            exact.Body = ForwardBody(owner, exact, slot, Enumerable.Range(0, slot.TypeParams.Value.Length)
                .Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray());
        return slot;
    }

    void ImplementConstrainedSlot(BirFileDeclaration[] files, IBirTypeDeclaration owner, BirFunctionDeclaration target, TypeNode.Fqn construction,
        string id, int[] locations, NullableRepresentationFrame frame)
    {
        ReferencedDeclarationSlot slot;
        BirTypeParameter[] parameters;
        if (constrainedSlots.TryGetValue(id, out var local))
        {
            slot = new ReferencedDeclarationSlot.Local(construction.Name, local, true);
            parameters = ReferenceMetadataIndex.CloneReferencedTypeParameters(local.TypeParams.Value);
        }
        else
        {
            var selected = references.ProjectedEntry(id, MethodRole.ConstraintDispatch);
            if (!references.TryDeclarationSignatureSlot(selected, out slot)) return;
            parameters = references.PhysicalMethodTypeParametersInPhysicalFrame(selected);
        }
        TypeNode Close(TypeNode t) => SupertypeGraph.SubstOwnerTvs(t, construction.Args ?? []);
        foreach (var p in parameters)
            if (p.Constraints.HasValue) p.Constraints = p.Constraints.Value.Select(Close).ToArray();
        var descriptor = new BirMethodImpl { Owner = construction, Member = slot.Name, Arity = parameters.Length,
            Params = slot.Parameters.Select(Close).ToArray(), Ret = Close(slot.Return) };
        SelectProjectedSlot(descriptor, slot);
        // Even an unsplit method frame can have a weakened owner-dependent bound.
        // Use the same physical proof as the projected forwarder before calling the native MethodDef.
        DeclareFixedSlotForwarder(files, owner, target, descriptor, new(parameters, [], []), frame, id, locations);
    }

    void ApplyNativeSignature(BirFunctionDeclaration method, ProjectedMethodPlan plan)
    {
        if (plan.NativeIndices.Length == 0) return;
        foreach (var parameter in method.Params.OrEmpty()) parameter.Type = plan.NativeUse(parameter.Type.Value, references, classHierarchy.Value);
        method.Ret = plan.NativeUse(method.Ret.Value, references, classHierarchy.Value);
    }

    // There is only one virtual slot. The exact entry retains both constraints
    // and forwards its already-proved arguments, even when called from C#.
    void MakeExactFacade(IBirTypeDeclaration owner, BirFunctionDeclaration exact,
        BirFunctionDeclaration implementation, ProjectedMethodPlan plan)
    {
        exact.FacadeModalityFlags = (int)(exact.Abstract.OrDefault() ? MemberFlags.FacadeAbstract :
            exact.ClrFinal.OrDefault() ? MemberFlags.None : MemberFlags.FacadeOpen);
        exact.Abstract = false;
        // A generic owner's existential interface may still require the exact
        // signature. A final CLR slot implements it without exposing a second
        // override point. An interface's own exact entry is a nonvirtual default.
        exact.Virtual = owner.Kind.OrDefault() != "interface";
        exact.Override = false;
        exact.ClrFinal = exact.Virtual.OrDefault();
        exact.ClrBaseImpls = default;
        exact.ClrInterfaceImpls = default;
        // The cloned entry owns the executable source. This declaration only forwards.
        HostedDefinitionOrigins.Forward(exact);
        if (referenceBuild) { exact.Body = RefBodySquash.LinkedThrowStubBody(references); return; }
        exact.Body = ForwardBody(owner, exact, implementation, ExactFacadeArguments(exact, plan));
    }

    static TypeNode[] ExactFacadeArguments(BirFunctionDeclaration exact, ProjectedMethodPlan plan)
    {
        var original = Enumerable.Range(0, exact.TypeParams.Value.Length).Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
        var exactLocations = plan.AddressOperands.Select(i => ((TypeNode.ByRef)SignatureValueTypes.Of(exact.Params.Value[i].Type.Value)).Of);
        return ExactFacadeArguments(plan, original, exactLocations);
    }

    static TypeNode[] ExactFacadeArguments(ProjectedMethodPlan plan, TypeNode[] original, IEnumerable<TypeNode> exactLocations)
    {
        return original.Concat(plan.Facets.Select(f => original[f.OwnerIndex]))
            .Concat(plan.NativeIndices.Select(i => original[i]))
            .Concat(plan.RelatedArguments.Select(i => original[i])).Concat(exactLocations)
            .Concat(plan.ReferenceIndices.Select(_ => new TypeNode.Fqn("System.Object")))
            .Concat(plan.UpperArguments((i, role) => original[role == ProjectedMethodPlan.UpperRole.Storage
                ? plan.UpperInput(i, role) : i])).ToArray();
    }

    static TypeNode.Fqn OpenOwner(IBirTypeDeclaration owner)
    {
        var arity = TypeParameterFrame.Count(owner);
        return new TypeNode.Fqn(owner.Name.Value, arity == 0 ? null :
            Enumerable.Range(0, arity).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray());
    }

    static IBirStatement[] ForwardBody(IBirTypeDeclaration owner, BirFunctionDeclaration exact,
        BirFunctionDeclaration implementation, TypeNode[] arguments)
    {
        var ownerType = OpenOwner(owner);
        var call = ClrMemberResolution.SelectedPhysicalInstanceCall(ownerType, implementation, new BirThis(),
            ForwardArguments(exact), implementation.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType).ToArray(), exact.Ret);
        return ForwardBody(call, exact, implementation.Ret.Value, arguments);
    }

    static IBirExpression[] ForwardArguments(BirFunctionDeclaration exact) =>
        exact.Params.OrEmpty().Select(p => (IBirExpression)new BirLocal { Binding = p.Binding }).ToArray();

    static IBirStatement[] ForwardBody(BirCallInstance call, BirFunctionDeclaration exact,
        TypeNode calleeResult, TypeNode[] arguments)
    {
        call.CalleeRet = calleeResult;
        call.TypeArgs = arguments;
        // Sig and CalleeRet stay in the selected declaration frame for later coercion.
        return SignatureValueTypes.IsVoid(exact.Ret.Value)
            ? new IBirStatement[] { new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(call) }, new BirReturn() }
            : new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(call) } };
    }

    void BindRemainingApplications(BirFileDeclaration[] files)
    {
        foreach (var file in files) file.Visit(n => {
            if (n.MethodWitnessFacts.HasValue || n.MaterialMethodArguments != null || n is BirCallInstance s && s.Super.OrDefault()
                || !referenceBuild && n.SelectedGenericCallable is { } selected && Find(selected) is { } target
                    && (target.Plan.RelatedArguments.Length != 0 || RequiresArrayLocation(n, target)))
                Bind(n, default, default);
        });
    }

    // A native MethodSpec can mention both the owning class's split slots
    // and those of the current Kotlin method. Bind its witnesses once, with
    // both scopes live, before either kind of argument can be erased.
    internal void RewriteBody(BirGraphValue root, IBirTypeDeclaration owner, BirTypeParameter[] ownerParameters,
        ProjectedClassStorageFrame.InterfaceSlot[] ownerSlots, Func<string,string> allocate,
        List<IBirTypeDeclaration> generated, List<BirFunctionDeclaration> helpers, IReadOnlyDictionary<int, TypeNode.Tv> capturedNullable = null,
        IReadOnlyDictionary<int, Scope.MaterialWitness> capturedNative = null, IReadOnlyDictionary<int, TypeNode.Tv> capturedStorage = null)
    {
        var ownerScope = new Scope(ownerParameters, ownerSlots, CapturedNullable: capturedNullable, CapturedNative: capturedNative, CapturedStorage: capturedStorage);
        var ownerMaterial = ownerSlots.Any(slot => slot.MaterialFormal != null) || capturedNative != null;
        BirGraphValue Rewrite(BirGraphValue node, Scope methodScope, Dictionary<BirLocalBinding, TypeNode> locations)
        {
            if (node is IBirExecutablePayload or BirMemberReference) return node;
            if (node is BirFunctionDeclaration method) {
                var entry = MethodEntry(method);
                methodScope = entry != null ? new(entry.Plan.Parameters[..entry.Plan.PrimaryArity], entry.Plan.Facets,
                    entry.Representations, NativePlan: entry.Plan) : new(method.TypeParams.OrEmpty(), []);
                locations = entry?.Plan.AddressOperands is { Length: > 0 } positions ? positions.ToDictionary(
                    i => method.Params.Value[i].Binding.Value, i => ((TypeNode.ByRef)SignatureValueTypes.Of(method.Params.Value[i].Type.Value)).Of) : null;
                // The machine captures this method's lexical frame just like a lambda.
                // Its constructor and local must use one TypeSpec; the initial step is called on the base.
                if (entry != null && method.ColdEntryMachine is { } machine)
                {
                    var scope = methodScope;
                    ProjectedLexicalApplication target = null;
                    TypeNode.Fqn CloseMachine(TypeNode.Fqn f)
                    {
                        if (f.DeclarationAssembly != null || f.Name != machine.Name || f.Args is not { } args) return f;
                        target ??= ProjectLexicalType(f, args, ownerScope, scope, allocate, generated);
                        return target?.Application ?? f;
                    }
                    foreach (var statement in method.Body.OrEmpty())
                        ((BirGraphValue)statement).Visit(n => n.RewriteOwnTypeFieldsInPlace((field, role, t) => {
                            if (role != BirGenericFrameRole.Lexical) return t;
                            var rewritten = SourceDeclarationSignature.RewriteType(t, CloseMachine);
                            return target == null ? rewritten :
                                RuntimeMethodDefinitions.RelocateExecutableOwner(n, field, t, rewritten, target.Methods);
                        }));
                }
            }
            bool material = methodScope.NativePlan?.NativeIndices.Length > 0 || capturedNative != null;
            bool splitStorage = methodScope.Slots?.Length > 0 && methodScope.Representations?.StorageIndices.Count > 0
                || capturedStorage != null;
            bool dependent = methodScope.Representations?.NullableIndices.Count > 0 || capturedNullable != null || material;
            bool splitUse = node is BirGraphNode && (dependent || splitStorage || ownerMaterial)
                || (capturedNative != null || capturedStorage != null) && node is (BirFieldDeclaration or BirParameter or BirFunctionDeclaration);
            TypeNode.Fqn Related(TypeNode.Fqn application) =>
                methodScope.NativePlan?.DependentNativeUse(application, references) ?? FBoundStarProjectionErasure.SelectRelatedNativeApplication(
                application, references, classHierarchy.Value, tv => Scope.MaterialFact(tv, ownerScope, methodScope)?.Variable);
            TypeNode Close(TypeNode type) {
                var closed = dependent ? SourceDeclarationSignature.RewriteType(type,
                    f => CloseDependentOwner(f, ownerScope, methodScope)) : type;
                return material || splitStorage || ownerMaterial ? ProjectedMethodPlan.NativeUses(closed, references,
                    (v, row, args, _) => material || splitStorage ? NativeBodyArgument(v, row, args, ownerScope, methodScope) : null,
                    Related) : closed;
            }
            if (splitUse) node.RewriteOwnTypeFieldsInPlace((field, role, t) =>
                role == BirGenericFrameRole.Lexical && field is not ("calleeRet" or "calleeParams") ? Close(t) : t);
            node.VisitChildSlots(slot => {
                // The executable use supplies the owner. The parameter/result
                // vectors and declaration-side override descriptors are foreign.
                if (splitUse && slot.Value is BirMemberReference member && member.DeclaringType.HasValue)
                {
                    var declaringType = member.DeclaringType.Value;
                    // A MemberRef's scope is already selected. Its declaring TypeSpec can omit that scope on the
                    // embedded name, so the head is read in the MemberRef's assembly, never as a bare spelling;
                    // closing the use rewrites only the head's arguments.
                    if (declaringType is TypeNode.Fqn { DeclarationAssembly: null } head && member.Assembly.HasValue)
                    {
                        var scoped = head with { Assembly = member.Assembly.Value };
                        // Close the same dependent owner as the allocation before
                        // selecting its material arguments. A nominal and nullable
                        // use of one reference binder can share the upper argument.
                        member.DeclaringType = Close(scoped) is TypeNode.Fqn closed ? head with { Args = closed.Args } : declaringType;
                    }
                    else member.DeclaringType = Close(declaringType);
                }
                else slot.Replace(Rewrite(slot.Value, methodScope, locations));
            });
            if (node is BirNew construction)
            {
                if (ReferencedConstruction(construction, ownerScope, methodScope) is { } factory) return factory;
                if (construction.LocalCtorIndex.HasValue &&
                    construction.Type.OrDefault() is TypeNode.Fqn { DeclarationAssembly: null, Args: { } arguments } selected)
                {
                    // The selected constructor retains its ordinal in either ordered clone.
                    if (construction.LexicalConstruction)
                    {
                        if (ProjectLexicalType(selected, arguments, ownerScope, methodScope, allocate, generated) is { } projected)
                            construction.Type = projected.Application;
                    }
                    else if (storageOwners.TryGetValue(selected.Name, out var destination) &&
                        ForwardConstructor(destination.Entry, arguments, ownerScope, methodScope) is { } closed)
                        construction.Type = new TypeNode.Fqn(destination.Implementation, closed);
                }
            }
            if (node is BirNewClosure or BirNewSam)
                ProjectClosureCreation(node, ownerScope, methodScope, allocate, generated);
            if (Bind(node, ownerScope, methodScope, locations != null)) return node;
            if (methodScope.NativePlan is { RelatedArguments.Length: > 0 } relatedPlan && CapturedGenericInvocation.Invocation.Admits(node))
            {
                var call = new CapturedGenericInvocation.Invocation(node);
                if (call.Super && call.Member is { } selected && call.TypeArguments.OrDefault() is { Length: > 0 } actual &&
                    relatedPlan.CloseNativeCrossing(selected.ParameterTypes.Value, selected.ReturnType.Value,
                        RuntimeMethodDefinitions.ExternalOwner(selected).Args ?? [], actual, references) is { } crossing)
                    return invocations.FixedIntersection(call, owner?.Name.Value, owner == null ? [] : TypeParameterFrame.Declarations(owner).ToArray(),
                        references, null, generated, classScope: ownerScope, methodScope: methodScope, allocate: allocate,
                        lexicalDefinition: owner, projectingBody: true, locations: locations, splitDependency: true, nativeCrossing: crossing);
            }
            var dependency = invocations.BindMaterialArguments(node, ownerScope, methodScope, references);
            dependency |= invocations.NeedsNullableRecovery(node, ownerScope, methodScope, references, ProvesReference);
            if ((node.MethodWitnessFacts.HasValue || dependency) && CapturedGenericInvocation.Invocation.Admits(node) &&
                invocations.FixedIntersection(new(node), owner?.Name.Value, owner == null ? [] : TypeParameterFrame.Declarations(owner).ToArray(),
                    references, null, generated, classScope: ownerScope, methodScope: methodScope,
                    allocate: allocate, lexicalDefinition: owner, projectingBody: true, locations: locations,
                    splitDependency: dependency) is { } fixedCall) return fixedCall;
            return CapturedGenericInvocation.ProjectStorageCall(node, ownerScope, methodScope, references, allocate, generated, owner, helpers, locations);
        }
        Rewrite(root, default, null);
    }

    TypeNode.Fqn CloseDependentOwner(TypeNode.Fqn application, Scope owner, Scope method)
    {
        if (application.Args is not { Length: > 1 } args) return application;
        TypeNode[] closed = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (Scope.ReferenceValue(args[i], owner, method, ProvesReference) is not { } value || !args.Contains(value)) continue;
            var key = (application.Name, application.DeclarationAssembly);
            if (!ownerConstraints.TryGetValue(key, out var rows))
                ownerConstraints[key] = rows = application.DeclarationAssembly == null && classes.TryGetValue(application.Name, out var local)
                    ? TypeParameterFrame.Declarations(local).ToArray() : references.SelectedOwnerTypeParametersInPhysicalFrame(application);
            if (rows?.Length != args.Length || rows[i].SpecialConstraints.OrEmpty().Length != 0 ||
                rows[i].Constraints.OrEmpty().Where(b => !IsRootConstraint(b)).ToArray() is not
                    [TypeNode.Tv { Scope: "type" } upper] || args[upper.I] != value) continue;
            (closed ??= args.ToArray())[i] = value;
        }
        return closed == null ? application : application with { Args = closed };
    }

    Entry MethodEntry(BirFunctionDeclaration method) =>
        fixedRelatedBodies.GetValueOrDefault(method) ??
        ((method.LocalBodyEntry?.Id ?? method.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault()) is string id
            ? emittedEntries.GetValueOrDefault(id) : null);

    internal void BindExactOwnerMethods(IBirTypeDeclaration owner, BirTypeParameter[] ownerParameters)
    {
        foreach (var method in owner.Methods.OrEmpty())
            if (MethodEntry(method) == null)
                method.Visit(n => Bind(n, new(ownerParameters, []), new(method.TypeParams.OrEmpty(), [])));
    }

    // A facade that is no longer virtual, or an ordinary slot now served by a
    // projected forwarder, no longer needs its old adapter assignment. Keep
    // the group while any of its other selected slots is still live.
    internal void RetireReplacedOverrides(BirFileDeclaration[] files, HashSet<string> emittedTypes)
    {
        foreach (var owner in files.SelectMany(f => f.Types.OrEmpty()))
            if (owner.Methods.OrEmpty().Any(m => m.ProjectedTaskView != null))
                owner.Methods = owner.Methods.Value.Where(m => m.ProjectedTaskView == null).ToArray();
        if (exactFacades.Count == 0 && replacedAdapterSlots.Count == 0) return;
        HashSet<string> machines = new(StringComparer.Ordinal);
        foreach (var owner in files.SelectMany(f => f.Types.OrEmpty())) RetireAdapterGroups(owner, machines);
        if (machines.Count == 0) return;
        foreach (var file in files)
            foreach (var method in file.Methods.OrEmpty().Concat(file.Types.OrEmpty().SelectMany(t => t.Methods.OrEmpty())))
                if (method.ColdEntryMachine is { } live) machines.Remove(live.Name);
        foreach (var file in files)
            if (file.Types.OrEmpty().Any(t => machines.Contains(t.Name.OrDefault())))
                file.Types = file.Types.Value.Where(t => !machines.Contains(t.Name.OrDefault())).ToArray();
        emittedTypes.ExceptWith(machines);

    }

    void RetireAdapterGroups(IBirTypeDeclaration owner, HashSet<string> machines)
    {
        bool Obsolete(BirMethodImpl d) => replacedAdapterSlots.Contains(d)
            || d.LocalOverrideTarget is { } id && exactFacades.Contains(id);
        HashSet<object> unused = null;
        foreach (var m in owner.Methods.OrEmpty())
        {
            var interfaces = m.ClrInterfaceImpls.OrEmpty();
            var bases = m.ClrBaseImpls.OrEmpty();
            if (!interfaces.Any(Obsolete) && !bases.Any(Obsolete)) continue;
            if (interfaces.Length != 0) m.ClrInterfaceImpls = interfaces.Where(d => !Obsolete(d)).ToArray();
            if (bases.Length != 0) m.ClrBaseImpls = bases.Where(d => !Obsolete(d)).ToArray();
            if (m.OverrideAdapterGroup is { } group)
                (unused ??= new()).Add(group);
        }
        if (unused == null) return;
        // Hot entry, cold entry and cold state machine implement one adapter.
        // A surviving slot on either entry keeps the whole group reachable.
        foreach (var m in owner.Methods.Value)
            if (m.ClrInterfaceImpls.OrEmpty().Length != 0 || m.ClrBaseImpls.OrEmpty().Length != 0)
                unused.Remove(m.OverrideAdapterGroup);
        if (unused.Count == 0) return;
        foreach (var m in owner.Methods.Value)
            if (unused.Contains(m.OverrideAdapterGroup) && m.ColdEntryMachine is { } machine) machines.Add(machine.Name);
        owner.Methods = owner.Methods.Value.Where(m => !unused.Contains(m.OverrideAdapterGroup)).ToArray();
    }

    // Projected storage is a second physical TypeDef. Bind the selected method
    // on that TypeDef before its copied Kotlin declaration identities are retired.
    internal void FinishFixedSlot(IBirTypeDeclaration owner, BirFunctionDeclaration method,
        HashSet<string> emitted, List<IBirTypeDeclaration> generated)
    {
        if (method.FixedSlotFallback is not {} deferred) return;
        var target = owner.Methods.Value.Single(m => m.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault() == deferred.Target);
        var locations = deferred.Locations.ToDictionary(i => method.Params.Value[i].Binding.Value,
            i => ((TypeNode.ByRef)SignatureValueTypes.Of(method.Params.Value[i].Type.Value)).Of);
        ((BirGraphValue)method.Body.Value[deferred.Statement]).VisitOwnChildSlots((_, _, slot) => {
            var call = (BirCallInstance)slot.Value;
            call.MethodWitnessFacts = deferred.Proofs;
            var invoke = invocations.FixedIntersection(new(call), owner.Name.Value, TypeParameterFrame.Declarations(owner).ToArray(),
                references, emitted, generated, lexicalDefinition: owner, locations: locations, physicalTarget: target,
                nativeCrossing: deferred.Crossing);
            slot.Replace(invoke);
        });
        method.FixedSlotFallback = null;
    }

    internal void Finish(BirFileDeclaration[] files, HashSet<string> emittedTypes)
    {
        emittedTypes.UnionWith(operationTypes);
        // Even a consumer with no locally projected declaration can select an
        // imported weak slot. Close it in the caller's actual lexical frame.
        if (referenceBuild) { BindRemainingApplications(files); PublishCustomizations(files, emittedTypes); return; }
        foreach (var file in files)
        {
            var generated = new List<IBirTypeDeclaration>();
            void Process(BirFunctionDeclaration[] methods, IBirTypeDeclaration owner)
            {
                var helpers = new List<BirFunctionDeclaration>();
                var ordinal = 0;
                string Allocate(string role) {
                    string name;
                    do name = (owner?.Name.Value ?? file.FileClass.Value) + "$" + role + ordinal++; while (!emittedTypes.Add(name));
                    return name;
                }
                foreach (var method in methods)
                    if (method.FixedSlotFallback != null) FinishFixedSlot(owner, method, emittedTypes, generated);
                    else if (MethodEntry(method) != null) RewriteBody(method, owner,
                        owner == null ? [] : TypeParameterFrame.Declarations(owner).ToArray(), [], Allocate, generated, helpers);
                    else if (method.LocalBodyEntry.HasValue)
                        method.Visit(n => Bind(n, new(owner == null ? [] : TypeParameterFrame.Declarations(owner).ToArray(), []),
                            new(method.TypeParams.OrEmpty(), [])));
                    else method.Visit(n => {
                        if (n.SelectedGenericCallable is {} selected && Find(selected) is { } target
                            && (target.Plan.ReferenceIndices.Length > 0 || target.Plan.RelatedArguments.Length > 0 || RequiresArrayLocation(n, target)))
                            Bind(n, new(owner == null ? [] : TypeParameterFrame.Declarations(owner).ToArray(), []),
                                new(method.TypeParams.OrEmpty(), []));
                    });
                if (helpers.Count != 0) owner.Methods = owner.Methods.OrEmpty().Concat(helpers).ToArray();
            }
            Process(file.Methods.OrEmpty(), null);
            foreach (var type in file.Types.OrEmpty()) Process(type.Methods.OrEmpty(), type);
            if (generated.Count != 0) file.Types = file.Types.OrEmpty().Concat(generated).ToArray();
        }
        BindRemainingApplications(files);
        PublishCustomizations(files, emittedTypes);
    }

    static TypeNode[] AddressSignature(ProjectedMethodPlan plan, BirFunctionDeclaration declaration) =>
        plan.AddressOperands.Length == 0 && plan.NativeIndices.Length == 0 ? [] : declaration.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray();

    Entry Find(string id) => entries.GetValueOrDefault(id) ?? FindReferenced(id);

    Entry FindReferenced(string id)
    {
        if (referencedEntries.TryGetValue(id, out var found)) return found;
        var entryId = references.ProjectedEntry(id);
        if (!references.TryDeclarationIdentity(entryId, out var name, out _, out _, out _) ||
            references.PhysicalMethodTypeParametersInPhysicalFrame(id) is not { } parameters ||
            references.ProjectedMethod(entryId, id) is not { } plan) return null;
        return referencedEntries[id] = new(name, plan, parameters, references.NullableMethodFrame(plan.RepresentationDeclaration ?? id),
            plan.AddressOperands.Length == 0 && plan.NativeIndices.Length == 0 ? [] : references.SelectedPhysicalMethod(id).GetParameters()
                .Select(references.DeclarationSignatureSlot).ToArray());
    }

    TypeNode Proof(TypeNode ordinary, TypeNode bound, Scope ownerScope, Scope methodScope, TypeNode[] required = null)
    {
        var evidence = Scope.For(ordinary, ownerScope, methodScope).ToArray();
        var bounds = required ?? [bound];
        var facet = evidence.OrderByDescending(e => e.Slot.Bound == bound).FirstOrDefault(e =>
            bounds.All(c => e.Slot.Proves(c, Proves))).Variable;
        if (facet != null) return facet;
        // A material argument, unlike separate interface facets, can
        // witness a conjunction inherited through the nominal class.
        return Scope.MaterialFact(ordinary, ownerScope, methodScope) is { } material &&
            bounds.All(c => material.Formal.Constraints.OrEmpty().Any(b => Proves(b, c))) ? material.Variable : null;
    }

    bool Proves(TypeNode source, TypeNode target) =>
        ProjectedConstructorPlan.Proves(source, target, classHierarchy.Value, references);

    TypeNode NativeBodyArgument(TypeNode.Tv source, BirTypeParameter formal, TypeNode[] arguments,
        Scope owner, Scope method)
    {
        if (Scope.MaterialFact(source, owner, method) is { } established) return established.Variable;
        if (Scope.Storage(source, owner, method) is not { } storage || formal.SpecialConstraints.OrEmpty().Length != 0
            || formal.Constraints.OrEmpty() is not { Length: > 0 } constraints) return source;
        // The native application has a single CLR argument for the whole conjunction.
        // Separate interface witnesses are not interchangeable with that stored value type.
        var scope = source.Scope == "method" ? method : owner;
        var required = constraints.Select(c => SupertypeGraph.SubstOwnerTvs(c, arguments)).ToArray();
        bool Satisfies(TypeNode.Tv variable) => required.All(c =>
            scope.Parameters[variable.I].Constraints.OrEmpty().Any(bound => Proves(bound, c)));
        return !Satisfies(source) && Satisfies(storage) ? storage : source;
    }

    internal TypeNode[] ForwardConstructor(ProjectedConstructorPlan plan, TypeNode[] actual, Scope owner, Scope method)
    {
        if (!plan.Facets.Any(f => actual[f.Primary] is TypeNode.Tv tv &&
                (tv.Scope == "method" ? method : owner).Slots?.Any(s => s.OwnerIndex == tv.I) == true)) return null;
        return plan.Close(actual, (f, required) =>
        {
            if (!f.NativeArgument || actual[f.Primary] is not TypeNode.Tv v)
                return Proof(actual[f.Primary], required, owner, method) ?? actual[f.Primary];
            var scope = v.Scope == "method" ? method : owner;
            var requiredRows = f.Constraints.Select(c => SupertypeGraph.SubstOwnerTvs(c, actual)).ToArray();
            if (Scope.MaterialFact(v, owner, method) is { } material &&
                requiredRows.All(c => material.Formal.Constraints.OrEmpty().Any(b => Proves(b, c))))
                return material.Variable;
            var slots = scope.Slots ?? [];
            var sameValue = slots.Select((slot, i) => (slot, i))
                .Where(row => row.slot.OwnerIndex == v.I && row.slot.NativeArgument).ToArray();
            if (sameValue.Length == 0)
            {
                // A method's interface facets can be independent. Its physical storage
                // parameter, when present, can prove the native conjunction on one type.
                if (Scope.Storage(v, owner, method) is { } storage)
                {
                    var bounds = scope.Parameters[storage.I].Constraints.OrEmpty();
                    if (f.Constraints.All(c => bounds.Any(b => ProjectedConstructorPlan.Proves(b,
                        SupertypeGraph.SubstOwnerTvs(c, actual), classHierarchy.Value, references)))) return storage;
                }
                return Proof(v, required, owner, method) ?? v;
            }
            // All native uses of this source argument share one CLR value witness.
            // The open caller formal must prove the callee's whole conjunction.
            foreach (var row in sameValue)
                if (requiredRows.All(c => row.slot.Proves(c, Proves)))
                    return new TypeNode.Tv(v.Scope, scope.Parameters.Length + row.i);
            throw new InvalidOperationException("Projected constructor argument lacks its declared native interface proof");
        });
    }

    BirCallStatic ReferencedConstruction(BirNew creation, Scope owner, Scope method)
    {
        if (creation.ReferencedProjectedFactory is not { } factory ||
            creation.Type.OrDefault() is not TypeNode.Fqn { Args: { } actual }) return null;
        var plan = references.ConstructorPlan(factory, nativeNames: true);
        if (ForwardConstructor(plan, actual, owner, method) is not { } arguments) return null;
        return CallReferencedFactory(creation, factory, arguments, references);
    }

    internal static BirCallStatic CallReferencedFactory(BirNew creation, ReferenceMetadataIndex.ProjectedConstructorFactory factory,
        TypeNode[] arguments, ReferenceMetadataIndex references)
    {
        var selected = factory.Physical;
        var target = ClrMemberResolution.MemberRefOf(null, references, selected, "method", selected.DeclaringType, null);
        var signature = target.ParameterTypes.Select(t =>
            FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(t, [], arguments)).ToArray();
        // The MemberRef's declaring head is spelled in its own reference; the call's owner is that selected TypeDef.
        return new BirCallStatic {
            Target = BirStaticTarget.Lowered(references.ScopedTypeNode(factory.Declaration.DeclaringType)).Bound(BirMemberReference.FromPhysical(target)),
            Method = target.Name, TypeArgs = arguments,
            Args = creation.Args, Sig = signature, Ret = target.ReturnType };
    }

    void ProjectClosureCreation(BirGraphValue node, Scope owner, Scope method, Func<string,string> allocate,
        List<IBirTypeDeclaration> generated)
    {
        if (method.Slots is not { Length: > 0 } && owner.Slots is not { Length: > 0 } &&
            method.Representations?.NullableIndices.Count is not > 0 && method.NativePlan?.NativeIndices.Length is not > 0 &&
            owner.CapturedNullable == null && owner.CapturedNative == null) return;
        var target = node is BirNewClosure c ? c.ClosureType.OrDefault() : ((BirNewSam)node).SamType.OrDefault();
        if (target is not TypeNode.Fqn { DeclarationAssembly: null } named || node.ApplicationTypeArguments.OrDefault() is not { } args) return;
        if (ProjectLexicalType(named, args, owner, method, allocate, generated) is not { } projected) return;
        node.ApplicationTypeArguments = projected.Application.Args;
        var destination = new TypeNode.Fqn(projected.Application.Name);
        if (node is BirNewClosure lambda)
            lambda.ClosureType = RuntimeMethodDefinitions.RelocateExecutableOwner(lambda, "closureType", named, destination, projected.Methods);
        else ((BirNewSam)node).SamType = destination;
    }

    sealed record ProjectedLexicalApplication(TypeNode.Fqn Application, IReadOnlyDictionary<MethodDefinitionIdentity, BirFunctionDeclaration> Methods);

    ProjectedLexicalApplication ProjectLexicalType(TypeNode.Fqn named, TypeNode[] args, Scope owner, Scope method,
        Func<string,string> allocate, List<IBirTypeDeclaration> generated)
    {
        BirClassDefinition Definition(string name) => classes.GetValueOrDefault(name)
            ?? generated.OfType<BirClassDefinition>().FirstOrDefault(t => t.Name.OrDefault() == name);
        if (Definition(named.Name) is not { } original) return null;
        var parameters = TypeParameterFrame.Declarations(original).ToArray();
        if (parameters.Length != args.Length) return null;
        // Capture placement has re-bound the lexical frame to this TypeDef.
        // Re-bind each split edge using the creation's actual arguments;
        // the exact definition keeps its original constraints.
        Dictionary<int,TypeNode.Tv> lost = null;
        for (int i = 0; i < args.Length; i++)
            if (Scope.SplitNullable(args[i], owner, method) is { } companion)
                foreach (var upper in parameters[i].Constraints.OrEmpty().OfType<TypeNode.Tv>())
                    if (upper.Scope == "type" && upper.I < args.Length && args[upper.I] == companion)
                        (lost ??= new())[i] = upper;
        var material = args.Select((arg, i) => (index: i, witness: Scope.MaterialFact(arg, owner, method)))
            .Where(r => r.witness != null).ToArray();
        var prefix = original.CapturedTypeParams.OrEmpty().Length;
        var layout = original.RoundtripSupertypesPre.OrDefault()?.NullableFrame;
        // Only a selected caller facet can justify splitting an interface-only
        // conjunction. A captured prefix or a representation companion is not
        // a new ordinary binder; keep its existing physical bounds.
        bool SplitInterfaceConjunction(int index) => index >= prefix &&
            (layout == null || index < layout.PhysicalArity && layout.PhysicalSlot(index).Representation == NullableRepresentationFrame.Role.Ordinary) &&
            Scope.For(args[index], owner, method).Any() &&
            parameters[index].Constraints.OrEmpty().All(b => b is TypeNode.Fqn f && BoundKind(f) == "interface");
        if (Frame(parameters, lost != null || material.Length != 0, SplitInterfaceConjunction) is not { } frame) return null;
        var split = frame.Interfaces.Where(s => s.OwnerIndex >= prefix && Proof(args[s.OwnerIndex],
            SupertypeGraph.SubstOwnerTvs(s.Bound, args), owner, method) != null).ToArray();
        if (split.Length == 0 && lost == null && material.Length == 0) return null;
        var copy = RuntimeMethodDefinitions.CloneForNewDefinitions(original, out var copiedMethods);
        copy.Name = allocate("closure");
        copy.RoundtripTypeHeaderPending = default;
        copy.RoundtripSupertypesPre = default;
        var full = ProjectedClassStorageFrame.Declare(parameters, split);
        if (lost != null)
            foreach (var (ordinary, nullable) in lost)
                full[ordinary].Constraints = full[ordinary].Constraints.OrEmpty().Where(b => b != nullable).ToArray();
        split = split.Select((s, i) => s with { Evidence = full[parameters.Length + i].Constraints.OrEmpty() }).ToArray();
        var arguments = args.Concat(split.Select(s => Proof(args[s.OwnerIndex],
            SupertypeGraph.SubstOwnerTvs(s.Bound, args), owner, method))).Concat(material.SelectMany(r =>
            r.witness.Reference == null ? new[] { r.witness.Variable } : new[] { r.witness.Variable, r.witness.Reference })).ToArray();
        Dictionary<int, Scope.MaterialWitness> captured = null;
        foreach (var (index, witness) in material)
        {
            var row = (BirTypeParameter)witness.Formal.DeepClone();
            if (row.Constraints.HasValue) row.Constraints = row.Constraints.Value.Select(c => TypedExecutableFrames.RewriteType(c, v =>
                Array.IndexOf(arguments, v) is var i && i >= 0 ? new TypeNode.Tv("type", i)
                    : throw new InvalidOperationException("Material argument constraint is outside the captured frame"))).ToArray();
            (captured ??= new()).Add(index, new(new TypeNode.Tv("type", full.Length), row,
                witness.Reference == null ? null : new TypeNode.Tv("type", full.Length + 1)));
            full = full.Append(row).ToArray();
            if (witness.Reference != null)
                full = full.Append(new BirTypeParameter { Name = "$refMaterial" + index, SpecialConstraints = new[] { "class" } }).ToArray();
        }
        copy.TypeParams = full[prefix..];
        if (prefix != 0) copy.CapturedTypeParams = full[..prefix];
        var children = new List<IBirTypeDeclaration>();
        Dictionary<int, TypeNode.Tv> storage = null;
        for (int i = 0; i < args.Length; ++i)
            if (Scope.Storage(args[i], owner, method) is { } witness && Array.IndexOf(args, witness) is var j && j >= 0)
                (storage ??= new())[i] = new TypeNode.Tv("type", j);
        var width = full.Length - parameters.Length;
        FBoundStarProjectionErasure.ProjectLexicalClosures(copy, named.Name, copiedMethods, width, full, Definition, allocate, children,
            RegisterOwnerCopy);
        copy.Visit(n => n.RewriteOwnTypeFieldsInPlace((field, _, type) => {
            var rewritten = SourceDeclarationSignature.RewriteType(type, f => f.DeclarationAssembly == null
                && f.Name == named.Name && f.Args?.Length == args.Length
                ? new TypeNode.Fqn(copy.Name.Value, f.Args.Concat(Enumerable.Range(args.Length, width)
                    .Select(i => (TypeNode)new TypeNode.Tv("type", i))).ToArray()) : f);
            return RuntimeMethodDefinitions.RelocateExecutableOwner(n, field, type, rewritten, copiedMethods);
        }));
        children.Add(copy);
        LocalFieldDefinitions.BindProjectedCopies(children);
        foreach (var closure in children.OfType<BirClassDefinition>())
        {
            classes.Add(closure.Name.Value, closure);
            var helpers = new List<BirFunctionDeclaration>();
            RewriteBody(closure, closure, full[..parameters.Length], split, allocate, generated, helpers, lost, captured, storage);
            // After body binding, retire publication of the original declaration IDs.
            // The exact definition keeps those IDs; the copy has its own local slots.
            foreach (var body in closure.Methods.OrEmpty()) body.RoundtripDeclarationIdentity = default;
            foreach (var constructor in closure.Ctors.OrEmpty()) constructor.RoundtripDeclarationIdentity = default;
            if (helpers.Count != 0) closure.Methods = closure.Methods.OrEmpty().Concat(helpers).ToArray();
            generated.Add(closure);
        }
        return new(new TypeNode.Fqn(copy.Name.Value, arguments), copiedMethods);
    }

    // A later witness selection can change which entry is called after the
    // owner has already been copied. Keep the declaration correspondence, not
    // just the rewritten TypeSpec. Compose successive copies by exact token.
    internal void RegisterOwnerCopy(string source, string destination,
        IReadOnlyDictionary<MethodDefinitionIdentity, BirFunctionDeclaration> direct)
    {
        foreach (var method in direct.Values) RuntimeMethodDefinitions.IdentityOf(method);
        if (!ownerCopies.TryGetValue(source, out var previous))
        {
            ownerCopies.Add(destination, direct);
            return;
        }
        var inherited = new Dictionary<MethodDefinitionIdentity, BirFunctionDeclaration>(direct);
        foreach (var (root, method) in previous)
            if (direct.TryGetValue(RuntimeMethodDefinitions.IdentityOf(method), out var copy))
                inherited.TryAdd(root, copy);
        ownerCopies.Add(destination, inherited);
    }

    MethodDefinitionIdentity LocalEntryOnOwner(Entry entry, TypeNode owner)
    {
        var definition = entry.LocalDefinition ?? throw new InvalidOperationException("Selected projected local MethodDef is absent");
        if (owner is not TypeNode.Fqn { DeclarationAssembly: null } local || !ownerCopies.TryGetValue(local.Name, out var copies))
            return definition;
        return copies.TryGetValue(definition, out var copied) ? RuntimeMethodDefinitions.IdentityOf(copied)
            : throw new InvalidOperationException($"Projected local owner '{local.Name}' has no copy of the selected callable entry");
    }

    bool Bind(BirGraphValue node, Scope ownerScope, Scope methodScope, bool locationBody = false)
    {
        if (node.SelectedGenericCallable is not { } id ||
            node.ApplicationTypeArguments.OrDefault() is not { } actual) return false;
        if (Find(id) is not { } target || actual.Length != target.Original.Length) return false;
        var member = node switch {
            BirCallStatic s => s.MemberRef.OrDefault(), BirCallInstance c => c.MemberRef.OrDefault(),
            BirNewDelegate d => d.MemberRef.OrDefault(), BirNewBoundDelegate d => d.MemberRef.OrDefault(),
            BirConstrainedCall c => c.MemberRef.OrDefault(), _ => null };
        var ownerType = member?.DeclaringType.OrDefault() ?? FBoundStarProjectionErasure.SourceSelectedOwner(node);
        var ownerArgs = (ownerType as TypeNode.Fqn)?.Args ?? [];
        bool Declares(TypeNode argument, TypeNode bound) => argument is TypeNode.Tv v
            && (v.Scope == "method" ? methodScope : ownerScope).Parameters is { } parameters
            && v.I < parameters.Length && parameters[v.I].Constraints.OrEmpty().Contains(bound);
        var (primary, splitNullable) = CloseNullableArguments();
        var related = target.Plan.CloseRelated(primary, ownerArgs, methodScope.NativePlan, node.ClosedNativeConstructionViews,
            references, target.Plan.RelatedArguments.Length == 0 ? null : classHierarchy.Value);
        var native = target.Plan.RelatedArguments.Length != 0 && node.ClosedNativeConstructionViews is { } closed
            ? target.Plan.ClosedNativeArguments(closed, references, classHierarchy.Value) : null;
        var application = target.Plan.Close(primary, ownerArgs, node.MethodWitnessFacts.OrEmpty(),
            target.Original, target.Representations, node is BirCallInstance super && super.Super.OrDefault() ||
                locationBody && target.Plan.AddressOperands.Length != 0 || RequiresArrayLocation(node, target) || splitNullable ||
                target.Plan.NativeIndices.Any(i => Material(i) != actual[i]) ||
                target.Plan.RelatedArguments.Select((i, j) => related[j] != null && related[j] != actual[i]).Any(changed => changed) ||
                target.Plan.ReferenceIndices.Any(i => ProjectedMethodPlan.UpperRoles.Any(role => {
                    var argument = Input(i, role, actual);
                    return Upper(i, role, argument) != argument;
                })),
            (t, b, rows) => Proof(t, b, ownerScope, methodScope, rows), Declares,
            Proves);
        TypeNode Material(int i) => native?.GetValueOrDefault(i) ?? node.MaterialMethodArguments?.GetValueOrDefault(i) ??
            Scope.Material(actual[i], ownerScope, methodScope);
        TypeNode Input(int i, ProjectedMethodPlan.UpperRole role, TypeNode[] arguments) =>
            role == ProjectedMethodPlan.UpperRole.Material ? Material(i) : arguments[target.Plan.UpperInput(i, role)];
        TypeNode Upper(int i, ProjectedMethodPlan.UpperRole role, TypeNode arg)
        {
            if (actual[i] is TypeNode.Tv { Scope: "method" } input && methodScope.NativePlan is {} plan &&
                plan.UpperPosition(input.I, role) is >= 0 and var p &&
                arg == new TypeNode.Tv("method", plan.UpperInput(input.I, role))) return new TypeNode.Tv("method", p);
            var sourceIndex = target.Representations?.PhysicalSlot(i).SourceIndex ?? i;
            foreach (var candidate in (node as BirCallInstance)?.SelectedOwnerUppers?.GetValueOrDefault(sourceIndex) ?? [])
            {
                var upper = references.PhysicalConstraintType(candidate);
                if (arg == upper || Declares(arg, upper) || Proves(arg, upper)) return upper;
            }
            foreach (var edge in target.Original[i].Constraints.OrEmpty().OfType<TypeNode.Tv>())
            {
                var upper = (edge.Scope == "method" ? actual : ownerArgs).ElementAtOrDefault(edge.I);
                if (upper != null && (arg == upper || Declares(arg, upper) || Proves(arg, upper))) return upper;
            }
            if (arg is TypeNode.Tv v && (v.Scope == "method" ? methodScope : ownerScope).Parameters?.ElementAtOrDefault(v.I)
                ?.Constraints.OrEmpty().OfType<TypeNode.Tv>().FirstOrDefault() is { } lexical) return lexical;
            return arg;
        }
        TypeNode ReferenceMaterial(int i)
        {
            var m = Material(i);
            var proof = Scope.MaterialFact(actual[i], ownerScope, methodScope);
            if (proof?.Variable == m && proof.Reference != null) return proof.Reference;
            if (m is TypeNode.Array or TypeNode.Fn) return m;
            if (m is TypeNode.Fqn f && (kinds.GetValueOrDefault(f.Name) is "interface" or "class" ||
                references.IsInterfaceType(f) || references.IsClassType(f))) return m;
            if (m is TypeNode.Tv v)
            {
                var rows = v.Scope == "method" ? methodScope.NativePlan?.Parameters ?? methodScope.Parameters : ownerScope.Parameters;
                var row = proof?.Variable == m ? proof.Formal : rows?.ElementAtOrDefault(v.I);
                if (row != null && (row.SpecialConstraints.OrEmpty().Contains("class") ||
                    row.Constraints.OrEmpty().OfType<TypeNode.Fqn>().Any(ProvesReference))) return m;
                if (m != actual[i]) throw new InvalidOperationException("Split open material has no forwarded reference evidence");
            }
            return new TypeNode.Fqn("System.Object");
        }
        (TypeNode[] Arguments, bool Split) CloseNullableArguments()
        {
            var arguments = actual;
            var split = false;
            if (target.Representations is not { } layout) return (arguments, split);
            foreach (var source in layout.NullableIndices)
            {
                var ordinary = layout.SourcePosition(source);
                var nullable = layout.NullableVariable(new TypeNode.Tv("method", source));
                if (!target.Original[ordinary].Constraints.OrEmpty().Contains(nullable) ||
                    target.Plan.Parameters[ordinary].Constraints.OrEmpty().Contains(nullable)) continue;
                // The exact edge can close both rows to the same nominal class.
                // The projected entry dropped that edge, so the nullable row
                // can keep the selected representation, e.g. in an invariant
                // native application, without replacing the ordinary proof.
                if (node.MaterialMethodArguments?.GetValueOrDefault(nullable.I) is { } material && material != actual[nullable.I])
                {
                    if (ReferenceEquals(arguments, actual)) arguments = actual.ToArray();
                    arguments[nullable.I] = material;
                    split = true;
                }
                else if (Scope.SplitNullable(actual[ordinary], ownerScope, methodScope) == actual[nullable.I]) split = true;
            }
            return (arguments, split);
        }
        node.ApplicationTypeArguments = application.Arguments;
        node.MethodWitnessFacts = default;
        if (!application.Projected) return true;
        if (target.Plan.AddressOperands.Length != 0 || target.Plan.NativeIndices.Length != 0)
        {
            // Specialize the location arguments again when the actual field or
            // local's CLR storage has been bound. Operand evaluation is unchanged.
            var locationTypes = target.Plan.AddressArguments(target.Signature, ownerArgs, primary);
            node.ApplicationTypeArguments = application.Arguments.Concat(target.Plan.NativeIndices.Select(Material))
                .Concat(target.Plan.RelatedArguments.Select((i, j) => related[j] ?? application.Arguments[i])).Concat(locationTypes)
                .Concat(target.Plan.ReferenceIndices.Select(ReferenceMaterial))
                .Concat(target.Plan.UpperArguments((i, role) => Upper(i, role, Input(i, role, application.Arguments)))).ToArray();
            // The selected MethodDef has an open location variable here, even
            // when the exact entry used the primary method variable instead.
            TypeNode[] Open(OptionalField<TypeNode[]> sig) => target.Plan.SelectedSignature(sig.OrDefault() ?? target.Signature, references, classHierarchy.Value);
            OptionalField<TypeNode[]> Link(OptionalField<TypeNode[]> descriptor) =>
                descriptor.HasValue ? OptionalField<TypeNode[]>.Of(Open(descriptor)) : descriptor;
            OptionalField<TypeNode> Result(OptionalField<TypeNode> ret) =>
                ret.HasValue ? OptionalField<TypeNode>.Of(target.Plan.NativeUse(ret.Value, references, classHierarchy.Value)) : ret;
            switch (node) {
                case BirCallStatic c: c.Sig = Open(c.Sig); c.CalleeParams = Link(c.CalleeParams); c.CalleeRet = Result(c.CalleeRet); break;
                case BirCallInstance c: c.Sig = Open(c.Sig); c.CalleeParams = Link(c.CalleeParams); c.CalleeRet = Result(c.CalleeRet); break;
                case BirConstrainedCall c: c.Sig = Open(c.Sig); c.CalleeParams = Link(c.CalleeParams); c.CalleeRet = Result(c.CalleeRet); break;
                case BirNewDelegate d: d.Sig = Open(d.Sig); d.CalleeParams = Link(d.CalleeParams); d.CalleeRet = Result(d.CalleeRet); break;
                case BirNewBoundDelegate d: d.Sig = Open(d.Sig); d.CalleeParams = Link(d.CalleeParams); d.CalleeRet = Result(d.CalleeRet); break;
            }
            if (target.Plan.AddressOperands.Length != 0 && node is (BirCallStatic or BirCallInstance or BirConstrainedCall))
                node.LocationOperandFacts = target.Plan.AddressOperands;
        }
        var selected = member == null ? null : references.SelectedPhysicalMethod(references.ProjectedEntry(id)) as System.Reflection.MethodInfo;
        if (member != null && selected == null)
            throw new InvalidOperationException("Selected projected MethodDef is absent");
        if (selected != null && node is BirCallInstance request && request.Super.OrDefault()
            && references.GeneratedMember(selected, MethodRole.KotlinBase) is { } implementation)
            selected = implementation;
        var reference = selected == null ? default(OptionalField<BirMemberReference>) :
            OptionalField<BirMemberReference>.Of(BirMemberReference.FromPhysical(ClrMemberReferences.MethodOnPhysicalOwner(
                references, null, selected, selected.DeclaringType, ownerArgs)));
        node.LocalMethodDefinition = reference.HasValue ? null : LocalEntryOnOwner(target, ownerType);
        switch (node) {
            case BirCallStatic s: s.Method = target.Name; if (reference.HasValue) s.Target = s.Target.Bound(reference.Value); break;
            case BirCallInstance c:
                c.Method = selected?.Name ?? target.Name;
                if (reference.HasValue)
                {
                    c.MemberRef = reference;
                    if (c.Target.SelectedBaseMethod != null) c.Target = c.Target with { SelectedBaseMethod = selected };
                }
                break;
            case BirConstrainedCall c: c.Method = target.Name; if (reference.HasValue) c.Target = BirConstrainedTarget.External(reference.Value); break;
            case BirNewDelegate d: d.Method = target.Name; if (reference.HasValue) d.MemberRef = reference; break;
            case BirNewBoundDelegate d: d.Method = target.Name; if (reference.HasValue) d.MemberRef = reference; break;
            default: throw new InvalidOperationException("Expected a selected generic call");
        }
        return true;
    }

    // Neither a closed unsigned classifier nor an open Kotlin element type
    // determines a CLR pointee. Use the projected entry if the selected
    // address operand must carry independent array storage evidence.
    bool RequiresArrayLocation(BirGraphValue node, Entry target)
    {
        var operands = node switch {
            BirCallStatic c => c.Args.OrDefault(), BirCallInstance c => c.Args.OrDefault(),
            BirConstrainedCall c => c.Args.OrDefault(), _ => null,
        };
        if (operands == null || node.ApplicationTypeArguments.OrDefault() is not { } actual
            || actual.Length != target.Original.Length) return false;
        foreach (var position in target.Plan.AddressOperands)
        {
            if (SignatureValueTypes.Of(target.Signature[position]) is not TypeNode.ByRef { Of: TypeNode.Tv { Scope: "method" } formal }
                || (uint)formal.I >= (uint)actual.Length) continue;
            var source = target.Representations is { } frame ? frame.SourcePosition(frame.PhysicalSlot(formal.I).SourceIndex) : formal.I;
            if (references.UnsignedView(actual[source]) != null) return true;
            var operand = operands[position];
            var location = operand is BirByRefOf address ? address.Inner.OrDefault() : operand;
            if (location is BirArrayGet read && read.Elem.OrDefault() is { } pointee
                && !TypeNodeDataEquality.Equal(pointee, actual[formal.I])) return true;
        }
        return false;
    }
}
