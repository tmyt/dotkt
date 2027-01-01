using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ProjectedCallableEntries
{
    // An interface can be reimplemented without changing any class virtual.
    // Bind the two halves of the selected MethodImpl together, *after* all
    // inherited bridges and projected storage siblings have been declared.
    // No property of the implementing body identifies the interface slot.
    void PublishInterfaceCustomizations(BirFileDeclaration[] files,
        IReadOnlyDictionary<MethodDefinitionIdentity, CustomizationMethods> methods,
        Func<BirMethodImpl, BirMethodImpl> slotFor, HashSet<string> emittedTypes)
    {
        foreach (var file in files)
        foreach (var owner in file.Types.OrEmpty())
        foreach (var target in owner.Methods.OrEmpty())
        {
            if (target.ClrInterfaceImpls.OrEmpty().Length == 0) continue;
            var edges = target.ClrInterfaceImpls.Value;
            var retained = new List<BirMethodImpl>();
            foreach (var edge in edges)
            {
                BirTypeParameter[] parameters;
                TypeNode.Tv[] material;
                Entry ordinary = null;
                string taskSource = null;
                if (edge.LocalMethodDefinition is { } local && methods.TryGetValue(local, out var pair))
                {
                    parameters = pair.Core.TypeParams.Value;
                    var plan = customizations[local];
                    taskSource = plan.TaskSource;
                    material = plan.Material;
                    if (plan.Ordinary != null) ordinary = emittedEntries[plan.Id];
                }
                else if (edge.SelectedReferenceMethod is { } selected &&
                    ReferenceMetadataReader.ConstraintEntrySource(selected) is { } source &&
                    (references.GeneratedMember(selected, MethodRole.ClrMaterialVirtual)
                        ?? references.GeneratedMember(selected, MethodRole.ClrVirtual)) is { } core)
                {
                    parameters = references.SelectedPhysicalMethodTypeParameters(core);
                    if (references.DeclarationIsSuspend(source)) taskSource = source;
                    var entry = FindReferenced(source);
                    material = MaterialArguments(entry);
                    if (references.GeneratedMember(selected, MethodRole.ClrVirtual) != null) ordinary = entry;
                }
                else { retained.Add(edge); continue; }

                var slot = slotFor(edge);
                var bridge = NewSlotForwarder(owner, target, edge,
                    ReferenceMetadataIndex.CloneReferencedTypeParameters(target.TypeParams.Value), isInterface: true);
                var pass = NewSlotForwarder(owner, target, slot,
                    ReferenceMetadataIndex.CloneReferencedTypeParameters(parameters), isInterface: true);
                if (taskSource != null)
                    PublishColdInterface(file, owner, taskSource, edge, slot, bridge, pass, target, material, emittedTypes);
                if (referenceBuild)
                {
                    pass.Body = RefBodySquash.LinkedThrowStubBody(references);
                    bridge.Body = RefBodySquash.LinkedThrowStubBody(references);
                    continue;
                }
                if (ordinary != null)
                {
                    pass.Body = ClrGenericScalarFacades.ForwardOrdinarySlot(file, owner, pass, target,
                        OrdinaryProjectedArguments(ordinary), references, dispatch: true);
                    bridge.Body = ClrGenericScalarFacades.ProjectedDispatch(file, owner, bridge, pass, target,
                        OrdinaryDispatchArguments(ordinary, slot.Params.Value, slot.Ret.Value), slot, emittedTypes, references, delegates);
                    continue;
                }
                // The callback closes over all proofs in this interface frame.
                // Its target is the selected implementation, including a class
                // override or an existing frame-adjusting bridge.
                TypeNode Close(TypeNode type) => CapturedGenericInvocation.Map(type,
                    row => row.Scope == "method" ? material[row.I] : row);
                var adapter = new BirFunctionDeclaration {
                    Name = bridge.Name.Value + "$invoke",
                    Ret = Close(slot.Ret.Value), TypeParams = ReferenceMetadataIndex.CloneReferencedTypeParameters(target.TypeParams.Value),
                    Params = pass.Params.Value[..^1].Select(p => new BirParameter {
                        Name = p.Name, Binding = new BirLocalBinding(), Type = Close(p.Type.Value) }).ToArray(),
                    Vis = "private", Generated = true, Static = false, Virtual = false, Abstract = false,
                };
                owner.Methods = owner.Methods.Value.Append(adapter).ToArray();
                WriteCustomizationBodies(owner, bridge, pass, adapter, target, material, emittedTypes, slot, taskSource);
            }
            if (retained.Count != edges.Length)
                target.ClrInterfaceImpls = retained.Count == 0 ? default : OptionalField<BirMethodImpl[]>.Of(retained.ToArray());
        }
    }
    // A physical MemberRef no longer carries its MethodDef token. Keep the
    // selected definition until the projected interface forwards are wired.
    readonly Dictionary<BirCallInstance, System.Reflection.MethodInfo> importedCompletions =
        new(ReferenceEqualityComparer.Instance);

    // An explicit CLR reimplementation changes the interface dispatch only.
    // The selected Kotlin class body keeps its original continuation path.
    void PublishColdInterface(BirFileDeclaration file, IBirTypeDeclaration owner, string source,
        BirMethodImpl edge, BirMethodImpl slot, BirFunctionDeclaration hot, BirFunctionDeclaration pass,
        BirFunctionDeclaration target, TypeNode[] material, HashSet<string> localTypes)
    {
        var local = edge.LocalMethodDefinition == null ? null : localSlots[source + "|cold"].Projected.Method.LocalMethodDefinition;
        var imported = local == null ? references.GeneratedMember(
            references.ReferenceColdEntry(references.SelectedSuspendEntry(edge.Owner.Value, source)), MethodRole.ConstraintEntry)
                ?? throw new InvalidOperationException($"Missing projected continuation for selected suspend declaration '{source}'")
            : null;
        var expectedOwner = ClrMemberResolution.MethodImplComparisonType(edge.Owner.Value, references);
        bool Selected(BirMethodImpl row) =>
            (imported == null ? row.LocalMethodDefinition == local : row.SelectedReferenceMethod == imported)
            && ClrMemberResolution.MethodImplComparisonType(row.Owner.Value, references) == expectedOwner;
        var (cold, implementation) = owner.Methods.Value.SelectMany(m => m.ClrInterfaceImpls.OrEmpty()
            .Where(Selected).Select(r => (m, r))).Single();
        cold.ClrInterfaceImpls = cold.ClrInterfaceImpls.Value.Where(r => r != implementation).ToArray();
        var bridge = NewSlotForwarder(owner, cold, implementation,
            ReferenceMetadataIndex.CloneReferencedTypeParameters(cold.TypeParams.Value), isInterface: true);
        if (referenceBuild)
        {
            bridge.Body = RefBodySquash.LinkedThrowStubBody(references);
            return;
        }
        var self = OpenOwner(owner);
        var variables = bridge.TypeParams.Value.Select((_, i) => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
        BirCallInstance Invoke(BirFunctionDeclaration method, IBirExpression[] args) =>
            ClrMemberResolution.SelectedPhysicalInstanceCall(self, method, new BirThis(), args,
                method.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(), method.Ret)
            with { TypeArgs = variables, CalleeRet = method.Ret, ClrOwnerResolved = true, Virtual = method.Virtual.OrDefault() && !method.ClrFinal.OrDefault() };
        // A Task view may already dispatch to this interface's cold slot.
        // Its implementation callback must call the class body instead of
        // entering the same interface dispatch a second time.
        if (CompletionInvocation(target.Body.OrEmpty()) is { } completion
            && (local != null ? completion.LocalMethodDefinition == local
                : importedCompletions.GetValueOrDefault(completion) == imported)
            && ClrMemberResolution.MethodImplComparisonType(completion.OwnerType.Value, references) == expectedOwner)
        {
            var selectedCall = Invoke(cold, completion.Args.Value);
            completion.Target = selectedCall.Target;
            completion.Method = selectedCall.Method;
            completion.Virtual = selectedCall.Virtual;
            completion.LocalMethodDefinition = selectedCall.LocalMethodDefinition;
            completion.CalleeParams = selectedCall.CalleeParams;
            completion.CalleeRet = selectedCall.CalleeRet;
            completion.Sig = selectedCall.Sig;
            importedCompletions.Remove(completion);
            completion.MemberRef = default;
            completion.SelectedGenericCallable = null;
        }
        var check = new BirCallInstance {
            Recv = new BirThis(), Virtual = true, ClrOwnerResolved = true,
            Target = BirInstanceTarget.Lowered((TypeNode.Fqn)slot.Owner.Value),
            LocalMethodDefinition = slot.LocalMethodDefinition,
            MemberRef = RuntimeMethodDefinitions.SelectedInterfaceDelegateTarget(slot, localTypes, references),
            Method = slot.Member, Sig = slot.Params, TypeArgs = material, CalleeRet = slot.Ret, Ret = slot.Ret,
        };
        var same = ClrGenericScalarFacades.SameImplementation(file, owner, check, pass, localTypes, references, delegates);
        var args = ForwardArguments(bridge);
        bridge.Body = new IBirStatement[] {
            new BirIf { Branches = new[] { new BirBranch { Cond = OptionalField<IBirExpression>.Of(same),
                Body = new IBirStatement[] { new BirReturn { Value = Invoke(cold, args) } } } } },
            AwaitCompletion(source, Invoke(hot, args[..^1]), args[^1]),
        };
    }
}
