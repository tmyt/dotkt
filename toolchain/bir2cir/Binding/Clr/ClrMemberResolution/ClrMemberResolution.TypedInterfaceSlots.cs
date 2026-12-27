using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;

static partial class ClrMemberResolution
{
    /// <summary>The exact external operands of the resolved interface MethodImpl tables.</summary>
    /// <remarks>
    /// Exact name/signature implementations bind under ordinary CLR rules. Each explicit obligation already names
    /// its body and selected declaration in clrInterfaceImpls. Freeze the selected external MethodRef on that same
    /// directive so ilemit never has to join a table of slots back to implementing bodies.
    /// </remarks>
    // Final physical declarations are indexed module-wide before any owner is stamped.
    // This inventory retains the actual mutable MethodDefs, not reconstructed source declarations.
    public static void ResolveInterfaceSlots(HashSet<string> bindingLocalTypes, IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs, bool metadataBuild = false)
    {
        refs = refs ?? throw new ArgumentNullException(nameof(refs));
        var definitions = new Dictionary<(string Name, int Arity), IBirTypeDeclaration>();
        foreach (var root in roots)
            foreach (var type in root.Types.OrEmpty())
                if (type.Name.HasValue) definitions[(type.Name.Value, TypeParameterFrame.Count(type))] = type;
        var names = definitions.Keys.Select(key => key.Name).ToHashSet(StringComparer.Ordinal);
        if (bindingLocalTypes != null) names.UnionWith(bindingLocalTypes);
        foreach (var root in roots)
        {
            var bridges = new List<IBirTypeDeclaration>();
            TypeNode MakeInheritedEdge(IBirTypeDeclaration owner, TypeNode[] faces)
            {
                // The implementing class can name protected types through its base.
                // Its private nested helper must have that same family access.
                var stem = owner.Name.Value + ".$inheritedSlots";
                var name = stem;
                var arity = TypeParameterFrame.Count(owner);
                for (var i = 1; !names.Add(name) || refs.ReferenceNameOccupied(name, arity); i++) name = stem + i;
                static BirTypeParameter[] Invariant(BirTypeParameter[] frame) => frame
                    .Select(p => (BirTypeParameter)p.DeepClone() with { Variance = default }).ToArray();
                var bridge = new BirInterfaceDefinition { Name = name, Kind = "interface", Vis = "private", Generated = true,
                    NestedIn = owner.Name, Interfaces = faces, CapturedTypeParams = Invariant(TypeParameterFrame.Declarations(owner).ToArray()) };
                definitions.Add((name, arity), bridge);
                bindingLocalTypes?.Add(name);
                bridges.Add(bridge);
                return new TypeNode.Fqn(name, arity == 0 ? null : Enumerable.Range(0, arity).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray());
            }
            root.Visit(node => {
                if (node is IBirTypeDeclaration type && type.Name.HasValue)
                {
                    StampInterfaceSlots(bindingLocalTypes, type, definitions, refs, metadataBuild, MakeInheritedEdge);
                    foreach (var descriptor in type.Methods.OrEmpty().SelectMany(method => method.ClrBaseImpls.OrEmpty()))
                    {
                        if (descriptor.MemberRef.HasValue) continue;
                        if (descriptor.Owner.OrDefault() is not TypeNode.Fqn { DeclarationAssembly: null } owner
                            || !definitions.TryGetValue((owner.Name, owner.Args?.Length ?? 0), out var target))
                            throw new InvalidOperationException($"bir2cir: base MethodImpl on '{type.Name.Value}' has no selected owner");
                        BindLocalMethodImpl(owner, target, descriptor, isInterface: false);
                    }
                }
            });
            if (bridges.Count != 0) root.Types = root.Types.Value.Concat(bridges).ToArray();
        }
        if (!metadataBuild) CompleteNativeResultSlots(definitions, names, refs);
    }

    sealed record InterfaceCandidate(MethodInfo Method, MemberRefNode Reference,
        TypeNode[] DeclaringArguments, TypeNode[] Parameters, TypeNode Return,
        ReferenceMetadataIndex.MetadataInterfaceOwner SelectionOwner);

