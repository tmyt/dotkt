using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationIdentityBinding
{
    // A scalar allocation row, not a second declaration identity index. Current
    // declarations feed the existing collision/name/semantic-carrier authority.
    sealed record NameAllocationRow(string Owner, string Package, string Id, string Name,
        string SourceName, string Sig, string ExplicitName, bool Generated, bool IndependentName,
        int MethodArity, int ParamCount, bool IsStatic, string Property, string Accessor,
        bool HasBaseSlot, bool HasInterfaceSlot, bool InterfaceOwner, string[] OverrideIds,
        bool FixedGeneratedName, bool GeneratedPropertySurface, bool ObjectOverride);

    internal static IReadOnlyDictionary<string, string> AllocatePhysicalNames(
        IReadOnlyList<BirFileDeclaration> physicalProjectionRoots,
        out IReadOnlySet<string> semanticCarrierIds, IDictionary<string, string> displacedNames = null,
        ReferenceMetadataIndex refs = null)
    {
        var rows = new List<NameAllocationRow>();
        void Methods(IEnumerable<BirFunctionDeclaration> methods, string owner, string package,
            bool generatedOwner, string ownerKind)
        {
            foreach (var method in methods)
                if (method.Name.OrDefault() is string name)
                    rows.Add(new(owner, package, method.DeclarationId.OrDefault(), name,
                        method.DeclarationSourceName.OrDefault() ?? name,
                        PhysicalSignature(method.TypeParams.OrEmpty().Length,
                            method.Params.OrEmpty().Select(parameter => parameter.Type.OrDefault()), method.Ret.OrDefault(), refs),
                        method.ExplicitClrName.OrDefault(), generatedOwner || method.Generated.OrDefault(),
                        !method.Abstract.OrDefault() && (method.IndependentAliasSlot.OrDefault() || ownerKind == "interface"
                            || !method.Virtual.OrDefault() && !method.Override.OrDefault()
                                && method.Overrides.OrEmpty().Length == 0),
                        method.TypeParams.OrEmpty().Length, method.Params.OrEmpty().Length, method.Static.OrDefault(),
                        method.PropertyName.OrDefault(), method.PropertyAccessor.OrDefault(),
                        // A kotlin.Any override implements its System.Object virtual: that base slot owns the
                        // spelling, so a same-signature ordinary member is the one displaced.
                        method.ObjectOverride.OrDefault()
                            || method.PendingOverrideMember.HasValue || method.RequiresClrOverride.OrDefault()
                            || method.ClrBaseImpls.OrEmpty().Length != 0 || DeclarationSignatureIdentity.HasSelectedClassSlot(method),
                        method.ClrInterfaceImpls.OrEmpty().Length != 0 || method.Overrides.OrEmpty().Length != 0,
                        ownerKind == "interface", method.SignatureOverrideDeclarations.OrEmpty(),
                        method.Generated.OrDefault() && !method.ExtensionCoreDeclarationId.HasValue,
                        generatedOwner && (method.PropertyAccessor.HasValue || method.SpecialName.OrDefault()),
                        method.ObjectOverride.OrDefault()));
        }
        foreach (var root in physicalProjectionRoots)
        {
            var facade = root.FileClass.OrDefault() ?? "<file>";
            var separator = facade.LastIndexOf('.');
            Methods(root.Methods.OrEmpty(), facade, separator < 0 ? "" : facade[..separator], false, null);
            foreach (var owner in root.Types.OrEmpty())
                Methods(owner.Methods.OrEmpty(), owner.Name.OrDefault() ?? facade + "/<anonymous>", null,
                    owner.Generated.OrDefault(), owner.Kind.OrDefault());
        }
        return AllocatePhysicalNamesCore(rows, out semanticCarrierIds, displacedNames, refs);
    }

    static IReadOnlyDictionary<string, string> AllocatePhysicalNamesCore(
        IReadOnlyList<NameAllocationRow> allDeclarations, out IReadOnlySet<string> semanticCarrierIds,
        IDictionary<string, string> displacedNames, ReferenceMetadataIndex refs)
    {
        var declarations = allDeclarations.Where(declaration => declaration.Id != null).ToArray();
        var carrierIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in declarations.GroupBy(d => (d.Owner, d.Name, d.Sig)))
        {
            var ids = group.Select(d => d.Id).Distinct(StringComparer.Ordinal).ToArray();
            if (ids.Length > 1)
                foreach (var id in ids) carrierIds.Add(id);
        }
        // An identity-selected call is validated against the selected declaration, never structurally rebound. Keep
        // the Kotlin signature for every same-source-name family whose members have the same callable scalar shape,
        // even when their final CLR parameter types remain distinct. The reflected spelling alone cannot validate
        // Kotlin/CLR projections such as List<T> -> IReadOnlyList<T>, and this is precisely the family in which a
        // shape-only fallback could otherwise select a sibling overload.
        foreach (var group in declarations.GroupBy(declaration => (
                     declaration.Owner,
                     declaration.SourceName,
                     declaration.MethodArity,
                     declaration.ParamCount,
                     declaration.IsStatic)))
        {
            var ids = group.Select(declaration => declaration.Id).Distinct(StringComparer.Ordinal).ToArray();
            if (ids.Length > 1)
                foreach (var id in ids) carrierIds.Add(id);
        }

        foreach (var declaration in allDeclarations.Where(declaration => declaration.ExplicitName != null))
        {
            ValidateExplicitName(declaration.ExplicitName, declaration.Owner, declaration.SourceName);
            if (declaration.Id == null || !declaration.IndependentName)
                throw new InvalidOperationException(
                    $"bir2cir: @ClrName on '{declaration.Owner}.{declaration.SourceName}' cannot be applied " +
                    "independently because the declaration has no independent physical-name allocation (for example, " +
                    "an open/override family or a local implementation artifact); complete slot-wide explicit-name " +
                    "propagation is not supported");
        }

        var explicitByAllocationId = declarations
            .Where(declaration => declaration.ExplicitName != null)
            .GroupBy(declaration => AllocationIdentity(declaration.Id), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group =>
            {
                var names = group.Select(declaration => declaration.ExplicitName)
                    .Distinct(StringComparer.Ordinal).ToArray();
                if (names.Length != 1)
                    throw new InvalidOperationException(
                        $"bir2cir: declaration identity '{group.Key}' carries conflicting explicit CLR names: " +
                        string.Join(", ", names.Select(name => $"'{name}'")));
                return names[0];
            }, StringComparer.Ordinal);

        string AllocatedName(NameAllocationRow declaration)
        {
            if (declaration.ExplicitName != null) return declaration.ExplicitName;
            var allocationId = AllocationIdentity(declaration.Id);
            // A physical-only signature/existential copy of the source declaration shares an explicit source name
            // only when it retained the source spelling. Compiler-owned bridges/wrappers with their own structured
            // name remain in that separate generated naming domain.
            if (explicitByAllocationId.TryGetValue(allocationId, out var explicitName)
                && (declaration.Id == allocationId || declaration.Name == declaration.SourceName))
                return explicitName;
            return declaration.Name;
        }

        var candidatesById = declarations
            .Select(declaration => (declaration.Id, Name: AllocatedName(declaration)))
            .GroupBy(candidate => candidate.Id, StringComparer.Ordinal);
        var physicalById = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var candidates in candidatesById)
        {
            var names = candidates.Select(x => x.Name).Distinct(StringComparer.Ordinal).ToArray();
            if (names.Length != 1)
                throw new InvalidOperationException(
                    $"bir2cir: declaration identity '{candidates.Key}' maps to multiple physical names: "
                    + string.Join(", ", names.OrderBy(x => x, StringComparer.Ordinal)));
            physicalById.Add(candidates.Key, names[0]);
        }
        // A non-owner-dependent existential slot is the same CLR contract as its source MethodDef, not a second
        // independently named implementation. Propagate an explicit source name to that slot.
        foreach (var slot in declarations.Where(declaration =>
                     declaration.Id.Contains(ExistentialSlotMarker, StringComparison.Ordinal)
                     && declaration.Name == declaration.SourceName))
        {
            var sourceId = AllocationIdentity(slot.Id);
            if (!physicalById.TryGetValue(sourceId, out var sourcePhysical)
                || !physicalById.TryGetValue(slot.Id, out var slotPhysical))
                continue;
            if (sourcePhysical != slot.SourceName && slotPhysical == slot.SourceName)
                physicalById[slot.Id] = sourcePhysical;
        }
        // CLR MethodDef collisions are owner-local, but dll2klib merges file facades back into one Kotlin package.
        // Preserve semantic signatures for a same-package/source-name pair that shares a physical signature across
        // different facades as well; otherwise the reverse projection can collapse Map and MutableMap to one type
        // before FIR has a chance to select either declaration.
        foreach (var group in declarations
            .Where(declaration => declaration.Package != null)
            .GroupBy(declaration => (declaration.Package, declaration.SourceName, declaration.Sig)))
        {
            var owners = group.Select(declaration => declaration.Owner).Distinct(StringComparer.Ordinal).ToArray();
            var ids = group.Select(declaration => declaration.Id).Distinct(StringComparer.Ordinal).ToArray();
            if (owners.Length < 2 || ids.Length < 2) continue;
            foreach (var id in ids) carrierIds.Add(id);
        }

        displacedNames ??= new Dictionary<string, string>(StringComparer.Ordinal);
        string NameOf(NameAllocationRow d) => d.Id == null ? d.Name : physicalById[d.Id];
        void Displace(string id, string name)
        {
            physicalById[id] = name;
            displacedNames[id] = name;
        }
        // Resolve accessor/function spelling conflicts only after erasure. A
        // separate override or explicit name is a contract, not an overload to
        // silently rename. The final check still rejects irreconcilable contracts.
        var rowsByOwner = allDeclarations.GroupBy(d => d.Owner).ToDictionary(g => g.Key, g => g.ToArray());
        var byId = declarations.ToLookup(d => d.Id);
        // A C# extension marker and its implementation wrapper expose the
        // same member; use its source accessor role even on a physical-only copy.
        NameAllocationRow SourceOf(NameAllocationRow d) =>
            d.Id != null && d.Generated ? byId[AllocationIdentity(d.Id)].FirstOrDefault() ?? d : d;
        var completed = new HashSet<string>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        void AllocateOwner(string owner)
        {
            if (completed.Contains(owner)) return;
            if (!visiting.Add(owner)) throw new InvalidOperationException($"Cyclic override name allocation for '{owner}'");
            var rows = rowsByOwner[owner];
            var baseBound = new HashSet<string>(StringComparer.Ordinal);
            int AllocationPriority(NameAllocationRow d) => d.FixedGeneratedName || d.Id == null || d.HasBaseSlot || baseBound.Contains(d.Id)
                || d.ExplicitName != null ? 2 : d.HasInterfaceSlot || d.GeneratedPropertySurface
                    || d.Generated && SourceOf(d).Accessor != null ? 1 : 0;
            // An object expression has a generated owner but user-authored overrides.
            foreach (var d in rows.Where(d => !d.FixedGeneratedName && d.Id != null && d.OverrideIds.Length != 0))
            {
                var ancestors = d.OverrideIds.SelectMany(id => byId[id]).Where(a => a.Owner != owner).ToArray();
                foreach (var a in ancestors) AllocateOwner(a.Owner);
                var classSlots = ancestors.Where(a => !a.InterfaceOwner).ToArray();
                if (classSlots.Length != 0) baseBound.Add(d.Id);
                else if (!d.HasBaseSlot && d.ExplicitName == null && !d.IndependentName && refs != null
                    && (d.Accessor != null || d.Name == d.SourceName))
                {
                    foreach (var id in d.OverrideIds)
                    {
                        if (byId.Contains(id) || !refs.TryDeclarationSignatureSlot(id, out var slot, requireOverridable: true)
                            || slot.IsInterface || slot.SignatureAllocated) continue;
                        baseBound.Add(d.Id);
                        if (d.Name != slot.Name) Displace(d.Id, slot.Name);
                        break;
                    }
                }
                // Do not leave a derived ReuseSlot method on its old name: it
                // could silently override the sibling that retained that name.
                var inherited = (classSlots.Length == 0 ? ancestors : classSlots)
                    .Where(a => displacedNames.ContainsKey(a.Id) && a.Name == d.Name)
                    .Select(NameOf).Distinct(StringComparer.Ordinal).ToArray();
                if (inherited.Length == 1 && !d.HasBaseSlot && d.ExplicitName == null)
                    Displace(d.Id, inherited[0]);
            }
            // A class's System.Object virtual spellings belong to its kotlin.Any overrides. Any other instance member
            // with an Object slot's name and CLR signature would hide that virtual (and collide with a subclass's
            // override), so it is displaced like any colliding allocatable member; a fixed one is left to validation.
            foreach (var d in rows.Where(d => d.Id != null && !d.ObjectOverride && !d.InterfaceOwner && !d.IsStatic
                         && IsObjectSlotSignature(NameOf(d), d.Sig, refs)))
            {
                if (AllocationPriority(d) == 2) continue;
                Displace(d.Id, "fun<" + NameOf(d) + ">" + StableSuffix(AllocationIdentity(d.Id)));
                carrierIds.Add(d.Id);
            }
            var occupied = rows.Select(d => (Name: NameOf(d), d.Sig)).ToHashSet();
            foreach (var group in rows.GroupBy(d => (Name: NameOf(d), d.Sig)).Where(g => g.Skip(1).Any())
                         .OrderBy(g => g.Key.Name, StringComparer.Ordinal).ThenBy(g => g.Key.Sig, StringComparer.Ordinal))
            {
                var members = group.DistinctBy(d => d.Generated ? (d.Owner, d.Id, d.Name) : (d.Owner, d.Id, d.SourceName)).ToArray();
                int Priority(NameAllocationRow d) => AllocationPriority(d);
                var ordered = members.OrderByDescending(Priority).ThenBy(d => d.Accessor != null)
                    .ThenBy(d => d.Id, StringComparer.Ordinal).ToArray();
                foreach (var move in ordered.Skip(1))
                {
                    if (Priority(move) == 2) continue;
                    var source = SourceOf(move);
                    var stem = source.Accessor != null
                        ? "prop_" + source.Accessor + "<" + source.Property + ">"
                        : "fun<" + move.Name + ">" + StableSuffix(AllocationIdentity(move.Id));
                    var name = stem;
                    for (var n = 1; !occupied.Add((name, move.Sig)); n++) name = stem + "$" + n;
                    Displace(move.Id, name);
                    carrierIds.Add(move.Id);
                }
            }
            visiting.Remove(owner);
            completed.Add(owner);
        }
        foreach (var owner in rowsByOwner.Keys) AllocateOwner(owner);
        var finalDeclarations = allDeclarations.Select(declaration =>
        {
            var finalName = declaration.Id != null
                ? physicalById.TryGetValue(declaration.Id, out var allocated)
                    ? allocated
                    : throw new InvalidOperationException(
                        $"bir2cir: declaration identity '{declaration.Id}' has no physical allocation")
                : declaration.Name;
            return (Declaration: declaration, FinalName: finalName);
        });
        var collisionDiagnostics = new List<string>();
        foreach (var collision in finalDeclarations
            .GroupBy(candidate => (candidate.Declaration.Owner, candidate.FinalName, candidate.Declaration.Sig)))
        {
            // Shared synthesized types are projected into each per-file collision root and hoisted/deduplicated later.
            // Count that repeated generated declaration once, while retaining every independently authored method.
            var collisionCandidates = collision.Where(candidate => !candidate.Declaration.Generated)
                .Concat(collision.Where(candidate => candidate.Declaration.Generated).Take(1))
                .ToArray();
            if (collisionCandidates.Length < 2) continue;
            var parts = collision.Key.Sig.Split('|', 2);
            var arity = parts[0];
            var parameters = parts.Length == 2 ? parts[1] : "";
            var declarationsText = string.Join(", ", collisionCandidates.Select(candidate =>
                candidate.Declaration.Generated
                    ? $"compiler-generated '{candidate.Declaration.Name}'"
                    : $"Kotlin declaration '{candidate.Declaration.SourceName}'" +
                      (candidate.Declaration.Id == null ? " (open/override family)" : "")));
            collisionDiagnostics.Add(
                $"CLR physical signature collision at " +
                $"'{collision.Key.Owner}.{collision.Key.FinalName}' (generic arity {arity}; parameters [{parameters}]): " +
                $"{declarationsText}. Assign a distinct @ClrName to an independently allocatable user declaration; " +
                "fixed slots and explicit names cannot be silently renamed");
        }
        if (collisionDiagnostics.Count != 0)
            throw new InvalidOperationException(
                "bir2cir: unresolved CLR physical signature collisions:" + Environment.NewLine +
                string.Join(Environment.NewLine, collisionDiagnostics));
        semanticCarrierIds = carrierIds;
        return physicalById;
    }

    // The CLR signatures of System.Object's overridable virtuals, in either nullability of the Kotlin spelling.
    static bool IsObjectSlotSignature(string name, string signature, ReferenceMetadataIndex refs)
    {
        string Signature(TypeNode result, params TypeNode[] parameters) => PhysicalSignature(0, parameters, result, refs);
        var any = new TypeNode.Fqn("kotlin.Any");
        return name switch {
            "ToString" => signature == Signature(new TypeNode.Fqn("kotlin.String"))
                || signature == Signature(new TypeNode.Fqn("System.String")),
            "GetHashCode" => signature == Signature(new TypeNode.Fqn("kotlin.Int"))
                || signature == Signature(new TypeNode.Fqn("System.Int32")),
            "Equals" => signature == Signature(new TypeNode.Fqn("kotlin.Boolean"), new TypeNode.Nullable(any))
                || signature == Signature(new TypeNode.Fqn("kotlin.Boolean"), any)
                || signature == Signature(new TypeNode.Fqn("System.Boolean"), new TypeNode.Fqn("System.Object")),
            _ => false,
        };
    }
}
