using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationIdentityBinding
{
    // A view of the existing collision projection, not a new source inventory.
    // Keep the MethodDef occurrence to read its final signature after allocation.
    sealed record NameAllocationRow(BirFunctionDeclaration Method, string Owner, string Package, string Id, string Name,
        string SourceName, string Sig, string ExplicitName, bool Generated, bool IndependentAlias,
        int MethodArity, int ParamCount, bool IsStatic, string Property, string Accessor,
        bool HasBaseSlot, bool NativeBaseSlot, bool HasInterfaceSlot, bool InterfaceOwner, string[] OverrideIds,
        bool FixedGeneratedName, bool GeneratedPropertySurface, bool ContinuationSlot, bool Private = false);

    internal static IReadOnlyDictionary<string, string> AllocatePhysicalNames(
        IReadOnlyList<BirFileDeclaration> physicalProjectionRoots,
        out IReadOnlySet<string> semanticCarrierIds, IDictionary<string, string> displacedNames = null,
        ReferenceMetadataIndex refs = null) =>
        new PhysicalNamePlan(physicalProjectionRoots, refs).Complete(out semanticCarrierIds, displacedNames);

    // Resolve the selected names before the signature allocator groups overloads.
    // Only the final collision step depends on the resulting physical signatures.
    internal sealed class PhysicalNamePlan
    {
        readonly List<NameAllocationRow> rows;
        readonly ReferenceMetadataIndex refs;
        readonly PublishedCallableShapes overloads;
        readonly Dictionary<string, ReferencedDeclarationSlot> referenced = new(StringComparer.Ordinal);
        internal IReadOnlyDictionary<string, string> PreferredNames { get; }
        readonly HashSet<string> authored = new(StringComparer.Ordinal);
        readonly HashSet<string> privateSources = new(StringComparer.Ordinal);

        // The Task and continuation entries belong to the same declaration.
        // Physical visibility may already have been promoted for inline access.
        static string Source(BirFunctionDeclaration method) =>
            method.LocalMethodDefinition?.GeneratedFrom is { Role: MethodRole.Continuation } link
                ? link.Source : method.DeclarationId.OrDefault();

        internal bool Authored(BirFunctionDeclaration method) =>
            method.DeclarationId.HasValue && authored.Contains(Source(method));

        internal bool Private(BirFunctionDeclaration method) =>
            (method.RoundtripCallableVisibility.OrDefault() ?? method.Vis.OrDefault()) == "private"
            || privateSources.Contains(Source(method));

        internal PhysicalNamePlan(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs,
            PublishedCallableShapes overloads = null)
        {
            this.refs = refs;
            this.overloads = overloads;
            rows = CollectNames(roots);
            foreach (var row in rows)
            {
                if (row.Id == null) continue;
                if (!row.Method.Generated.OrDefault()) authored.Add(row.Id);
                if ((row.Method.RoundtripCallableVisibility.OrDefault() ?? row.Method.Vis.OrDefault()) == "private")
                    privateSources.Add(row.Id);
            }
            PreferredNames = ResolvePreferredNames(rows, ReferencedSlot);
        }

        ReferencedDeclarationSlot ReferencedSlot(string id)
        {
            if (refs == null) return null;
            if (!referenced.TryGetValue(id, out var slot))
            {
                if (refs.TryDeclarationSignatureSlot(id, out slot, requireOverridable: true)
                    && refs.TryResolveClrOwner(refs.DeclarationOwner(id), out _, out _))
                    slot = null;
                // Name the public override from the exported CLR slot. The
                // original MethodDef remains the selected Kotlin contract.
                if (slot?.Reference is { } method && refs.GeneratedMember(method, MethodRole.ClrVirtual) is { } surface)
                    slot = slot with { Name = surface.Name };
                referenced.Add(id, slot);
            }
            return slot;
        }

        internal IReadOnlyDictionary<string, string> Complete(out IReadOnlySet<string> semanticCarrierIds,
            IDictionary<string, string> displacedNames, ClrGenericScalarFacades surfaces = null) =>
            AllocatePhysicalNamesCore(rows.Select(row => row with { Private = Private(row.Method), Sig = PhysicalSignature(row.MethodArity,
                row.Method.Params.OrEmpty().Select(parameter => parameter.Type.OrDefault()),
                row.Method.Ret.OrDefault(), refs) }).ToArray(), PreferredNames, ReferencedSlot,
                overloads, out semanticCarrierIds, displacedNames, surfaces);
    }

    static List<NameAllocationRow> CollectNames(IReadOnlyList<BirFileDeclaration> physicalProjectionRoots)
    {
        var rows = new List<NameAllocationRow>();
        void Methods(IEnumerable<BirFunctionDeclaration> methods, string owner, string package,
            bool generatedOwner, string ownerKind)
        {
            foreach (var method in methods)
                if (method.Name.OrDefault() is string name)
                {
                    var nativeBase = method.ObjectOverride.OrDefault() || method.PendingOverrideNativeKey.HasValue
                        || method.RequiresClrOverride.OrDefault() || DeclarationSignatureIdentity.HasSelectedClassSlot(method);
                    var continuationSlot = method.SourceCallableVirtual && !method.PhysicalSlotBridge.OrDefault()
                        && method.ExistentialCallable != ExistentialCallableRole.Forwarder
                        && method.LocalMethodDefinition?.GeneratedFrom is { Role: MethodRole.Continuation };
                    rows.Add(new(method, owner, package, method.DeclarationId.OrDefault(), name,
                        method.DeclarationSourceName.OrDefault() ?? name, null,
                        method.ExplicitClrName.OrDefault(), generatedOwner || method.Generated.OrDefault(),
                        method.IndependentAliasSlot.OrDefault(),
                        method.TypeParams.OrEmpty().Length, method.Params.OrEmpty().Length, method.Static.OrDefault(),
                        method.PropertyName.OrDefault(), method.PropertyAccessor.OrDefault(),
                        // A kotlin.Any override implements its System.Object virtual: that base slot owns the
                        // spelling, so a same-signature ordinary member is the one displaced.
                        nativeBase || method.ClrBaseImpls.OrEmpty().Length != 0, nativeBase,
                        method.ClrInterfaceImpls.OrEmpty().Length != 0 || method.Overrides.OrEmpty().Length != 0,
                        ownerKind == "interface", method.SignatureOverrideDeclarations.OrEmpty(),
                        method.Generated.OrDefault() && !method.ExtensionWrapper.OrDefault() && !method.IndependentAliasSlot.OrDefault()
                            && !continuationSlot && !IsInheritedAwaitProjection(method.DeclarationId.OrDefault())
                            && !method.GeneratedNameCanMove,
                        generatedOwner && (method.PropertyAccessor.HasValue || method.SpecialName.OrDefault()), continuationSlot));
                }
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
        return rows;
    }

    static bool InheritsName(NameAllocationRow row) =>
        !row.FixedGeneratedName && !row.IndependentAlias && row.Id != null && row.OverrideIds.Length != 0;

    static (string Name, bool ClassSlot) SelectedSlotName(NameAllocationRow row,
        ILookup<string, NameAllocationRow> byId, Func<NameAllocationRow, string> nameOf,
        Func<string, ReferencedDeclarationSlot> referencedSlot)
    {
        var slots = new List<(string Name, bool InterfaceOwner, bool Renamed)>();
        foreach (var id in row.OverrideIds)
        {
            if (id == null) continue;
            if (byId.Contains(id))
            {
                foreach (var ancestor in byId[id].Where(a => a.Owner != row.Owner))
                {
                    var name = nameOf(ancestor);
                    slots.Add((name, ancestor.InterfaceOwner,
                        row.ContinuationSlot ? name != row.Name : ancestor.Name == row.Name && name != ancestor.Name));
                }
            }
            else if (!row.NativeBaseSlot && referencedSlot(id) is {} slot)
                slots.Add((slot.Name, slot.IsInterface,
                    (row.ContinuationSlot || row.Accessor != null || row.Name == row.SourceName) && slot.Name != row.Name));
        }
        var classSlot = slots.Any(slot => !slot.InterfaceOwner);
        if (row.NativeBaseSlot || row.ExplicitName != null) return (null, classSlot);
        // Reuse the selected class slot. Interface-only slots may agree on a
        // spelling or retain distinct spellings through their exact MethodImpls.
        var selected = slots.Where(slot => !classSlot || !slot.InterfaceOwner).ToArray();
        var inherited = selected.Select(slot => slot.Name).Distinct(StringComparer.Ordinal).ToArray();
        return (inherited.Length == 1 && selected.Any(slot => slot.Renamed) ? inherited[0] : null, classSlot);
    }

    static IReadOnlyDictionary<string, string> ResolvePreferredNames(IReadOnlyList<NameAllocationRow> allDeclarations,
        Func<string, ReferencedDeclarationSlot> referencedSlot)
    {
        var declarations = allDeclarations.Where(declaration => declaration.Id != null).ToArray();
        foreach (var declaration in allDeclarations.Where(declaration => declaration.ExplicitName != null))
        {
            ValidateExplicitName(declaration.ExplicitName, declaration.Owner, declaration.SourceName);
            if (declaration.Id == null || (!declaration.IndependentAlias &&
                (declaration.OverrideIds.Length != 0 || declaration.HasBaseSlot || declaration.HasInterfaceSlot)))
                throw new InvalidOperationException(
                    $"bir2cir: @ClrName/@JvmName on '{declaration.Owner}.{declaration.SourceName}': only the declaration introducing the slot may name it");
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

        var byId = declarations.ToLookup(declaration => declaration.Id);
        var preferred = new Dictionary<NameAllocationRow, string>();
        var selecting = new HashSet<NameAllocationRow>();
        string SelectName(NameAllocationRow row)
        {
            if (preferred.TryGetValue(row, out var name)) return name;
            if (!selecting.Add(row)) throw new InvalidOperationException($"Cyclic override name allocation for '{row.Id}'");
            name = InheritsName(row) ? SelectedSlotName(row, byId, SelectName, referencedSlot).Name : null;
            selecting.Remove(row);
            return preferred[row] = name ?? AllocatedName(row);
        }
        var candidatesById = declarations
            .Select(declaration => (declaration.Id, Name: SelectName(declaration)))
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
        // An existential slot retaining the source spelling follows that MethodDef's preferred name.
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
        return physicalById;
    }

    static IReadOnlyDictionary<string, string> AllocatePhysicalNamesCore(
        IReadOnlyList<NameAllocationRow> allDeclarations, IReadOnlyDictionary<string, string> preferredNames,
        Func<string, ReferencedDeclarationSlot> referencedSlot, PublishedCallableShapes overloads, out IReadOnlySet<string> semanticCarrierIds,
        IDictionary<string, string> displacedNames, ClrGenericScalarFacades surfaces)
    {
        var declarations = allDeclarations.Where(declaration => declaration.Id != null).ToArray();
        var physicalById = new Dictionary<string, string>(preferredNames, StringComparer.Ordinal);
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
        foreach (var declaration in declarations)
            if (NameOf(declaration) != declaration.Name)
                displacedNames[declaration.Id] = NameOf(declaration);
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
            // An object expression has a generated owner but user-authored overrides.
            foreach (var d in rows.Where(InheritsName))
            {
                var ancestors = d.OverrideIds.SelectMany(id => byId[id]).Where(a => a.Owner != owner).ToArray();
                foreach (var a in ancestors) AllocateOwner(a.Owner);
                var (inherited, hasClassSlot) = SelectedSlotName(d, byId, NameOf, referencedSlot);
                if (hasClassSlot) baseBound.Add(d.Id);
                if (inherited != null && inherited != NameOf(d)) Displace(d.Id, inherited);
            }
            var occupied = rows.Select(d => (Name: NameOf(d), d.Sig)).ToHashSet();
            // The projected entry and its CLR customization point are born
            // after physical binding. Reserve their stems here, while a
            // private declaration and all its uses can still move by ID.
            var roles = new HashSet<string>(StringComparer.Ordinal);
            var exported = new HashSet<(string Name, int Arity, int Count)>();
            foreach (var row in rows.Where(d => !d.Private))
            {
                // A CLR entry drops the Kotlin-only operands. Reserve its source
                // family before a private sibling can hide it or its core.
                if (row.Id != null && surfaces?.SurfaceShape(row.Id) is { } shape)
                {
                    exported.Add((NameOf(row), shape.Arity, shape.Count));
                    roles.Add(ClrGenericScalarFacades.KotlinName(NameOf(row)));
                    roles.Add(ClrGenericScalarFacades.BaseName(NameOf(row)));
                }
                if (row.MethodArity == 0) continue;
                roles.Add(ProjectedCallableEntries.ProjectedName(NameOf(row)));
                if (row.Method.SourceCallableVirtual) roles.Add(ProjectedCallableEntries.MaterialCoreName(NameOf(row)));
            }
            string DisplacementStem(NameAllocationRow move)
            {
                var source = SourceOf(move);
                // Physical selection still uses the exact declaration ID. A
                // published displacement names the former callable contract,
                // so the implementation selected by a version forwarder
                // cannot affect it.
                string Suffix() => !move.Private && !source.Method.Generated.OrDefault() &&
                    overloads?.FindMethod(source.Method) is { } published
                    ? published.Suffix("displaced", source.Owner)
                    : StableSuffix(AllocationIdentity(move.Id));
                return source.Accessor != null
                    ? "prop_" + source.Accessor + "<" + source.Property + ">"
                    : "fun<" + move.Name + ">" + Suffix();
            }
            void Move(NameAllocationRow move)
            {
                var stem = DisplacementStem(move);
                var name = stem;
                for (var n = 1; !occupied.Add((name, move.Sig)); n++) name = stem + "$" + n;
                Displace(move.Id, name);
                carrierIds.Add(move.Id);
            }
            foreach (var row in rows)
                if (row.Private && row.Id != null && !row.Generated && row.ExplicitName == null &&
                    !row.HasBaseSlot && !row.HasInterfaceSlot && !baseBound.Contains(row.Id) &&
                    (roles.Contains(NameOf(row)) || exported.Contains((NameOf(row), row.MethodArity, row.ParamCount)))) Move(row);
            foreach (var group in rows.GroupBy(d => (Name: NameOf(d), d.Sig)).Where(g => g.Skip(1).Any())
                         .OrderBy(g => g.Key.Name, StringComparer.Ordinal).ThenBy(g => g.Key.Sig, StringComparer.Ordinal))
            {
                var members = group.DistinctBy(d => d.Generated ? (d.Owner, d.Id, d.Name) : (d.Owner, d.Id, d.SourceName)).ToArray();
                int Priority(NameAllocationRow d) => d.FixedGeneratedName || d.Id == null || d.HasBaseSlot || baseBound.Contains(d.Id)
                    || d.ExplicitName != null ? 2 : d.HasInterfaceSlot || d.GeneratedPropertySurface
                        || d.Generated && SourceOf(d).Accessor != null ? 1 : d.Method.GeneratedNameCanMove ? -1 : 0;
                var ordered = members.OrderByDescending(d => Priority(d) == 2)
                    .ThenBy(d => d.Private)
                    .ThenByDescending(Priority)
                    .ThenBy(d => d.Accessor != null)
                    .ThenBy(d => d.Id, StringComparer.Ordinal).ToArray();
                if (members.Any(d => d.Method.VersionOverload.HasValue))
                {
                    // A fixed reservation gives movable declarations their
                    // independent displaced linkage. Otherwise neither former
                    // claimant can cede the plain slot based on a target ID.
                    var reserved = Priority(ordered[0]) == 2;
                    foreach (var claims in members.Where(d => d.Id != null && !d.Private && !d.Method.Generated.OrDefault()
                                 && !d.Method.FakeOverride.OrDefault())
                                 .GroupBy(d => (d.IsStatic, Name: reserved && Priority(d) != 2 ? DisplacementStem(d) : group.Key.Name)))
                    {
                        if (!claims.Any(d => d.Method.VersionOverload.HasValue) || !claims.DistinctBy(d => d.Id).Skip(1).Any()) continue;
                        throw new InvalidOperationException($"bir2cir: overlapping historical CLR entry '{owner}.{claims.Key.Name}' " +
                            $"({group.Key.Sig}); a version forwarder and another published declaration claim the same slot");
                    }
                }
                foreach (var move in ordered.Skip(1))
                {
                    if (Priority(move) == 2) continue;
                    Move(move);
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

}
