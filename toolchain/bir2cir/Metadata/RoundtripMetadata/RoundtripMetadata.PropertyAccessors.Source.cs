using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using Signature = DotKt.Toolchain.RawSignatureTypeProvider<object>;

static partial class RoundtripMetadata
{
    static MemberPropertyAccessor AccessorMetadata(EventPropertySourceFacts facts) =>
        facts == null ? null : new(facts.Name.Value, facts.Kind.Value, facts.Association.Value,
            facts.SourceAssociation.OrDefault(), facts.EventAdderId.OrDefault(), facts.Inherited.OrDefault(),
            facts.InheritedEventAdderKey.OrDefault() is { } key
                ? new DefinitionOperand(Signature.IsDefinitionReference(key) ? Signature.SelectedDefinition(key) : key)
                : null);

    // This index is over the final declarations to be emitted, after naming
    // and binding. It does not allocate another property or declaration ID.
    internal static IReadOnlyDictionary<BirFunctionDeclaration, MemberPropertyAccessor> ShortenedPropertyAccessors(
        IReadOnlyList<BirFileDeclaration> documents, Dictionary<BirFunctionDeclaration, string> nativeNames = null)
    {
        var result = new Dictionary<BirFunctionDeclaration, MemberPropertyAccessor>(ReferenceEqualityComparer.Instance);
        foreach (var owner in documents.Where(root => root.FileClass.HasValue).GroupBy(root => root.FileClass.Value, StringComparer.Ordinal))
            Reduce(owner.SelectMany(root => root.Methods.OrEmpty()), owner.SelectMany(root => root.Properties.OrEmpty()));
        foreach (var type in documents.SelectMany(root => root.Types.OrEmpty()))
            Reduce(type.Methods.OrEmpty(), type.Properties.OrEmpty());
        return result;

        void Reduce(IEnumerable<BirFunctionDeclaration> methods, IEnumerable<BirPropertyDeclaration> properties)
        {
            var accessors = methods.Where(method => method.KotlinPropertyAccessorCarrier.HasValue).ToArray();
            if (accessors.Length == 0 && nativeNames == null) return;
            var definitions = AccessorDefinitions(methods);
            var byAssociation = accessors.ToLookup(method => method.KotlinPropertyAccessorCarrier.Value.Association.OrDefault(),
                StringComparer.Ordinal);
            var referencedAssociations = accessors.Select(method => method.KotlinPropertyAccessorCarrier.Value.SourceAssociation.OrDefault())
                .Where(key => key != null).ToHashSet(StringComparer.Ordinal);
            var edges = new Dictionary<BirFunctionDeclaration, (BirPropertyDeclaration Row, string Role, BirFunctionDeclaration Sibling)?>(ReferenceEqualityComparer.Instance);
            foreach (var property in properties)
            {
                var getter = AccessorFor(definitions, property, true);
                var setter = AccessorFor(definitions, property, false);
                Add(getter, setter, property, "get");
                Add(setter, getter, property, "set");
            }

            if (nativeNames != null)
                foreach (var (method, edge) in edges)
                    if (edge.HasValue) nativeNames.Add(method, edge.Value.Row.Name.Value);

            foreach (var method in accessors)
            {
                var facts = AccessorMetadata(method.KotlinPropertyAccessorCarrier.Value);
                if (edges.GetValueOrDefault(method) is not { } edge) continue;
                if (facts.Kind != edge.Role)
                    throw new InvalidOperationException($"Kotlin property accessor '{method.Name.OrDefault()}' disagrees with its native role");
                var siblingKey = edge.Sibling?.KotlinPropertyAccessorCarrier.OrDefault()?.Association.OrDefault();
                var sameGroup = (siblingKey == null || siblingKey == facts.Association) &&
                    byAssociation[facts.Association].All(candidate => ReferenceEquals(candidate, method) ||
                        ReferenceEquals(candidate, edge.Sibling));
                var nativeName = edge.Row.Name.Value;
                // MethodImpl can expose an independent interface view, even
                // when its body has a native Property row. For a source
                // accessor previously selected as this interface body's
                // Kotlin declaration, retain the association that tells the
                // importer not to project an extra interface declaration.
                var selectedInterfaceBody = !method.Generated.OrDefault() && method.ClrInterfaceImpls.OrEmpty().Length != 0;
                var delta = facts with {
                    Name = facts.Name == nativeName ? null : facts.Name, Kind = null,
                    Association = sameGroup && !selectedInterfaceBody && !referencedAssociations.Contains(facts.Association)
                        ? null : facts.Association,
                };
                result.Add(method, delta == new MemberPropertyAccessor() ? null : delta);
            }

            void Add(BirFunctionDeclaration method, BirFunctionDeclaration sibling, BirPropertyDeclaration row, string role)
            {
                if (method != null && !edges.TryAdd(method, (row, role, sibling))) edges[method] = null;
            }
        }
    }

    static IReadOnlyDictionary<MethodDefinitionIdentity, BirFunctionDeclaration> AccessorDefinitions(
        IEnumerable<BirFunctionDeclaration> methods) => methods.Where(method => method.LocalMethodDefinition != null)
            .ToDictionary(method => method.LocalMethodDefinition);

    static BirFunctionDeclaration AccessorFor(IReadOnlyDictionary<MethodDefinitionIdentity, BirFunctionDeclaration> definitions,
        BirPropertyDeclaration property, bool get)
    {
        var accessors = property.SelectedPropertyAccessors
            ?? throw new InvalidOperationException("bir2cir: property metadata requires selected accessors");
        var identity = get ? accessors.Get : accessors.Set;
        return identity == null ? null : definitions[identity];
    }
}