    static List<InterfaceCandidate> ConstructedInterfaceWinners(List<InterfaceCandidate> candidates,
        ReferenceMetadataIndex refs)
    {
        if (candidates.Count < 2) return candidates;
        // Hiding belongs to the constructed inheritance edge: a declaration on
        // ISlot<int> does not hide the same MethodDef reached on ISlot<string>.
        var hidden = refs.MetadataInterfaceAncestors(
            candidates.Select(c => c.SelectionOwner).Distinct()).ToHashSet();
        return candidates.Where(c => !hidden.Contains(c.SelectionOwner))
            .DistinctBy(c => (c.Method.Module, c.Method.MetadataToken, c.SelectionOwner)).ToList();
    }

    // A local declaration at another arity can hide the reference spelling,
    // but not the runtime interface that owns a resolved MethodImpl.
    static Type ExternalSlotOwner(TypeNode.Fqn face, ReferenceMetadataIndex refs) =>
        face.DeclarationAssembly is { } scope ? refs.ResolvePhysicalMemberOwner(face, scope)
            : ResolveOwnerType(face, refs);

    internal static MemberRefNode NativeInterfaceDeclarationReference(ReferenceMetadataIndex refs,
        IReadOnlySet<string> localTypes, MethodInfo selected, TypeNode.Fqn owner, bool metadataBuild)
    {
        // The source slot resolver already stamps the application of the
        // *declaring* interface, not the derived interface used to reach it.
        var definition = selected.DeclaringType;
        if (owner.DeclarationAssembly != null && !refs.ScopeDenotes(owner, definition))
            throw new InvalidOperationException($"bir2cir: selected MethodImpl declaration does not belong to '{owner.Name}'");
        return metadataBuild ? ClrMemberReferences.MetadataDeclaration(refs, selected, owner)
            : ClrMemberReferences.MethodOnPhysicalOwner(refs, localTypes, selected, definition, owner.Args ?? []);
    }

