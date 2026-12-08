using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    // The exact declaration still implements INative<A>. On its split
    // sibling, expose the same A that a Kotlin value supplies to a CLR
    // generic argument, not the nominal class witness used for base access.
    static void ProjectNativeInterfaceStorage(BirClassDefinition storage, ProjectedStorageOwner plan, ReferenceMetadataIndex refs,
        IReadOnlySet<string> emittedTypes, bool referenceBuild, Func<TypeNode.Fqn, IBirTypeDeclaration> localDefinition)
    {
        var start = TypeParameterFrame.Declarations(storage).Count() - plan.Slots.Length;
        var mappings = plan.Slots.Select((s, i) => (s, i)).Where(row => row.s.NativeArgument)
            .GroupBy(row => row.s.OwnerIndex).ToDictionary(g => g.Key, g => new TypeNode.Tv("type", start + g.First().i));
        if (mappings.Count == 0) return;
        bool Native(TypeNode t) => t is TypeNode.Fqn { Args.Length: > 0 } f && refs.UsesNativeInterfaceSlots(f);
        var physicalParameters = new Dictionary<(string Assembly, string Name, int Arity), BirTypeParameter[]>();
        IBirTypeDeclaration Local(TypeNode.Fqn type) => type.DeclarationAssembly == null ? localDefinition(type) : null;
        bool IsClassBound(TypeNode type) => StripSourceNullability(type) is TypeNode.Fqn bound
            && !IsReferenceRoot(bound, refs, physicalTypes: true) && (Local(bound) is { } definition
                ? definition.Kind.OrDefault() == "class" : refs.IsClassType(bound));
        bool KeepClassArgument(TypeNode.Fqn application, int index, bool nativeRoot)
        {
            // The constraint applies to the argument's own nominal type. A
            // constructed argument still has to satisfy its declaration's
            // constraints, in its own binder, on each of its nested arguments.
            if (StripSourceNullability(application.Args[index]) is not TypeNode.Tv { Scope: "type" } argument
                || !mappings.ContainsKey(argument.I)) return false;
            var declaration = Local(application);
            if (declaration == null && application.DeclarationAssembly == null && !nativeRoot) return false;
            var key = (application.DeclarationAssembly, application.Name, application.Args.Length);
            if (!physicalParameters.TryGetValue(key, out var parameters))
                physicalParameters[key] = parameters = declaration != null
                    ? TypeParameterFrame.Declarations(declaration).ToArray()
                    : refs.SelectedOwnerTypeParametersInPhysicalFrame(application, scopedConstraints: true);
            if (parameters == null || parameters.Length != application.Args.Length) return false;
            var visited = new HashSet<int>();
            // A dependent bound such as C : B names B in the selected TypeDef,
            // not an implementing slot at the same position. Inspect both the
            // actual argument substituted for B and the facts on that formal.
            bool RequiresClass(int slot) => visited.Add(slot) && parameters[slot].Constraints.OrEmpty().Any(bound =>
                bound is TypeNode.Tv { Scope: "type" } dependency
                    ? IsClassBound(application.Args[dependency.I]) || RequiresClass(dependency.I)
                    : IsClassBound(bound));
            return RequiresClass(index);
        }
        TypeNode Map(TypeNode t, bool nativeRoot = false) => CapturedGenericInvocation.Map(t, tv =>
            tv.Scope == "type" && mappings.TryGetValue(tv.I, out var value) ? value : tv,
            (head, index) => KeepClassArgument(head, index, nativeRoot && ReferenceEquals(head, t)));
        TypeNode Interface(TypeNode t) => Native(t) ? Map(t, nativeRoot: true) : t;
        storage.Interfaces = storage.Interfaces.OrEmpty().Select(Interface).ToArray();
        var bodies = storage.Methods.OrEmpty();
        var adapters = new List<BirFunctionDeclaration>();
        var names = bodies.Select(method => method.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
        foreach (var method in bodies)
        {
            var slots = method.ClrInterfaceImpls.OrEmpty()
                .Select(s => (Slot: s, Projected: Interface(s.Owner.OrDefault())))
                .Where(r => r.Projected != r.Slot.Owner.OrDefault()).ToArray();
            if (slots.Length == 0) continue;
            if (slots.All(r => r.Slot.SelectedNativeInterface != null) && ProjectSelectedSlots(method, slots)) continue;
            // Slot bridge signatures and their boundary conversions are in
            // the implementing frame. A selected MemberRef's signature, on
            // the other hand, is in the referenced declaration's own frame.
            method.Visit(n => n.RewriteOwnTypeFieldsInPlace((field, _, t) => {
                if (n is BirMemberReference && field != "declaringType") return t;
                if (n is BirMethodImpl && field == "owner") return Interface(t);
                if (n is BirCallInstance call && call.Recv.OrDefault() is BirThis ||
                    n is BirFieldGet get && get.Recv.OrDefault() is BirThis ||
                    n is BirSetField set && set.Recv.OrDefault() is BirThis) return t;
                return Map(t);
            }));
        }
        if (adapters.Count != 0) storage.Methods = bodies.Concat(adapters).ToArray();

        bool ProjectSelectedSlots(BirFunctionDeclaration body, (BirMethodImpl Slot, TypeNode Projected)[] slots)
        {
            TypeNode Key(TypeNode t) => ClrMemberResolution.MethodImplComparisonType(t, refs);
            string Signature(TypeNode[] parameters, TypeNode result, BirTypeParameter[] generics) =>
                SupertypeGraph.TypeKey(Key(result)) + "(" + string.Join(",", parameters.Select(t => SupertypeGraph.TypeKey(Key(t)))) + ")"
                + KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(generics, [], refs.WitnessConstraintKey);
            var closures = new Dictionary<BirMethodImpl, BirMethodImpl>(ReferenceEqualityComparer.Instance);
            foreach (var (slot, owner) in slots)
            {
                var reference = ClrMemberResolution.NativeInterfaceDeclarationReference(refs, emittedTypes,
                    slot.SelectedNativeInterface, (TypeNode.Fqn)owner, referenceBuild);
                var args = (reference.DeclaringType as TypeNode.Fqn)?.Args ?? [];
                TypeNode Close(TypeNode t) => SupertypeGraph.SubstOwnerTvs(t, args);
                var projected = slot with {
                    Owner = BirGraphValue.CopyType(owner),
                    Params = reference.ParameterTypes.Select(t => BirGraphValue.CopyType(Close(t))).ToArray(),
                    Ret = BirGraphValue.CopyType(Close(reference.ReturnType)),
                    // The previous operand was closed over the old application.
                    // Final slot stamping still has the selected MethodDef.
                    MemberRef = default,
                };
                if (slot.TypeParams.HasValue || reference.GenericArity != 0)
                    projected.TypeParams = slot.SelectedNativeInterface.GetGenericArguments()
                        .Select(refs.SelectedNativeTypeParameter).Select(p => CapturedGenericInvocation.CloneParameter(p, Close)).ToArray();
                closures.Add(slot, projected);
            }
            var current = Signature(body.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType).ToArray(),
                body.Ret.Value, body.TypeParams.OrDefault());
            var attached = body.ClrInterfaceImpls.OrEmpty().Select(s => (Slot: closures.GetValueOrDefault(s) ?? s, Interface: true))
                .Concat(body.ClrBaseImpls.OrEmpty().Select(s => (Slot: s, Interface: false)));
            // A synthesized forwarding body may originally have shared a CLR
            // shape across independent slots. Once their TypeSpecs diverge,
            // partition by their exact signatures, not the old body identity.
            var groups = attached.GroupBy(row => Signature(row.Slot.Params.Value, row.Slot.Ret.Value, row.Slot.TypeParams.OrDefault()))
                .OrderByDescending(group => group.Key == current).ToArray();
            if (body.OverrideAdapterGroup == null && (groups.Length != 1 || groups[0].Key != current)) return false;
            for (var index = groups.Length - 1; index >= 0; index--)
            {
                var group = groups[index];
                var bridge = index == 0 ? body : (BirFunctionDeclaration)body.DeepClone();
                if (index != 0)
                {
                    var stem = body.Name.Value + "$projectedSlot";
                    var name = stem;
                    for (var suffix = 0; !names.Add(name); suffix++) name = stem + suffix;
                    bridge.Name = name;
                    adapters.Add(bridge);
                }
                bridge.ClrInterfaceImpls = group.Where(row => row.Interface).Select(row => row.Slot).ToArray();
                bridge.ClrBaseImpls = group.Where(row => !row.Interface).Select(row => row.Slot).ToArray();
                if (group.Key == current) continue;
                var signature = group.First().Slot;
                // Change the forwarding entry's boundary, not its selected
                // callee or its executable type arguments. The final physical
                // value coercion reads this entry's actual parameter types.
                for (var i = 0; i < signature.Params.Value.Length; i++)
                {
                    bridge.Params.Value[i].Type = BirGraphValue.CopyType(signature.Params.Value[i]);
                    bridge.Params.Value[i].FunctionSignatureType = default;
                }
                bridge.Ret = BirGraphValue.CopyType(signature.Ret.Value);
                if (signature.TypeParams.HasValue)
                    bridge.TypeParams = signature.TypeParams.Value.Select(p => (BirTypeParameter)p.DeepClone()).ToArray();
            }
            return true;
        }
    }
}
