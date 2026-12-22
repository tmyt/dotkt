using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CollectionIdentityRecord
{
    internal static void RecordAliasedInterfaces(IEnumerable<BirFileDeclaration> files, ReferenceMetadataIndex references)
    {
        // Distinct Kotlin protocols can share a CLR definition. An explicit
        // native classifier path can also displace a Kotlin projection. A
        // plain TypeRef with no such path already states the native choice.
        var shared = references.Assemblies
            .SelectMany(assembly => assembly.DotKt.AliasesByTypeDef.Keys.Select(name =>
                new ReferenceTypeKey(assembly.Name, name)))
            .Where(key => references.TypeKindOf(key) == "interface")
            .GroupBy(references.AliasTypeKey)
            .Where(group => group.Key != null && group.Skip(1).Any())
            .SelectMany(group => group.Append(group.Key.Value)).ToHashSet();
        bool Replaced(TypeNode type) => type is TypeNode.Fqn edge
            && (edge.Assembly == null || edge.Classifier != null)
            && (edge.DeclarationAssembly != null || !references.IsLocalEmittedTypeName(edge.Name))
            && references.ReferenceTypeOf(edge, edge.Args?.Length ?? 0) is { } key && shared.Contains(key);
        foreach (var declaration in files.SelectMany(file => file.Types.OrEmpty()))
        {
            var node = (BirGraphValue)declaration;
            var facts = NullableRepresentationViews.TypeFacts(node) ?? SourceTypeFacts.Empty;
            var after = facts.Merge(null, declaration.Interfaces.OrEmpty(), null, Replaced);
            if (after != facts) NullableRepresentationViews.SetTypeFacts(node, after);
        }
    }

    internal static void RecordTypeEdges(BirFileDeclaration file)
    {
        foreach (var declaration in file.Types.OrEmpty())
        {
            var baseType = declaration.Base.OrDefault();
            if (baseType == null || !ContainsNestedReadonly(baseType)) baseType = null;
            bool Replaced(TypeNode type) => ContainsNestedReadonly(type)
                || type is TypeNode.Fqn { Name: "kotlin.collections.MutableCollection"
                    or "kotlin.collections.MutableList" or "kotlin.collections.MutableSet" };
            // This record owns only declared rows, not a captured-parameter
            // prefix or the independently frozen nullable companion frame.
            var bounds = new Dictionary<int, TypeNode[]>();
            var parameters = declaration.TypeParams.OrEmpty();
            for (var index = 0; index < parameters.Length; index++)
                if (parameters[index].Constraints.HasValue && parameters[index].Constraints.Value.Any(ContainsNestedReadonly))
                    bounds[index] = parameters[index].Constraints.Value.Select(BirGraphValue.CopyType).ToArray();
            var node = (BirGraphValue)declaration;
            var before = NullableRepresentationViews.TypeFacts(node);
            var after = (before ?? SourceTypeFacts.Empty).Merge(BirGraphValue.CopyType(baseType), declaration.Interfaces.OrEmpty(), bounds, Replaced);
            if (!ReferenceEquals(after, before ?? SourceTypeFacts.Empty))
                NullableRepresentationViews.SetTypeFacts(node, after);
        }
    }
}