    static void StampInterfaceSlots(IReadOnlySet<string> bindingLocalTypes, IBirTypeDeclaration type,
        IReadOnlyDictionary<(string Name, int Arity), IBirTypeDeclaration> definitions, ReferenceMetadataIndex refs, bool metadataBuild,
        Func<IBirTypeDeclaration, TypeNode[], TypeNode> makeInheritedEdge)
    {
        if (!type.Methods.HasValue) return;
        var methods = type.Methods.Value;
        var descriptors = methods.SelectMany(method => method.ClrInterfaceImpls.OrEmpty())
            .Where(descriptor => !descriptor.MemberRef.HasValue && descriptor.Owner.OrDefault() is TypeNode.Fqn)
            .Select(descriptor => (Owner: (TypeNode.Fqn)descriptor.Owner.Value, Descriptor: descriptor)).ToArray();
        if (descriptors.Length == 0) return;
        var owners = new List<(TypeNode.Fqn Spec, Type External, ReferenceMetadataIndex.MetadataInterfaceOwner Selected)>();
        var slotComparer = new InterfaceSlotTypeComparer(refs);
        foreach (var group in descriptors.GroupBy(entry => (Owner: SupertypeGraph.TypeKey(entry.Owner),
            Selected: entry.Descriptor.SelectedReferenceMethod != null)))
        {
            var iface = group.First().Owner;
            // An application's canonical runtime template is not an emitted local
            // declaration when the reference set owns its actual CLR identity.
            if (!group.Key.Selected && iface.DeclarationAssembly == null
                && definitions.TryGetValue((iface.Name, iface.Args?.Length ?? 0), out var local)
                && (!local.Generated.OrDefault() || !ManagedReferenceCatalog.IsCanonicalRuntimeSyntheticType(iface.Name)
                    || refs.SelectSharedRuntimeType(iface.Name) == null))
            {
                foreach (var entry in group)
                    BindLocalMethodImpl(iface, local, entry.Descriptor, isInterface: true);
                owners.Add((iface, null, null));
                continue;
            }
            foreach (var entry in group)
            {
                var descriptor = entry.Descriptor;
                var (member, arity, parameters, result) = ReadInterfaceDescriptor(iface, descriptor, local: false);
                var selected = descriptor.SelectedReferenceMethod ?? throw new InvalidOperationException(
                    $"bir2cir: interface MethodImpl '{type.Name.OrDefault()} -> {iface.Name}.{member}' has no selected MethodDef");
                var reference = NativeInterfaceDeclarationReference(refs, bindingLocalTypes, selected, iface, metadataBuild);
                var signatureMethod = metadataBuild ? selected : refs.EmittedMethodOf(selected);
                if (reference.DeclaringType is not TypeNode.Fqn declaringOwner)
                    throw new InvalidOperationException($"bir2cir: interface MethodImpl '{iface.Name}.{member}`{arity}' resolved without a declaring type");
                var frame = declaringOwner.Args ?? [];
                TypeNode Applied(TypeNode slot) => SupertypeGraph.SubstOwnerTvs(slot, frame);
                if (reference.GenericArity != arity
                    || !reference.ParameterTypes.Select(Applied).SequenceEqual(parameters, slotComparer)
                    || !slotComparer.Equals(Applied(reference.ReturnType), result)
                    || descriptor.TypeParams.HasValue && KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(
                        descriptor.TypeParams.Value, [], refs.WitnessConstraintKey)
                    != KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(
                        signatureMethod.GetGenericArguments().Select(refs.SelectedNativeTypeParameter).ToArray(), frame, refs.WitnessConstraintKey))
                    throw new InvalidOperationException($"bir2cir: interface MethodImpl '{type.Name.OrDefault()} -> {iface.Name}.{member}' disagrees with its selected MethodDef signature");
                descriptor.Member = reference.Name;
                var assembly = reference.Assembly;
                if (string.IsNullOrEmpty(assembly))
                    throw new InvalidOperationException($"bir2cir: external interface '{declaringOwner.Name}' has no assembly identity");
                // Direct and inherited views of one TypeSpec emit the same linked owner, including the
                // scopes of its generic arguments. Keep the exact MethodDef attached to this directive.
                declaringOwner = (TypeNode.Fqn)PhysicalSlotIdentityKey(declaringOwner with { Assembly = assembly }, refs,
                    preserveUnresolvedName: true, linkScopes: true);
                var slotArgs = declaringOwner.Args ?? Array.Empty<TypeNode>();
                TypeNode Close(TypeNode slot) => BirGraphValue.CopyType(SupertypeGraph.SubstOwnerTvs(slot, slotArgs));
                descriptor.Params = reference.ParameterTypes.Select(Close).ToArray();
                descriptor.Ret = Close(reference.ReturnType);
                descriptor.Owner = BirGraphValue.CopyType(declaringOwner);
                descriptor.MemberRef = BirMemberReference.FromPhysical(reference with {
                    DeclaringType = declaringOwner with { Assembly = null },
                });
                owners.Add((declaringOwner, selected.DeclaringType, refs.MetadataInterfaceRoot(selected.DeclaringType, iface.Args ?? [])));
            }
        }
        // Normalize to exact declarations before deduplication: mixed Kotlin/CLR
        // spellings such as int/System.Int32 must not be guessed equivalent early.
        DeduplicateResolvedInterfaceDescriptors(methods);
        DeclareReimplementedInterfaces(type, owners, definitions, refs, makeInheritedEdge);
    }

    // Preserve the old physical comparison policy AND the defining identity of
    // every nominal leaf. Equal public spellings alone cannot prove coverage.
    sealed class InterfaceCoverageKey(Type definition, TypeNode signature, IReadOnlyList<NativeSignatureReader.NominalOrigin> leaves)
        : IEquatable<InterfaceCoverageKey>
    {
        readonly Type Definition = definition;
        readonly TypeNode Signature = signature;
        readonly IReadOnlyList<NativeSignatureReader.NominalOrigin> Leaves = leaves;
        public bool Equals(InterfaceCoverageKey other) => other != null && Definition == other.Definition
            && Signature == other.Signature && Leaves.SequenceEqual(other.Leaves);
        public override bool Equals(object other) => other is InterfaceCoverageKey value && Equals(value);
        public override int GetHashCode()
        {
            var hash = new HashCode(); hash.Add(Definition); hash.Add(Signature);
            foreach (var leaf in Leaves) hash.Add(leaf);
            return hash.ToHashCode();
        }
    }

