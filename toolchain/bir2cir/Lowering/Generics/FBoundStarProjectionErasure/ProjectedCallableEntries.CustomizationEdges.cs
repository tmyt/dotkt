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
                if (edge.LocalMethodDefinition is { } local && methods.TryGetValue(local, out var pair))
                {
                    parameters = pair.Core.TypeParams.Value;
                    var plan = customizations[local];
                    material = plan.Material;
                    if (plan.Ordinary != null) ordinary = emittedEntries[plan.Id];
                }
                else if (edge.SelectedReferenceMethod is { } selected &&
                    ReferenceMetadataReader.ConstraintEntrySource(selected) is { } source &&
                    (references.GeneratedMember(selected, MethodRole.ClrMaterialVirtual)
                        ?? references.GeneratedMember(selected, MethodRole.ClrVirtual)) is { } core)
                {
                    parameters = references.SelectedPhysicalMethodTypeParameters(core);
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
                if (referenceBuild)
                {
                    pass.Body = RefBodySquash.LinkedThrowStubBody(references);
                    bridge.Body = RefBodySquash.LinkedThrowStubBody(references);
                    continue;
                }
                if (ordinary != null)
                {
                    var frame = ordinary.Representations;
                    var projected = Enumerable.Range(0, ordinary.Plan.PrimaryArity).Concat(ordinary.Plan.NativeIndices)
                        .Select(i => (TypeNode)new TypeNode.Tv("method", frame.PhysicalSlot(i).SourceIndex)).ToArray();
                    pass.Body = ForwardBody(owner, pass, target, projected);
                    var nominal = Enumerable.Range(0, frame.SourceArity)
                        .Select(i => (TypeNode)new TypeNode.Tv("method", frame.SourcePosition(i))).ToArray();
                    bridge.Body = ClrGenericScalarFacades.ProjectedDispatch(file, owner, bridge, pass, target,
                        nominal, slot, emittedTypes, references, delegates);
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
                WriteCustomizationBodies(owner, bridge, pass, adapter, target, material, emittedTypes, slot);
            }
            if (retained.Count != edges.Length)
                target.ClrInterfaceImpls = retained.Count == 0 ? default : OptionalField<BirMethodImpl[]>.Of(retained.ToArray());
        }
    }
}
