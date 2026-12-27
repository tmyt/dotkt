using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    readonly record struct ResultSlot(MethodInfo Method, TypeNode Owner);
    readonly record struct DispatchMethod(MethodDefinitionIdentity Local, MethodInfo External);

    // Freeze the CLR-facing MethodDefs after class and interface MethodImpls
    // are bound. Inheriting an interface map is not equivalent to inheriting a
    // Kotlin override edge: the inherited map may point at a separate bridge.
    static void CompleteNativeResultSlots(IReadOnlyDictionary<(string Name, int Arity), IBirTypeDeclaration> definitions,
        IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs)
    {
        var localMaps = new Dictionary<IBirTypeDeclaration, Dictionary<ResultSlot, DispatchMethod[]>>(ReferenceEqualityComparer.Instance);
        var externalMaps = new Dictionary<TypeNode, Dictionary<ResultSlot, DispatchMethod[]>>();
        var active = new HashSet<IBirTypeDeclaration>(ReferenceEqualityComparer.Instance);
        var declarations = definitions.Values.SelectMany(type => type.Methods.OrEmpty())
            .Where(method => method.LocalMethodDefinition != null)
            .ToLookup(method => method.LocalMethodDefinition);

        TypeNode OwnerKey(TypeNode type) => SelectedPhysicalSlotKey(type, refs, linkedDefinition: true);
        bool Native(MethodInfo method) => method != null && !ReferenceMetadataReader.IsDotKtEmittedAssembly(method.Module.Assembly);
        MethodInfo External(MethodInfo method) => method == null ? null : refs.EmittedMethodOf(method, requireCounterpart: false);
        MethodInfo Selected(BirMethodImpl slot) => External(slot.SelectedReferenceMethod)
            ?? (slot.MemberRef.OrDefault() is { } reference ? refs.ResolveSelectedMethod(reference) : null);
        static DispatchMethod Local(BirFunctionDeclaration method) => new(RuntimeMethodDefinitions.IdentityOf(method), null);
        static DispatchMethod Reference(MethodInfo method) => new(null, method);
        DispatchMethod Declaration(BirMethodImpl slot) => slot.LocalMethodDefinition is { } local
            ? new(local, null) : Reference(Selected(slot));

        // Signature allocation can displace an implicit edge. Validate only
        // its chosen declaration; an exact MethodImpl is handled separately.
        bool ReusesSelectedSlot(BirFunctionDeclaration body, BirMethodImpl slot, DispatchMethod target)
        {
            if (body.Static.OrDefault() || !body.Params.HasValue || !body.Ret.HasValue) return false;
            var parameters = body.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray();
            var arguments = (slot.Owner.OrDefault() as TypeNode.Fqn)?.Args ?? [];
            if (target.External is { IsVirtual: true, IsFinal: false } selected)
                return body.Name.OrDefault() == selected.Name
                    && body.TypeParams.OrEmpty().Length == selected.GetGenericArguments().Length
                    && ExternalMethodImplSlotMatches(localTypes, refs, selected, selected.DeclaringType,
                        arguments, parameters, body.Ret.Value);
            if (target.Local == null || declarations[target.Local].SingleOrDefault() is not { } local
                || local.ClrFinal.OrDefault() || !local.Params.HasValue || !local.Ret.HasValue) return false;
            TypeNode Physical(TypeNode value) => MethodImplComparisonType(value, refs);
            TypeNode Applied(TypeNode value) => Physical(SupertypeGraph.SubstOwnerTvs(value, arguments));
            return body.Name.OrDefault() == local.Name.OrDefault()
                && body.TypeParams.OrEmpty().Length == local.TypeParams.OrEmpty().Length
                && parameters.Select(Physical).SequenceEqual(local.Params.Value.Select(FunctionSignatureIdentity.SignatureType).Select(Applied))
                && Physical(body.Ret.Value) == Applied(local.Ret.Value);
        }

        IBirTypeDeclaration LocalType(TypeNode.Fqn owner) => owner.DeclarationAssembly == null
            ? definitions.GetValueOrDefault((owner.Name, owner.Args?.Length ?? 0)) : null;

        // The CLR can only dispatch through a referenced class slot that
        // this compilation actually replaces. Do not inventory unrelated
        // vtables (or resolve their signature types) for other base classes.
        var referencedTargets = new Dictionary<Type, HashSet<MethodInfo>>();
        foreach (var type in definitions.Values)
        {
            var targets = type.Methods.OrEmpty().SelectMany(method => method.ClrBaseImpls.OrEmpty()
                .Concat((method.LocalMethodDefinition?.ImplicitDispatchSlots ?? []).Where(edge => !edge.IsInterface).Select(edge => edge.Slot)))
                .Where(slot => slot.LocalMethodDefinition == null)
                .Select(Selected).Where(method => method != null && !Native(method)).ToArray();
            if (targets.Length == 0) continue;
            for (var ancestor = type.Base.OrDefault() as TypeNode.Fqn; ancestor != null;)
            {
                if (LocalType(ancestor) is { } local)
                {
                    ancestor = local.Base.OrDefault() as TypeNode.Fqn;
                    continue;
                }
                if (refs.LinkedSlotDefinition(ancestor) is { } definition)
                {
                    if (!referencedTargets.TryGetValue(definition, out var selected)) referencedTargets[definition] = selected = [];
                    selected.UnionWith(targets);
                }
                break;
            }
        }

        foreach (var type in definitions.Values) Bind(type);

        Dictionary<ResultSlot, DispatchMethod[]> Bind(IBirTypeDeclaration type)
        {
            if (localMaps.TryGetValue(type, out var existing)) return existing;
            if (!active.Add(type)) throw new InvalidOperationException("A CLR class cannot inherit itself");
            var methods = type.Methods.OrEmpty();
            var map = new Dictionary<ResultSlot, DispatchMethod[]>();
            if (type.Kind.OrDefault() == "class" && type.Base.OrDefault() is TypeNode.Fqn parent)
                Inherit(parent, map);

            var implicitClass = new Dictionary<DispatchMethod, DispatchMethod>();
            var explicitClass = new Dictionary<DispatchMethod, DispatchMethod>();
            var introduced = new Dictionary<ResultSlot, DispatchMethod>();
            var exact = new Dictionary<ResultSlot, DispatchMethod>();

            void ClassEdge(DispatchMethod target, TypeNode owner, BirFunctionDeclaration method, bool explicitEdge)
            {
                if (target == default) return;
                var body = Local(method);
                (explicitEdge ? explicitClass : implicitClass)[target] = body;
                if (Native(target.External) && owner != null)
                    (explicitEdge ? exact : introduced)[new(target.External, OwnerKey(owner))] = body;
            }

            void InterfaceEdge(BirMethodImpl slot, BirFunctionDeclaration method, bool explicitEdge)
            {
                var selected = Selected(slot);
                if (!Native(selected) || !explicitEdge && (method.Vis.OrDefault() is not (null or "public")
                    || !ReusesSelectedSlot(method, slot, Reference(selected)))) return;
                (explicitEdge ? exact : introduced)[new(selected, OwnerKey(slot.Owner.Value))] = Local(method);
            }

            foreach (var method in methods)
            {
                if (method.LocalMethodDefinition?.ImplicitDispatchSlots is { } implicitSlots)
                    foreach (var (slot, isInterface) in implicitSlots)
                    {
                        if (isInterface) InterfaceEdge(slot, method, explicitEdge: false);
                        else if (method.Override.OrDefault() && Declaration(slot) is var target && ReusesSelectedSlot(method, slot, target))
                            ClassEdge(target, slot.Owner.OrDefault(), method, explicitEdge: false);
                    }
                foreach (var slot in method.ClrBaseImpls.OrEmpty())
                    ClassEdge(Declaration(slot), slot.Owner.OrDefault(), method, explicitEdge: true);
                if (method.ClrOverrideRef.OrDefault() is { } reference)
                    ClassEdge(Reference(refs.ResolveSelectedMethod(reference)), RuntimeMethodDefinitions.ExternalOwner(reference),
                        method, explicitEdge: true);
                foreach (var slot in method.ClrInterfaceImpls.OrEmpty()) InterfaceEdge(slot, method, explicitEdge: true);
            }

            foreach (var (slot, chain) in map.ToArray())
            {
                var next = chain.Select(prior => explicitClass.GetValueOrDefault(prior)).FirstOrDefault(body => body != default);
                if (next == default)
                    next = chain.Select(prior => implicitClass.GetValueOrDefault(prior)).FirstOrDefault(body => body != default);
                if (next != default) map[slot] = [next, ..chain];
            }
            foreach (var (slot, body) in introduced.Concat(exact))
            {
                // Reimplementation replaces the old virtual chain. A later
                // override of the old Kotlin body does not take over this map.
                if (slot.Method.DeclaringType.IsInterface) map[slot] = [body];
                else if (!map.TryGetValue(slot, out var chain) || chain[0] != body)
                    map[slot] = [body, Reference(slot.Method)];
            }

            var entries = map.Values.Select(chain => chain[0].Local).OfType<MethodDefinitionIdentity>().ToHashSet();
            foreach (var method in methods)
                if (method.LocalMethodDefinition is { } id && entries.Contains(id)) id.NativeResultEntry = true;
            active.Remove(type);
            return localMaps[type] = map;
        }

        void Inherit(TypeNode.Fqn parent, Dictionary<ResultSlot, DispatchMethod[]> result)
        {
            if (LocalType(parent) is { } local)
            {
                foreach (var (slot, chain) in Bind(local))
                    result[slot with { Owner = OwnerKey(SupertypeGraph.SubstOwnerTvs(slot.Owner, parent.Args ?? [])) }] = chain;
                return;
            }
            if (refs.LinkedSlotDefinition(parent) is not { } definition
                || !referencedTargets.TryGetValue(definition, out var targets)) return;
            var key = OwnerKey(parent);
            if (!externalMaps.TryGetValue(key, out var inherited))
            {
                inherited = new();
                foreach (var (slot, chain) in refs.InheritedNativeResultSlots(parent, targets))
                    inherited[new(slot.Method, OwnerKey(slot.Owner.Owner))] = chain.Select(Reference).ToArray();
                externalMaps.Add(key, inherited);
            }
            foreach (var (slot, chain) in inherited) result[slot] = chain;
        }
    }

}