    // A MethodImpl identifies an exact constructed interface slot. The CLI requires its
    // declaring interface to be implemented here, not solely through the base class.
    // A selected signature identity names each nominal leaf by spelling and records the definition that selected it
    // in pre-order. Restore that scope on the leaf so comparison never re-resolves a referenced spelling.
    static TypeNode ScopedIdentity(NativeSignatureReader.ScopedType selected, ReferenceMetadataIndex refs)
    {
        var origins = selected.Origins;
        var next = 0;
        TypeNode Visit(TypeNode type) => type switch {
            TypeNode.Fqn named => Leaf(named),
            TypeNode.Array array => array with { Elem = Visit(array.Elem) },
            TypeNode.ByRef reference => reference with { Of = Visit(reference.Of) },
            TypeNode.Ptr pointer => pointer with { Of = Visit(pointer.Of) },
            TypeNode.Nullable nullable => nullable with { Of = Visit(nullable.Of) },
            TypeNode.Oblivious oblivious => oblivious with { Of = Visit(oblivious.Of) },
            TypeNode.Projection projection => projection with { Of = Visit(projection.Of) },
            TypeNode.Mod modifier => modifier with { M = Visit(modifier.M), Of = Visit(modifier.Of) },
            TypeNode.FnPtr pointer => pointer with { Ret = Visit(pointer.Ret), Params = pointer.Params.Select(Visit).ToArray() },
            TypeNode.Fn function => function with { Ret = Visit(function.Ret), Params = function.Params.Select(Visit).ToArray(),
                Recv = function.Recv == null ? null : Visit(function.Recv), Ctx = function.Ctx?.Select(Visit).ToArray() },
            _ => type,
        };
        TypeNode.Fqn Leaf(TypeNode.Fqn named)
        {
            if (next >= origins.Length) throw new InvalidOperationException($"Selected identity '{named.Name}' has no recorded origin");
            var origin = origins[next++];
            var args = named.Args?.Select(Visit).ToArray();
            var definition = refs.LinkedSlotType(origin.Definition) ?? origin.Definition;
            var scope = definition?.Assembly.GetName().Name
                ?? (origin.UnresolvedScope is { } unresolved && !unresolved.StartsWith("module:", StringComparison.Ordinal)
                    ? new System.Reflection.AssemblyName(unresolved).Name : null);
            return named with {
                Name = definition == null ? named.Name : ClrDeclarationMatching.PhysicalTypeName(definition),
                Args = args,
                Assembly = definition != null && refs.IsCoreSignaturePrimitive(definition) ? null
                    : scope ?? named.Assembly,
            };
        }
        var scoped = Visit(selected.Identity);
        if (next != origins.Length) throw new InvalidOperationException("Selected identity and its origins disagree");
        return scoped;
    }

