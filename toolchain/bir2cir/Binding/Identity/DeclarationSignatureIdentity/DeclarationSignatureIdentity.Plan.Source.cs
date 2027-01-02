using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationSignatureIdentity
{
    // One allocation decision serves the runtime-only shadow and the actual
    // declaration graph. Its values are signature facts, never value operands.
    internal sealed class SignatureAllocationPlan
    {
        internal IReadOnlyDictionary<string, TypeNode[]> Parameters { get; }
        internal SignatureAllocationPlan(IReadOnlyDictionary<string, TypeNode[]> parameters)
            => Parameters = parameters.ToDictionary(pair => pair.Key,
                pair => pair.Value.Select(BirGraphValue.CopyType).ToArray(), StringComparer.Ordinal);
    }

    sealed record SignatureParameter(TypeNode Type, TypeNode[] Bounds, TypeNode Nominal, TypeNode Source);
    sealed record SignatureDeclaration(string Owner, string Name, string Identity, bool Eligible,
        bool GeneratedNameCanMove, int Arity, TypeNode Return, SignatureParameter[] Parameters, string[] Overrides,
        IReadOnlyList<(string Id, TypeNode.Fqn Owner)> Constructions = null, bool Private = false,
        MethodDefinitionIdentity Definition = null);

    internal static SignatureAllocationPlan Plan(IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs, DeclarationIdentityBinding.PhysicalNamePlan names)
    {
        var rows = new List<SignatureDeclaration>();
        void Collect(string owner, BirFunctionDeclaration[] methods, BirConstructor[] constructors,
            IBirTypeDeclaration[] types)
        {
            // Alias declarations describe a selected foreign TypeDef. They
            // don't publish a second Kotlin slot on the metadata-only owner.
            bool alias = owner != null && refs?.TryGetLocalTypeAlias(new TypeNode.Fqn(owner),
                out var target, out _) == true && target != null;
            foreach (var method in methods)
            {
                var id = method.DeclarationId.OrDefault();
                var generated = method.Generated.OrDefault();
                rows.Add(new(owner, id == null ? method.Name.OrDefault() : names.PreferredNames[id],
                    id, names.Authored(method) && !alias && !method.HasNativeOverrideSlot
                        && !method.ObjectOverride.OrDefault() && !method.PendingOverrideNativeKey.HasValue
                        && !HasSelectedClassSlot(method) && !method.RequiresClrOverride.OrDefault()
                        // An implicit class override inherits its signature even
                        // when the selected base declaration needs no modifier.
                        && method.LocalMethodDefinition?.ImplicitDispatchSlots?.Any(slot => !slot.IsInterface) != true,
                    generated && method.GeneratedNameCanMove && id != null && !method.ExplicitClrName.HasValue,
                    method.TypeParams.OrEmpty().Length,
                    method.Ret.OrDefault(), ReadParameters(method.Params.OrEmpty()), method.SignatureOverrideDeclarations.OrEmpty(),
                    method.ConstructedOverrideOwners, names.Private(method), method.LocalMethodDefinition));
            }
            foreach (var constructor in constructors)
                rows.Add(new(owner, ".ctor", constructor.DeclarationId.OrDefault(), constructor.DeclarationId.HasValue && !alias, false, 0, null,
                    ReadParameters(constructor.Params.OrEmpty()), Array.Empty<string>(),
                    Private: (constructor.RoundtripCallableVisibility.OrDefault() ?? constructor.Vis.OrDefault()) == "private"));
            foreach (var type in types)
                Collect(type.Name.OrDefault(), type.Methods.OrEmpty(), type.Ctors.OrEmpty(), Array.Empty<IBirTypeDeclaration>());
        }
        foreach (var root in roots)
            Collect(root.FileClass.OrDefault(), root.Methods.OrEmpty(), Array.Empty<BirConstructor>(), root.Types.OrEmpty());
        return new(PlanCore(rows, SupertypeGraph.CollectSource(roots), refs));
    }

    // Aliases describe a Kotlin view, not another MethodDef on the
    // constructed CLR hierarchy. Its native slot has already been selected.
    static bool TryPublishedOverride(ReferenceMetadataIndex refs, string id, out ReferencedDeclarationSlot slot)
    {
        slot = null;
        return refs?.TryDeclarationSignatureSlot(id, out slot, requireOverridable: true) == true
            && !refs.TryResolveClrOwner(refs.DeclarationOwner(id), out _, out _);
    }

    static TypeNode[] ImportSignature(ReferencedDeclarationSlot slot)
    {
        foreach (var parameter in slot.Parameters)
            for (var type = parameter; type is TypeNode.Mod modifier; type = modifier.Of)
                if (modifier.M is TypeNode.Fqn marker)
                    ReferencedModifiers.Add((modifier.Req, marker.Name, marker.Args?.Length ?? 0));
        return slot.Parameters;
    }

    // A split virtual has a final call entry and a separate override slot.
    // The source signature is on the call entry; only the linked projected
    // method determines whether the implementation inherits that signature.
    static bool TryInheritedSignature(ReferenceMetadataIndex refs, string id, out ReferencedDeclarationSlot slot)
    {
        if (TryPublishedOverride(refs, id, out slot)) return true;
        return refs?.ProjectedEntry(id) is { } projected && projected != id
            && TryPublishedOverride(refs, projected, out var dispatch) && !dispatch.IsInterface
            && refs.TryDeclarationSignatureSlot(id, out slot);
    }

    internal static bool InheritsParameters(ReferenceMetadataIndex refs, string id) =>
        TryInheritedSignature(refs, id, out var slot) && !slot.IsInterface && slot.SignatureAllocated;

    static SignatureParameter[] ReadParameters(BirParameter[] parameters) => parameters.Select(parameter =>
        new SignatureParameter(parameter.Type.OrDefault(), parameter.GenericParameterSignatureBounds.OrEmpty(),
            parameter.NominalParameterSignatureIdentity.OrDefault(),
            parameter.NominalParameterSignatureIdentity.OrDefault() is TypeNode.Fqn nominal
                && Markers.TryGetValue(nominal.Name, out var marker) ? marker.Source : null)).ToArray();

    static IReadOnlyDictionary<string, TypeNode[]> PlanCore(IReadOnlyList<SignatureDeclaration> methods,
        IReadOnlyDictionary<string, SupertypeGraph.Def> definitions, ReferenceMetadataIndex refs)
    {
        var sourceMethods = methods.Where(item => item.Identity != null).GroupBy(item => item.Identity, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var result = new Dictionary<string, TypeNode[]>(StringComparer.Ordinal);
        string PhysicalParameters(TypeNode[] parameters) => string.Join(";",
            parameters.Select(parameter => DeclarationIdentityBinding.PhysicalTypeSignature(parameter, refs)));
        // Losing an application's classifier or its type arguments is an
        // intrinsic property of this selected declaration. An unrelated
        // overload must never be needed to trigger its discriminator.
        foreach (var method in methods)
        {
            if (!method.Eligible || method.Private) continue;
            if (!method.Parameters.Any(p => NeedsNominal(p.Source, p.Type) || p.Bounds.Length != 0)) continue;
            result[method.Identity] = Project(method.Parameters, nominal: false, intrinsic: true);
        }

        IEnumerable<TypeNode> SignatureOf(SignatureDeclaration row) =>
            row.Identity != null && result.TryGetValue(row.Identity, out var selected)
                ? selected : row.Parameters.Select(p => p.Type);

        foreach (var group in methods.GroupBy(item => (item.Owner, item.Name,
                     Signature: DeclarationIdentityBinding.PhysicalSignature(item.Arity,
                         SignatureOf(item), item.Return, refs))))
        {
            // A generated declaration whose name can move does not own this signature family.
            // Leave its signature unchanged; final name allocation still sees the whole group.
            var candidates = group.Where(item => !item.GeneratedNameCanMove || item.Eligible).ToArray();
            if (candidates.Length < 2) continue;
            // An optional modifier is part of the selected MethodDef signature.
            // Private declarations may need to move; they must never trigger or
            // change the choice of a discriminator on a published declaration.
            var occupied = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tier in candidates.GroupBy(m => m.Private).OrderBy(tier => tier.Key))
            {
                var batch = tier.ToArray();
                var ordinary = PhysicalParameters(batch[0].Parameters.Select(p => p.Type).ToArray());
                if (batch.Length == 1 && occupied.Add(ordinary)) continue;
                // Only private declarations can change an already selected
                // signature because a sibling was added. For a published slot a
                // remaining conflict belongs to name allocation (including
                // rejection of two identical, explicitly named signatures).
                if (tier.Key && batch.All(m => m.Eligible && !result.ContainsKey(m.Identity)) && (Allocate(false) || Allocate(true))) continue;
                // If the names will have to move instead, the unmodified
                // signature is still occupied by this tier.
                occupied.Add(ordinary);

                bool Allocate(bool nominal)
                {
                    var projected = batch.Select(m => Project(m.Parameters, nominal)).ToArray();
                    var keys = projected.Select(PhysicalParameters).ToHashSet(StringComparer.Ordinal);
                    if (keys.Count != batch.Length || keys.Overlaps(occupied)) return false;
                    for (int i = 0; i < batch.Length; i++) result.Add(batch[i].Identity, projected[i]);
                    occupied.UnionWith(keys);
                    return true;
                }
            }
        }
        var resolved = new HashSet<string>(StringComparer.Ordinal);
        void ResolveOverride(string id)
        {
            if (!resolved.Add(id) || !sourceMethods.TryGetValue(id, out var method)) return;
            foreach (var target in method.Overrides.OrderBy(value => value, StringComparer.Ordinal))
            {
                if (target == null) continue;
                ResolveOverride(target);
                string selectedOwnerName;
                System.Reflection.MethodInfo selectedMethod = null;
                if (result.TryGetValue(target, out var signature)) selectedOwnerName = sourceMethods[target].Owner;
                else if (TryInheritedSignature(refs, target, out var referenced) && referenced.SignatureAllocated)
                {
                    signature = ImportSignature(referenced);
                    selectedOwnerName = referenced.Owner;
                    selectedMethod = referenced.RequireReference();
                }
                else continue;
                // Adding an interface must not replace an already callable
                // MethodDef. Its selected slot is implemented separately.
                if (selectedMethod?.DeclaringType?.IsInterface
                    ?? definitions[selectedOwnerName].Kind == "interface") continue;
                var owners = SupertypeGraph.SelectedOverrideOwners(definitions[method.Owner], definitions, refs, method.Constructions,
                    target, selectedOwnerName, selectedMethod);
                var closed = owners.Where(owner => !IsShadowedClassSlot(method.Definition, target, owner, selectedMethod, refs))
                    .Select(owner => signature.Select(type => SupertypeGraph.SubstOwnerTvs(type, owner.Args ?? [])).ToArray())
                    .DistinctBy(PhysicalParameters).ToArray();
                if (closed.Length == 0) continue;
                // If a single authored body covers distinct signatures, the MethodImpl bridges
                // below retain each one; neither construction supplies the shared body signature.
                if (closed.Length == 1) result[id] = closed[0];
                break;
            }
        }
        foreach (var id in sourceMethods.Keys) ResolveOverride(id);
        return result;
    }

    static bool NeedsNominal(TypeNode source, TypeNode physical) => (source, physical) switch {
        // Two owner binders can name different Kotlin overloads even when
        // both value parameters are transported as object.
        (TypeNode.Tv { Scope: "type" }, TypeNode.Fqn) when FBoundStarProjectionErasure.IsObjectish(physical) => true,
        (null or TypeNode.Tv, _) or (_, TypeNode.Mod) => false,
        (TypeNode.Nullable nullable, _) => NeedsNominal(nullable.Of, physical),
        (TypeNode.Oblivious oblivious, _) => NeedsNominal(oblivious.Of, physical),
        (TypeNode.Array array, TypeNode.Array vector) => NeedsNominal(array.Elem, vector.Elem),
        // A nominal storage carrier drops every vector link, not just the
        // element. Preserve the declaration's shape before allocating names.
        (TypeNode.Array, TypeNode.Fqn) => true,
        // A nominal array classifier (e.g. IntArray) loses its identity
        // when projected to the same vector as a structural Array<Int>.
        (TypeNode.Fqn, TypeNode.Array) => true,
        (TypeNode.ByRef byRef, TypeNode.ByRef location) => NeedsNominal(byRef.Of, location.Of),
        // An open storage variable no longer names the source classifier.
        // Decide this before closing an interface slot over the implementing type.
        (TypeNode.Fqn or TypeNode.Fn or TypeNode.Array, TypeNode.Tv) => true,
        // Object is also the erasure of other source classifiers. Give
        // its own declarations the same weight in CLR overload resolution.
        // Classify logical text at the common ABI boundary: it still has
        // a nominal view in the reference image but ships as object.
        (TypeNode.Fqn or TypeNode.Fn, TypeNode.Fqn)
            when LogicalText.IsLogical(physical) || FBoundStarProjectionErasure.IsObjectish(physical) => true,
        (TypeNode.Fqn { Args: { } args }, TypeNode.Fqn { Args: { } target }) =>
            args.Length == target.Length && args.Zip(target, NeedsNominal).Any(value => value),
        (TypeNode.Fqn { Args: { Length: > 0 } }, TypeNode.Fqn { Args: null }) => true,
        _ => false,
    };

    static TypeNode[] Project(SignatureParameter[] parameters, bool nominal = false, bool intrinsic = false) => parameters.Select(parameter => {
        var type = parameter.Type;
        foreach (var bound in parameter.Bounds.Where(bound => bound is not TypeNode.Fqn { Name: "object" or "System.Object" })
                     .OrderBy(PublishedCallableShape.SignatureTypeKey, StringComparer.Ordinal))
            type = new TypeNode.Mod(false, bound, type);
        if ((nominal || intrinsic && NeedsNominal(parameter.Source, parameter.Type)) && parameter.Nominal != null) type = new TypeNode.Mod(false, parameter.Nominal, type);
        return type;
    }).ToArray();
}
