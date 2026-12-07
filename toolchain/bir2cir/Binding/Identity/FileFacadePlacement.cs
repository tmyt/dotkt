using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static class FileFacadePlacement
{
    const string FileOwnerTag = "<file-facade>:";

    // The tagged root FileClass declares a distinct source owner. Allocate a
    // CLR name once per facade group before capturing the module's source scopes.
    internal static void Apply(IReadOnlyList<BirFileDeclaration> roots)
    {
        if (!roots.Any(root => root.FileClass.OrDefault()?.StartsWith(FileOwnerTag, StringComparison.Ordinal) == true)) return;
        var groups = roots.Select(root => root.FileClass.OrDefault()).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var occupied = roots.SelectMany(root => root.Types.OrEmpty()).Select(type => type.Name.OrDefault()).OfType<string>()
            .Concat(groups).ToHashSet(StringComparer.Ordinal);
        var physical = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in groups.Where(name => name.StartsWith(FileOwnerTag, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var candidate = group[FileOwnerTag.Length..] + "_DotKtFile";
            while (!occupied.Add(candidate)) candidate += "_";
            physical.Add(group, candidate);
        }
        OptionalField<string> Owner(OptionalField<string> name) =>
            name.HasValue && physical.TryGetValue(name.Value, out var target) ? OptionalField<string>.Of(target) : name;

        foreach (var root in roots)
            Walk(root);

        void Walk(BirGraphValue node)
        {
            if (node is BirAttribute attribute && attribute.Attr.OrDefault() is TypeNode.Fqn { Name: DefaultBirCarrier.AttributeName })
            {
                DefaultBirCarrier.Rewrite(attribute, body => { Walk((BirGraphValue)body); return body; });
                return;
            }
            switch (node)
            {
                case BirFileDeclaration file: file.FileClass = Owner(file.FileClass); break;
                case IBirTypeDeclaration type:
                    type.SemanticOwner = Owner(type.SemanticOwner);
                    type.NestedIn = Owner(type.NestedIn);
                    break;
                case BirFunctionDeclaration method: method.SemanticOwner = Owner(method.SemanticOwner); break;
                case BirClosureDefinition closure: closure.SemanticOwner = Owner(closure.SemanticOwner); break;
                case BirCallInline inline: inline.SemanticOwner = Owner(inline.SemanticOwner); break;
                case BirCallEvaluation call: call.SemanticOwner = Owner(call.SemanticOwner); break;
            }
            node.RewriteTypeFieldsInPlace(type => SourceDeclarationSignature.RewriteType(type, classifier =>
                classifier.DeclarationAssembly == null && classifier.ProducerRelative == null
                    && physical.TryGetValue(classifier.Name, out var target)
                    ? classifier with { Name = target } : classifier));
            node.VisitChildren(Walk);
        }
    }
}