    static void DeclareReimplementedInterfaces(IBirTypeDeclaration type,
        List<(TypeNode.Fqn Spec, Type External, ReferenceMetadataIndex.MetadataInterfaceOwner Selected)> owners,
        IReadOnlyDictionary<(string Name, int Arity), IBirTypeDeclaration> definitions, ReferenceMetadataIndex refs,
        Func<IBirTypeDeclaration, TypeNode[], TypeNode> makeInheritedEdge)
    {
        var direct = type.Interfaces.OrEmpty();
        // Keep the selected TypeDef across imported edges: a nested arity or the
        // defining assembly can distinguish two otherwise identical owner spellings.
        InterfaceCoverageKey Key(Type external, TypeNode.Fqn spec, ReferenceMetadataIndex.MetadataInterfaceOwner selected = null)
        {
            if (external?.IsConstructedGenericType == true) external = external.GetGenericTypeDefinition();
            selected ??= external == null ? null : refs.MetadataInterfaceRoot(external, spec.Args ?? []);
            // Coverage compares closed caller applications. The selected shape can still be open
            // for emitting a MethodDef signature, even though its correlated identity is closed.
            // Follow the selected metadata graph, but compare the definitions it
            // will actually link against. This applies to both direct and inherited
            // edges without resolving a fresh graph from emitted TypeSpecs.
            return new(refs.LinkedSlotType(external) ?? external,
                PhysicalSlotIdentityKey(selected == null ? spec : ScopedIdentity(selected.Signature, refs), refs,
                    linkedDefinition: true),
                selected == null ? Array.Empty<NativeSignatureReader.NominalOrigin>() : selected.Signature.Origins
                    .Select(origin => origin with { Definition = refs.LinkedSlotType(origin.Definition) ?? origin.Definition }).ToArray());
        }
        var declared = new HashSet<InterfaceCoverageKey>();
        void Include(TypeNode.Fqn face, HashSet<InterfaceCoverageKey> result, Type external = null,
            HashSet<InterfaceCoverageKey> required = null, ReferenceMetadataIndex.MetadataInterfaceOwner selected = null)
        {
            var args = face.Args ?? [];
            if (external == null && face.DeclarationAssembly == null
                && definitions.TryGetValue((face.Name, args.Length), out var local)
                && (!local.Generated.OrDefault() || !ManagedReferenceCatalog.IsCanonicalRuntimeSyntheticType(face.Name)
                    || refs.SelectSharedRuntimeType(face.Name) == null))
            {
                if (!result.Add(Key(null, face))) return;
                foreach (var parent in local.Interfaces.OrEmpty().OfType<TypeNode.Fqn>())
                    Include((TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(parent, args), result);
                if (required != null && !required.IsSubsetOf(result) && local.Base.OrDefault() is TypeNode.Fqn localBase)
                    Include((TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(localBase, args), result, required: required);
                return;
            }
            external ??= ExternalSlotOwner(face, refs);
            if (external == null) return;
            if (external.IsConstructedGenericType) external = external.GetGenericTypeDefinition();
            selected ??= refs.MetadataInterfaceRoot(external, args);
            if (!result.Add(Key(external, face, selected))) return;
            foreach (var edge in refs.MetadataInterfaceOwners(selected))
                result.Add(Key(edge.Definition, edge.Owner, edge));
            if (required != null && !required.IsSubsetOf(result) && refs.MetadataBaseOwner(selected) is { } baseOwner)
                Include(baseOwner.Owner, result, baseOwner.Definition, required, baseOwner);
        }
        foreach (var face in direct.OfType<TypeNode.Fqn>()) Include(face, declared);
        // A required child already covers every ancestor it declares. Compute
        // coverage before adding rows so MethodDef order cannot affect the result.
        var pending = owners.DistinctBy(x => Key(x.External, x.Spec, x.Selected))
            .Where(x => !declared.Contains(Key(x.External, x.Spec, x.Selected))).ToArray();
        foreach (var (face, external, selected) in pending)
        {
            var closure = new HashSet<InterfaceCoverageKey>();
            Include(face, closure, external, selected: selected);
            closure.Remove(Key(external, face, selected));
            declared.UnionWith(closure);
        }
        var missing = pending.Where(x => !declared.Contains(Key(x.External, x.Spec, x.Selected))).ToArray();
        if (missing.Length == 0) return;
        var inherited = new HashSet<InterfaceCoverageKey>();
        if (type.Base.OrDefault() is TypeNode.Fqn baseType)
            Include(baseType, inherited, required: missing.Select(x => Key(x.External, x.Spec, x.Selected)).ToHashSet());
        var added = missing.Where(x => !inherited.Contains(Key(x.External, x.Spec, x.Selected))).Select(x => (TypeNode)x.Spec).ToList();
        var mapped = missing.Where(x => inherited.Contains(Key(x.External, x.Spec, x.Selected))).Select(x => (TypeNode)x.Spec).ToArray();
        // A direct reintroduction lets CLR implicitly rebind sibling slots, even those
        // mapped to private base bodies. A derived face makes the exact MethodImpl legal
        // without asking CLR to rebuild the inherited interface map.
        if (mapped.Length != 0) added.Add(makeInheritedEdge(type, mapped));
        type.Interfaces = direct.Concat(added).ToArray();
    }

    static (string Member, int Arity, TypeNode[] Parameters, TypeNode Return) ReadInterfaceDescriptor(
        TypeNode.Fqn iface, BirMethodImpl descriptor, bool local)
    {
        var prefix = local ? "local " : "";
        if (!descriptor.Member.HasValue || !descriptor.Arity.HasValue || !descriptor.Params.HasValue || !descriptor.Ret.HasValue)
            throw new InvalidOperationException($"bir2cir: malformed {prefix}interface MethodImpl descriptor on '{iface.Name}'");
        if (descriptor.Params.Value.Any(parameter => parameter == null))
            throw new InvalidOperationException($"bir2cir: {prefix}interface MethodImpl '{iface.Name}.{descriptor.Member.Value}' has an unreadable parameter type");
        return (descriptor.Member.Value, descriptor.Arity.Value, descriptor.Params.Value, descriptor.Ret.Value);
    }

    // Compare selection keys, not ABI shape. The owner application is checked by the caller.
    internal static bool SameSelectedMethodImplDeclaration(BirMethodImpl left, BirMethodImpl right,
        ReferenceMetadataIndex refs, Func<string, MethodDefinitionIdentity> findLocal = null)
    {
        if (left.SelectedReferenceMethod is { } leftReference)
            return right.SelectedReferenceMethod is { } other ? Equals(leftReference, other)
                : right.MemberRef.HasValue && refs.IsSelectedMethodImplOperand(right.MemberRef.Value, leftReference);
        if (right.SelectedReferenceMethod is { } rightReference)
            return left.MemberRef.HasValue && refs.IsSelectedMethodImplOperand(left.MemberRef.Value, rightReference);
        if (left.MemberRef.HasValue || right.MemberRef.HasValue)
            return left.MemberRef.HasValue && right.MemberRef.HasValue
                && left.MemberRef.Value.StructurallyEquals(right.MemberRef.Value);
        if (left.LocalMethodDefinition != null || right.LocalMethodDefinition != null)
        {
            MethodDefinitionIdentity Local(BirMethodImpl row) => row.LocalMethodDefinition
                ?? (row.LocalOverrideTarget is { } id ? findLocal?.Invoke(id) : null);
            return Local(left) is { } definition && ReferenceEquals(definition, Local(right));
        }
        return left.LocalOverrideTarget != null && left.LocalOverrideTarget == right.LocalOverrideTarget;
    }

    static void BindLocalMethodImpl(TypeNode.Fqn owner, IBirTypeDeclaration definition, BirMethodImpl descriptor, bool isInterface)
    {
        var kind = isInterface ? "interface" : "base";
        var arguments = SupertypeGraph.EffectiveArgs(owner, TypeParameterFrame.Count(definition))
            ?? throw new InvalidOperationException($"bir2cir: local {kind} MethodImpl owner '{SupertypeGraph.TypeKey(owner)}' has invalid arity");
        var (member, arity, _, _) = ReadInterfaceDescriptor(owner, descriptor, local: true);
        var methods = definition.Methods.OrEmpty();
        BirFunctionDeclaration selected;
        TypeNode Close(TypeNode type) => SupertypeGraph.SubstOwnerTvs(type, arguments);
        if (descriptor.LocalMethodDefinition is { } identity)
            selected = methods.SingleOrDefault(method => ReferenceEquals(method.LocalMethodDefinition, identity))
                ?? throw new InvalidOperationException($"bir2cir: local {kind} MethodImpl '{owner.Name}.{member}' lost its selected MethodDef");
        else if (descriptor.LocalOverrideTarget is { } target)
            selected = methods.SingleOrDefault(method => method.DeclarationId.OrDefault() == target)
                ?? throw new InvalidOperationException($"bir2cir: local {kind} MethodImpl '{owner.Name}.{member}' lost declaration '{target}'");
        else throw new InvalidOperationException($"bir2cir: local {kind} MethodImpl '{owner.Name}.{member}' has no selected MethodDef");
        if (selected.Static.OrDefault() || selected.TypeParams.OrEmpty().Length != arity
            || !selected.Params.HasValue || !selected.Ret.HasValue)
            throw new InvalidOperationException($"bir2cir: local {kind} MethodImpl '{owner.Name}.{member}' has an invalid selected declaration");
        descriptor.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(selected);
        descriptor.Member = selected.Name;
        descriptor.Params = selected.Params.Value.Select(FunctionSignatureIdentity.SignatureType).Select(Close).ToArray();
        descriptor.Ret = Close(selected.Ret.Value);
    }

    static void DeduplicateResolvedInterfaceDescriptors(IEnumerable<BirFunctionDeclaration> methods)
    {
        foreach (var method in methods)
        {
            if (!method.ClrInterfaceImpls.HasValue) continue;
            var retained = new List<BirMethodImpl>();
            foreach (var descriptor in method.ClrInterfaceImpls.Value)
                if (!retained.Any(prior => KotlinOverrideSlotBridge.SameSourceImpl(prior, descriptor))) retained.Add(descriptor);
            if (retained.Count != method.ClrInterfaceImpls.Value.Length) method.ClrInterfaceImpls = retained.ToArray();
        }
    }
}
