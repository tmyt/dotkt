using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    static MemberPropertyAccessor AccessorMetadata(EventPropertySourceFacts facts) =>
        facts == null ? null : new(facts.Name.Value, facts.Kind.Value, facts.Association.Value,
            facts.SourceAssociation.OrDefault(), facts.Event.OrDefault(), facts.Inherited.OrDefault());

    // This index is over the final declarations to be emitted, after naming
    // and binding. It does not allocate another property or declaration ID.
    internal static IReadOnlyDictionary<BirFunctionDeclaration, MemberPropertyAccessor> ShortenedPropertyAccessors(
        IReadOnlyList<BirFileDeclaration> documents)
    {
        var result = new Dictionary<BirFunctionDeclaration, MemberPropertyAccessor>(ReferenceEqualityComparer.Instance);
        foreach (var owner in documents.Where(root => root.FileClass.HasValue).GroupBy(root => root.FileClass.Value, StringComparer.Ordinal))
            Reduce(owner.SelectMany(root => root.Methods.OrEmpty()), owner.SelectMany(root => root.Properties.OrEmpty()),
                owner.SelectMany(root => root.Fields.OrEmpty()));
        foreach (var type in documents.SelectMany(root => root.Types.OrEmpty()))
            Reduce(type.Methods.OrEmpty(), type.Properties.OrEmpty(), type.Fields.OrEmpty());
        return result;

        void Reduce(IEnumerable<BirFunctionDeclaration> methods, IEnumerable<BirPropertyDeclaration> properties,
            IEnumerable<BirFieldDeclaration> fields)
        {
            var accessors = methods.Where(method => method.KotlinPropertyAccessorCarrier.HasValue).ToArray();
            if (accessors.Length == 0) return;
            var byName = methods.ToLookup(method => method.Name.OrDefault(), StringComparer.Ordinal);
            var byAssociation = accessors.ToLookup(method => method.KotlinPropertyAccessorCarrier.Value.Association.OrDefault(),
                StringComparer.Ordinal);
            var referencedAssociations = accessors.Select(method => method.KotlinPropertyAccessorCarrier.Value.SourceAssociation.OrDefault())
                .Where(key => key != null).ToHashSet(StringComparer.Ordinal);
            var fieldsByName = fields.Select(field => field.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
            var edges = new Dictionary<BirFunctionDeclaration, (BirPropertyDeclaration Row, string Role, BirFunctionDeclaration Sibling)?>(ReferenceEqualityComparer.Instance);
            foreach (var property in properties)
            {
                var getter = AccessorFor(byName[property.Get.OrDefault()], property, true);
                var setter = AccessorFor(byName[property.Set.OrDefault()], property, false);
                Add(getter, setter, property, "get");
                Add(setter, getter, property, "set");
            }

            foreach (var method in accessors)
            {
                var facts = AccessorMetadata(method.KotlinPropertyAccessorCarrier.Value);
                if (edges.GetValueOrDefault(method) is not { } edge || facts.Kind != edge.Role) continue;
                var siblingKey = edge.Sibling?.KotlinPropertyAccessorCarrier.OrDefault()?.Association.OrDefault();
                var sameGroup = (siblingKey == null || siblingKey == facts.Association) &&
                    byAssociation[facts.Association].All(candidate => ReferenceEquals(candidate, method) ||
                        ReferenceEquals(candidate, edge.Sibling));
                var nativeName = edge.Row.Name.Value;
                var customField = fieldsByName.Contains(nativeName) && (edge.Role == "get"
                    ? method.Params.OrEmpty().Length == 0 : method.Params.OrEmpty().Length == 1);
                // MethodImpl can expose an independent interface view, even
                // when its body has a native Property row. For a source
                // accessor previously selected as this interface body's
                // Kotlin declaration, retain the association that tells the
                // importer not to project an extra interface declaration.
                var selectedInterfaceBody = !method.Generated.OrDefault() && method.ClrInterfaceImpls.OrEmpty().Length != 0;
                var delta = facts with {
                    Name = facts.Name == nativeName ? null : facts.Name, Kind = null,
                    Association = sameGroup && !customField && !selectedInterfaceBody && !referencedAssociations.Contains(facts.Association)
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
}
