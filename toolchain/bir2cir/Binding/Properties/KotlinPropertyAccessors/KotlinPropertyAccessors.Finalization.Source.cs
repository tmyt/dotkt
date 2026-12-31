using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinPropertyAccessors
{
    // A PropertyDef has a metadata identity independent of its MethodDefs.
    // Allocate it only after exact method naming, keeping source association
    // in the metadata carrier rather than parsing an allocated physical name.
    // Pass-local scalar rows over exact property/accessor occurrences. They do
    // not select methods or admit a second declaration catalog.
    sealed record FinalAccessor(string Name, string Role, string Identity, string ExplicitName,
        Action<string, string, string> StampCarrier);
    sealed record FinalProperty(Func<string> Name, Action<string> Rename, string Association, string Signature,
        FinalAccessor[] Accessors);

    internal static void FinalizePhysicalProperties(IReadOnlyList<BirFileDeclaration> roots,
        IReadOnlyDictionary<string, string> displacedNames = null, ReferenceMetadataIndex refs = null,
        Action<BirGraphValue, IReadOnlyList<BirPropertyDeclaration>> retire = null,
        ClrGenericScalarFacades surface = null)
    {
        // Resolve associations in each actual file before combining file facades.
        foreach (var owners in roots.GroupBy(root => root.FileClass.OrDefault() ?? "<file>"))
            FinalizeOwners(owners.Cast<BirGraphValue>().ToArray());
        foreach (var root in roots) Walk(root, allocateOwner: false);

        void FinalizeOwners(IReadOnlyList<BirGraphValue> owners)
        {
            var rows = new List<FinalProperty>();
            var properties = new List<BirPropertyDeclaration>();
            foreach (var owner in owners)
            {
                var (methods, owned) = owner switch {
                    BirFileDeclaration file => (file.Methods.OrEmpty(), file.Properties.OrEmpty()),
                    IBirTypeDeclaration type => (type.Methods.OrEmpty(), type.Properties.OrEmpty()),
                    _ => (Array.Empty<BirFunctionDeclaration>(), Array.Empty<BirPropertyDeclaration>()),
                };
                var removed = new List<BirPropertyDeclaration>();
                foreach (var property in owned)
                {
                    // Earlier allocation retires actual unsupported source rows.
                    // As in the old finalizer, this refresh never detaches a row
                    // even if an accessor is method-generic.
                    properties.Add(property);
                    if (!property.KotlinAccessors.HasValue) continue;
                    var (_, get, set, getterPrecedesSetter) = AllocateProperty(property, methods);
                    // Interface and override lowering may specialize the physical value
                    // slot after property allocation. Its selected accessor owns the
                    // final signature; KotlinType remains the source contract.
                    // A getter overriding a native slot and an independent Kotlin
                    // setter can have distinct value representations. Keep their
                    // Kotlin association, not a mismatched CLI MethodSemantics pair.
                    if (get != null && set != null && refs != null
                        && DeclarationIdentityBinding.PhysicalPropertyTypeSignature(get.Ret.Value, refs)
                            != DeclarationIdentityBinding.PhysicalPropertyTypeSignature(set.Params.Value[^1].Type.Value, refs))
                    {
                        AllocateProperty(property, methods, methodsOnly: true);
                        removed.Add(property);
                        continue;
                    }
                    // Keep the selected Kotlin accessors for source attribution.
                    // A CLR pair, if needed, forwards to these exact definitions.
                    var (read, write) = surface?.Property(owner, property, get, set, refs) ?? (get, set);
                    if (!ReferenceEquals(read, get) || !ReferenceEquals(write, set))
                        AllocateProperty(property, methods, methodsOnly: true);
                    property.Type = BirGraphValue.CopyType(read != null ? read.Ret.Value : write.Params.Value[^1].Type.Value);
                    property.SelectedPropertyAccessors = new(read == null ? null : RuntimeMethodDefinitions.IdentityOf(read),
                        write == null ? null : RuntimeMethodDefinitions.IdentityOf(write));
                    rows.Add(new(() => property.Name.OrDefault(), name => property.Name = name,
                        property.PropertyAssociation.Value, FinalPropertySignature(property, refs),
                        set == null ? [Accessor(get, "get")] : get == null ? [Accessor(set, "set")]
                            : getterPrecedesSetter ? [Accessor(get, "get"), Accessor(set, "set")]
                            : [Accessor(set, "set"), Accessor(get, "get")]));
                }
                if (removed.Count != 0)
                {
                    retire(owner, removed);
                    var survivors = owned.Except(removed, ReferenceEqualityComparer.Instance).Cast<BirPropertyDeclaration>().ToArray();
                    if (owner is BirFileDeclaration file) file.Properties = survivors;
                    else ((IBirTypeDeclaration)owner).Properties = survivors;
                }
            }
            AllocateFinalPropertyNames(rows, displacedNames);
            foreach (var property in properties) { property.KotlinAccessors = default; property.PropertyAssociation = default; }
        }

        FinalAccessor Accessor(BirFunctionDeclaration method, string role) => new(
            surface?.PublicPropertyAccessorName(method) ?? method.Name.OrDefault(),
            role, method.DeclarationId.OrDefault(), method.ExplicitClrName.OrDefault(),
            (name, kind, key) => method.KotlinPropertyAccessorCarrier = (method.KotlinPropertyAccessorCarrier.OrDefault() ?? new()) with {
                Name = name, Kind = kind, Association = key,
            });

        void Walk(BirGraphValue node, bool allocateOwner = true)
        {
            if (node == null || node is IBirExecutablePayload) return;
            if (allocateOwner && node is BirFileDeclaration or IBirTypeDeclaration) FinalizeOwners(new[] { node });
            node.VisitOwnChildSlots((_, role, slot) => {
                if (role != BirGenericFrameRole.FrozenSourceFact) Walk(slot.Value);
            });
            node.ConsumeFinalPropertyFacts(HasIdentity);
        }
    }

    static string FinalPropertySignature(BirPropertyDeclaration property, ReferenceMetadataIndex refs)
    {
        var type = property.Type.OrDefault() ?? throw new InvalidOperationException("Kotlin property record has no physical type");
        var parameters = property.IndexParameters.OrDefault()
            ?? throw new InvalidOperationException("Kotlin property record has no physical index signature");
        return FinalPropertySignature(type, parameters, refs);
    }

    static string FinalPropertySignature(TypeNode type, IEnumerable<TypeNode> parameters, ReferenceMetadataIndex refs) =>
        DeclarationIdentityBinding.PhysicalPropertyTypeSignature(type, refs) + "|" + string.Join(";", parameters.Select(parameter =>
            DeclarationIdentityBinding.PhysicalPropertyTypeSignature(parameter
                ?? throw new InvalidOperationException("Kotlin property record has an untyped physical index parameter"), refs)));

    static bool HasPropertyDeclarationIdentity(FinalProperty property)
    {
        var ids = property.Accessors.Select(method => method.Identity).Where(id => id != null).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return false;
        // Preserve the exact getter/sole-setter representative rule (including
        // its uniqueness requirement); identities authorize, never name-mangle.
        var getter = property.Accessors.SingleOrDefault(method => method.Role == "get");
        _ = getter?.Identity ?? ids[0];
        return true;
    }

    // A getter controls the Property name even when the explicitly named or
    // displaced setter appears first. A setter-only projection uses its setter.
    static FinalAccessor NamingAccessor(FinalProperty property) =>
        property.Accessors.SingleOrDefault(method => method.Role == "get")
            ?? property.Accessors.SingleOrDefault(method => method.Role == "set");

    static void AllocateFinalPropertyNames(IReadOnlyList<FinalProperty> properties,
        IReadOnlyDictionary<string, string> displacedNames = null)
    {
        foreach (var group in properties.GroupBy(property =>
            (Name: property.Name() ?? throw new InvalidOperationException("property has no name"), property.Signature)))
        {
            var colliding = group.ToArray();
            if (colliding.Length < 2) continue;
            var allocation = colliding.Select(property => (Property: property,
                HasDeclarationId: HasPropertyDeclarationIdentity(property), NamingAccessor: NamingAccessor(property),
                IsBridge: property.Association.StartsWith("dotkt$bridge$property$", StringComparison.Ordinal))).ToArray();
            var unidentified = allocation.Where(candidate => !candidate.HasDeclarationId && !candidate.IsBridge).ToArray();
            if (unidentified.Length > 1)
                throw new InvalidOperationException($"Kotlin properties named '{group.Key.Name}' with physical signature '{group.Key.Signature}' "
                    + "collide without frontend declaration identity: " + string.Join(", ", unidentified.Select(candidate => candidate.Property.Association)));
            foreach (var candidate in allocation)
            {
                var property = candidate.Property;
                if (candidate.HasDeclarationId)
                    foreach (var method in property.Accessors)
                    {
                        var role = method.Role ?? throw new InvalidOperationException($"Kotlin property association '{property.Association}' has an accessor without a role");
                        // A physical rename does not change the source
                        // association or the selected event behind the accessor.
                        method.StampCarrier(group.Key.Name, role, property.Association);
                    }
                if (candidate.NamingAccessor is { ExplicitName: not null } named) property.Rename(named.Name);
                else if (candidate.IsBridge) property.Rename(group.Key.Name + "$bridge$" + DeclarationIdentityBinding.StableSuffix(property.Association));
                else if (candidate.NamingAccessor is { Identity: { } id } moved
                    && displacedNames?.ContainsKey(id) == true)
                    property.Rename(moved.Name);
            }
            var remaining = allocation.GroupBy(candidate => candidate.Property.Name()
                    ?? throw new InvalidOperationException("property has no physical name")).Where(names => names.Count() > 1).ToArray();
            if (remaining.Length != 0)
                throw new InvalidOperationException($"bir2cir: CLR physical property signature collision for '{group.Key.Name}' "
                    + $"with signature '{group.Key.Signature}': " + string.Join(", ", remaining.Select(names => $"'{names.Key}'"))
                    + ". Assign distinct @get:ClrName values (and @set:ClrName values for colliding setters); automatic hash suffixes are not used");
        }
        var cross = properties.GroupBy(property => (Name: property.Name()
                ?? throw new InvalidOperationException("property has no final physical name"), property.Signature)).Where(group => group.Count() > 1).ToArray();
        if (cross.Length != 0)
            throw new InvalidOperationException("bir2cir: final CLR PropertyDef identities collide after explicit accessor naming: "
                + string.Join(", ", cross.Select(group => $"'{group.Key.Name}' with signature '{group.Key.Signature}'"))
                + ". Assign distinct @get:ClrName values; automatic hash suffixes are not used");
    }
}
