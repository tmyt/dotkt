using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    // The exact declaration still implements INative<A>. On its split
    // sibling, expose the same A that a Kotlin value supplies to a CLR
    // generic argument, not the nominal class witness used for base access.
    static void ProjectNativeInterfaceStorage(BirClassDefinition storage, ProjectedStorageOwner plan, ReferenceMetadataIndex refs,
        IReadOnlySet<string> emittedTypes, bool referenceBuild)
    {
        var start = TypeParameterFrame.Declarations(storage).Count() - plan.Slots.Length;
        var mappings = plan.Slots.Select((s, i) => (s, i)).Where(row => row.s.NativeArgument)
            .GroupBy(row => row.s.OwnerIndex).ToDictionary(g => g.Key, g => new TypeNode.Tv("type", start + g.First().i));
        if (mappings.Count == 0) return;
        bool Native(TypeNode t) => t is TypeNode.Fqn { Args.Length: > 0 } f && refs.UsesNativeInterfaceSlots(f);
        var physicalParameters = new Dictionary<(string Assembly, string Name, int Arity), BirTypeParameter[]>();
        bool IsClassBound(TypeNode type) => StripSourceNullability(type) is TypeNode.Fqn bound
            && !IsObjectish(bound) && refs.IsClassType(bound);
        bool KeepClassArgument(TypeNode.Fqn application, int index)
        {
            // The constraint applies to the argument's own nominal type. A
            // constructed argument still has to satisfy its declaration's
            // constraints, in its own binder, on each of its nested arguments.
            if (StripSourceNullability(application.Args[index]) is not TypeNode.Tv { Scope: "type" } argument
                || !mappings.ContainsKey(argument.I)) return false;
            var key = (application.DeclarationAssembly, application.Name, application.Args.Length);
            if (!physicalParameters.TryGetValue(key, out var parameters))
                physicalParameters[key] = parameters = refs.SelectedOwnerTypeParametersInPhysicalFrame(application, scopedConstraints: true);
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
            (head, index) => (head.Assembly != null || nativeRoot && ReferenceEquals(head, t))
                && KeepClassArgument(head, index));
        TypeNode Interface(TypeNode t) => Native(t) ? Map(t, nativeRoot: true) : t;
        storage.Interfaces = storage.Interfaces.OrEmpty().Select(Interface).ToArray();
        foreach (var method in storage.Methods.OrEmpty())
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

        bool ProjectSelectedSlots(BirFunctionDeclaration body, (BirMethodImpl Slot, TypeNode Projected)[] slots)
        {
            TypeNode Key(TypeNode t) => ClrMemberResolution.MethodImplComparisonType(t, refs);
            var closures = new Dictionary<BirMethodImpl, (TypeNode[] Parameters, TypeNode Return)>(ReferenceEqualityComparer.Instance);
            foreach (var (slot, owner) in slots)
            {
                var reference = ClrMemberResolution.NativeInterfaceDeclarationReference(refs, emittedTypes,
                    slot.SelectedNativeInterface, (TypeNode.Fqn)owner, referenceBuild);
                var args = (reference.DeclaringType as TypeNode.Fqn)?.Args ?? [];
                TypeNode Close(TypeNode t) => SupertypeGraph.SubstOwnerTvs(t, args);
                if (slot.TypeParams.HasValue && KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(
                    slot.SelectedNativeInterface.GetGenericArguments().Select(refs.SelectedNativeTypeParameter).ToArray(),
                    args, refs.WitnessConstraintKey) != KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(
                        slot.TypeParams.Value, [], refs.WitnessConstraintKey)) return false;
                closures.Add(slot, (reference.ParameterTypes.Select(Close).ToArray(), Close(reference.ReturnType)));
            }
            var (parameters, result) = closures[slots[0].Slot];
            var parameterKeys = parameters.Select(Key).ToArray();
            var resultKey = Key(result);
            bool Same(TypeNode[] otherParams, TypeNode otherRet) =>
                resultKey == Key(otherRet) && parameterKeys.SequenceEqual(otherParams.Select(Key));
            var attached = body.ClrInterfaceImpls.OrEmpty().Concat(body.ClrBaseImpls.OrEmpty());
            if (attached.Any(slot => !closures.TryGetValue(slot, out var closure)
                ? !Same(slot.Params.Value, slot.Ret.Value) : !Same(closure.Parameters, closure.Return))) return false;
            var current = body.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType).ToArray();
            if (!Same(current, body.Ret.Value))
            {
                // Only the generated bridge owns this boundary. Its forwarding
                // operands stay bound to the implementation's separate frame;
                // final physical value coercion reads the new parameter types.
                if (body.OverrideAdapterGroup == null || current.Length != parameters.Length
                    || body.Params.Value.Any(p => p.FunctionSignatureType.HasValue)) return false;
                for (var i = 0; i < parameters.Length; i++)
                    body.Params.Value[i].Type = BirGraphValue.CopyType(parameters[i]);
                body.Ret = BirGraphValue.CopyType(result);
            }
            foreach (var (slot, owner) in slots)
            {
                var closure = closures[slot];
                slot.Owner = owner;
                slot.Params = closure.Parameters.Select(BirGraphValue.CopyType).ToArray();
                slot.Ret = BirGraphValue.CopyType(closure.Return);
            }
            return true;
        }
    }
}
