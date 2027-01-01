using System.Security.Cryptography;
using System.Text;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationSignatureIdentity
{
    internal static void BindSelectedOverridesSource(IReadOnlyList<BirFileDeclaration> roots,
        SignatureAllocationPlan plan, ReferenceMetadataIndex refs, ValueTypeOracle isValue,
        Action<BirFileDeclaration, IBirTypeDeclaration, IReadOnlyList<BirFunctionDeclaration>> publishMethods,
        Action<BirMethodImpl> admitDescriptor, Action<BirMethodImpl> retireDescriptor,
        IReadOnlyDictionary<string, string> displacedNames = null, IReadOnlyDictionary<string, string> physicalNames = null)
    {
        ArgumentNullException.ThrowIfNull(publishMethods);
        ArgumentNullException.ThrowIfNull(admitDescriptor);
        ArgumentNullException.ThrowIfNull(retireDescriptor);
        var definitions = SupertypeGraph.CollectSource(roots);
        // Same current last-wins physical hierarchy as Collect; no original
        // source-eligibility catalog is expanded by this pass-local view.
        var owners = new Dictionary<string, (BirFileDeclaration File, IBirTypeDeclaration Type)>(StringComparer.Ordinal);
        foreach (var file in roots)
            foreach (var type in file.Types.OrEmpty())
                if (type.Name.HasValue) owners[type.Name.Value] = (file, type);
        var declarations = owners.Values.SelectMany(owner => owner.Type.Methods.OrEmpty()
                .Where(method => method.DeclarationId.HasValue).Select(method => (Owner: owner.Type, Method: method)))
            .ToDictionary(item => item.Method.DeclarationId.Value, StringComparer.Ordinal);

        void BindSlot(BirFileDeclaration file, IBirTypeDeclaration owner, BirFunctionDeclaration method,
            BirMethodImpl descriptor, bool isInterface, string slotKey, Func<BirTypeParameter[]> slotFrame = null)
        {
            // An interface reabstracting a slot declares an abstract MethodDef,
            // not a MethodImpl body. Concrete default implementations use a
            // private-final bridge; the authored DIM stays overridable.
            var interfaceBody = owner.Kind.OrDefault() == "interface";
            if (interfaceBody && method.Abstract.OrDefault()) return;
            // A conversion bridge may already own this exact constructed
            // MethodImpl. Propagate the selected signature to its entry,
            // keeping its existing forwarding body and value conversions.
            foreach (var body in owner.Methods.OrEmpty())
            {
                if (!body.PhysicalSlotBridge.OrDefault() || ReferenceEquals(body, method)) continue;
                var slots = isInterface ? body.ClrInterfaceImpls : body.ClrBaseImpls;
                foreach (var edge in slots.OrEmpty())
                {
                    if (!ClrMemberResolution.SameSelectedMethodImplDeclaration(edge, descriptor, refs,
                            id => declarations.TryGetValue(id, out var row) ? row.Method.LocalMethodDefinition : null)
                        || !BirTypeLowering.SamePhysicalSlotType(edge.Owner.Value, descriptor.Owner.Value,
                            new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue), returnPosition: false,
                            compareSlotOwners: true)) continue;
                    edge.Member = descriptor.Member;
                    return;
                }
            }
            var descriptors = isInterface ? method.ClrInterfaceImpls.OrEmpty() : method.ClrBaseImpls.OrEmpty();
            // Retarget only this selected relation, regardless of its old
            // signature: a body cannot retain the obsolete plain-slot mapping.
            var removed = descriptors.Where(value => TypeNodeDataEquality.Equal(value.Owner.OrDefault(), descriptor.Owner.OrDefault())
                && ClrMemberResolution.SameSelectedMethodImplDeclaration(value, descriptor, refs,
                    id => declarations.TryGetValue(id, out var selected) ? selected.Method.LocalMethodDefinition : null)).ToArray();
            foreach (var actual in removed) retireDescriptor(actual);
            descriptors = descriptors.Where(value => !removed.Any(actual => ReferenceEquals(actual, value))).ToArray();
            if (isInterface) method.ClrInterfaceImpls = descriptors;
            else method.ClrBaseImpls = descriptors;
            var attachedTo = method;
            var targetParameters = descriptor.Params.Value;
            // A class override permits a covariant result. An interface
            // MethodImpl needs the exact return slot as well as its parameters,
            // including when a new CLR entry displaced an inherited body.
            string Signature(TypeNode type) => DeclarationIdentityBinding.PhysicalTypeSignature(type, refs);
            if (interfaceBody && !method.ClrInterfaceSlotBridge.OrDefault()
                || isInterface && Signature(descriptor.Ret.Value) != Signature(method.Ret.Value)
                || !targetParameters.Select(Signature).SequenceEqual(
                    method.Params.Value.Select(parameter => Signature(parameter.Type.Value))))
            {
                var bridgeName = descriptor.Member.Value + "$signature$" + Convert.ToHexString(SHA256.HashData(
                    Encoding.UTF8.GetBytes(method.DeclarationId.OrDefault() + "|" + slotKey)));
                var bridge = KotlinOverrideSlotBridge.BuildSignatureBridgeSource(owner, method, targetParameters,
                    descriptor.Ret.Value, bridgeName, isValue, refs);
                // A forwarding MethodDef implements the selected slot, including
                // constraints on physical storage parameters not visible in Kotlin.
                if (slotFrame?.Invoke() is { Length: > 0 } frame)
                {
                    var args = ((TypeNode.Fqn)descriptor.Owner.Value).Args ?? [];
                    bridge.TypeParams = frame.Select(row => {
                        var copy = (BirTypeParameter)row.DeepClone();
                        copy.RewriteOwnTypeFieldsInPlace((_, _, t) => SupertypeGraph.SubstOwnerTvs(t, args));
                        return copy;
                    }).ToArray();
                }
                owner.Methods = owner.Methods.OrEmpty().Append(bridge).ToArray();
                publishMethods(file, owner, new[] { bridge });
                attachedTo = bridge;
                descriptors = Array.Empty<BirMethodImpl>();
            }
            var attached = (BirMethodImpl)descriptor.DeepClone();
            if (isInterface) attachedTo.ClrInterfaceImpls = descriptors.Append(attached).ToArray();
            else attachedTo.ClrBaseImpls = descriptors.Append(attached).ToArray();
            admitDescriptor(attached);
            method.Virtual = true;
        }
        foreach (var (file, owner) in owners.Values)
            foreach (var method in owner.Methods.OrEmpty().ToArray())
            {
                bool Renamed(BirFunctionDeclaration m) => m.DeclarationId.OrDefault() is {} identity
                    && displacedNames?.ContainsKey(identity) == true;
                foreach (var id in method.SignatureOverrideDeclarations.OrEmpty())
                {
                    if (id == null) continue;
                    string selectedOwnerName, name;
                    ReferencedDeclarationSlot referenced = null;
                    int arity;
                    bool selectedInterface;
                    TypeNode[] openParameters;
                    TypeNode openReturn;
                    var referencedAllocation = false;
                    if (declarations.TryGetValue(id, out var selected))
                    {
                        selectedOwnerName = selected.Owner.Name.Value;
                        selectedInterface = selected.Owner.Kind.OrDefault() == "interface";
                        name = physicalNames?.GetValueOrDefault(id) ?? selected.Method.Name.OrDefault();
                        arity = selected.Method.TypeParams.OrEmpty().Length;
                        openParameters = selected.Method.Params.Value.Select(parameter => parameter.Type.OrDefault()).ToArray();
                        openReturn = selected.Method.Ret.OrDefault();
                    }
                    // The source identity may designate a nonvirtual forwarding entry.
                    // A nonvirtual or final facade is not the overridable MethodDef.
                    else if (TryPublishedOverride(refs, id, out referenced))
                    {
                        selectedOwnerName = referenced.Owner; selectedInterface = referenced.IsInterface;
                        name = referenced.Name; arity = referenced.Arity; openParameters = referenced.Parameters;
                        openReturn = referenced.Return; referencedAllocation = referenced.SignatureAllocated;
                    }
                    else continue;
                    var bodyAllocated = method.DeclarationId.OrDefault() is string implementationId
                        && plan.Parameters.ContainsKey(implementationId);
                    if (!bodyAllocated && !plan.Parameters.ContainsKey(id) && !referencedAllocation)
                    {
                        // A published Kotlin slot can
                        // have a different spelling even when neither local declaration was moved.
                        if (referenced != null)
                        {
                            if ((!Renamed(method) && !referenced.HasPublishedKotlinName)
                                || (method.DeclarationId.OrDefault() is {} bodyId
                                    ? physicalNames?.GetValueOrDefault(bodyId) ?? method.Name.OrDefault()
                                    : method.Name.OrDefault()) == name) continue;
                        }
                        else if (!Renamed(method) && !Renamed(selected.Method)) continue;
                        // A return/parameter adaptation may already own this relation on a
                        // different body. Only its MethodDef spelling changed: retain the
                        // bridge, its operand and its conversion instead of wiring the source
                        // method directly to a slot with a different return signature.
                        var existing = owner.Methods.OrEmpty().SelectMany(m => selectedInterface
                                ? m.ClrInterfaceImpls.OrEmpty() : m.ClrBaseImpls.OrEmpty())
                            .Where(edge => edge.LocalOverrideTarget == id).ToArray();
                        if (existing.Length != 0)
                        {
                            foreach (var edge in existing) edge.Member = name;
                            continue;
                        }
                    }
                    var selectedMethod = referenced?.RequireReference();
                    foreach (var selectedOwner in SupertypeGraph.SelectedOverrideOwners(definitions[owner.Name.Value], definitions, refs,
                        method.ConstructedOverrideOwners, id, selectedOwnerName, selectedMethod))
                    {
                        var arguments = selectedOwner.Args ?? Array.Empty<TypeNode>();
                        var bodySource = KotlinOverrideSlotBridge.SourceDeclarationId(method.DeclarationId.OrDefault());
                        // A forwarding body already performs the required conversion for
                        // this implementation of this exact constructed MethodDef.
                        if (selectedMethod != null && bodySource != null && owner.Methods.OrEmpty()
                            .Where(body => ReferenceEquals(body, method)
                                || body.OverrideAdapterGroup is KotlinOverrideSlotBridge.OverrideAdapterOrigin origin
                                    && origin.SourceDeclaration == bodySource)
                            .SelectMany(body => (selectedInterface ? body.ClrInterfaceImpls : body.ClrBaseImpls).OrEmpty())
                            .Any(slot => Equals(slot.SelectedReferenceMethod, selectedMethod)
                                && slot.Owner.OrDefault() is { } application
                                && BirTypeLowering.SamePhysicalSlotType(application, selectedOwner,
                                    new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValue), returnPosition: false)))
                            continue;
                        BindSlot(file, owner, method, new BirMethodImpl {
                            LocalOverrideTarget = selected.Method == null ? null : id,
                            SelectedReferenceMethod = selectedMethod,
                            Owner = BirGraphValue.CopyType(selectedOwner), Member = name, Arity = arity,
                            Params = openParameters.Select(type => SupertypeGraph.SubstOwnerTvs(type, arguments)).ToArray(),
                            Ret = SupertypeGraph.SubstOwnerTvs(openReturn, arguments),
                        }, selectedInterface, id, () => selected.Method != null ? selected.Method.TypeParams.OrEmpty()
                            : refs.PhysicalMethodTypeParametersInPhysicalFrame(id));
                    }
                }
                if (method.DeclarationId.OrDefault() is string sourceId && (plan.Parameters.ContainsKey(sourceId) || Renamed(method))
                    && PhysicalSlots.TryGetValue(sourceId, out var selectedPhysicalSlots))
                    foreach (var slot in selectedPhysicalSlots)
                        BindSlot(file, owner, method, slot.Descriptor, slot.IsInterface, DescriptorKey(slot.Descriptor));
                if (DeclarationIdentityBinding.IsInheritedAwaitProjection(method.DeclarationId.OrDefault()) && Renamed(method))
                {
                    var sourceSlots = method.SignatureOverrideDeclarations.OrEmpty().ToHashSet(StringComparer.Ordinal);
                    foreach (var (id, applied) in method.ConstructedOverrideOwners ?? [])
                    {
                        var arguments = applied.Args ?? [];
                        BirMethodImpl descriptor;
                        if (applied.DeclarationAssembly == null)
                        {
                            if (sourceSlots.Contains(id)) continue; // ordinary local declarations were bound above
                            if (!owners.TryGetValue(applied.Name, out var view)) continue;
                            var published = view.Type.Methods.OrEmpty().SingleOrDefault(candidate =>
                                candidate.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault() == id);
                            if (published == null) continue; // the inherited view does not declare a CLR slot
                            descriptor = new BirMethodImpl {
                                LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(published),
                                Owner = applied, Member = published.Name, Arity = published.TypeParams.OrEmpty().Length,
                                Params = published.Params.Value.Select(FunctionSignatureIdentity.SignatureType)
                                    .Select(type => SupertypeGraph.SubstOwnerTvs(type, arguments)).ToArray(),
                                Ret = SupertypeGraph.SubstOwnerTvs(published.Ret.Value, arguments),
                            };
                        }
                        else
                        {
                            // An imported view can carry its published CLR ID directly,
                            // rather than the lineage used for a view in this module.
                            if (!refs.HasPublishedMethodDefinition(applied, id)) continue;
                            var published = refs.ReadPublishedMethodDefinition(applied, id);
                            var signature = refs.LinkMethodSignature(published, required: true);
                            descriptor = new BirMethodImpl {
                                SelectedReferenceMethod = published,
                                Owner = applied, Member = published.Name, Arity = published.GetGenericArguments().Length,
                                Params = signature.Parameters.Select(type => SupertypeGraph.SubstOwnerTvs(type, arguments)).ToArray(),
                                Ret = SupertypeGraph.SubstOwnerTvs(signature.Return, arguments),
                            };
                        }
                        BindSlot(file, owner, method, descriptor, isInterface: true, id);
                    }
                }
                if (method.TypeParams.OrEmpty().Length > 0 && method.SignatureOverrideDeclarations.HasValue)
                    method.SelectedGenericOverrides = method.SignatureOverrideDeclarations.Value;
                method.SignatureOverrideDeclarations = default;
            }
    }

    // Preserve the old compact metadata-leaf hash input without constructing a
    // DOM expression/declaration or admitting the prototype into the program.
    static string DescriptorKey(BirMethodImpl descriptor) => Encoding.UTF8.GetString(
        BirCarrier.WriteJsonBody(descriptor, (writer, value) => value.WriteJson(writer)));
}
