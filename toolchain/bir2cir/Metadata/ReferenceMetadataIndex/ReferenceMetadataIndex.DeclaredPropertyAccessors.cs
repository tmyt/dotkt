using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using static ReferenceMetadataReader;

// The CLR Property a Kotlin property accessor binds to is a fact of the selected declaration, never of its owner and
// source name. A caller supplies the selected accessor declaration followed by the frontend-stated override closure
// (nearest first; a fake-override edge contributes the real declarations it reaches). The nearest declaration that
// states a CLR Property (@ClrIntrinsic / @ClrProperty) names it. Without such a statement, the first declaration's
// own MethodSemantics row is the association, unless that declaration belongs to a Kotlin alias: its row is then the
// Kotlin reference TypeDef's, not a CLR Property, and nothing is bound. The accessor MethodDef is read from the bound
// Property row on the caller's physical owner (or the one base it inherits that row from).
sealed partial class ReferenceMetadataIndex
{
    public bool TryDeclaredPropertyAccessor(string sourceOwner, TypeNode[] ownerTypeArguments,
        IReadOnlyList<string> declarations, string accessorKind,
        out string physicalOwner, out string physicalPropertyName, out string physicalMethodName)
    {
        physicalOwner = physicalPropertyName = physicalMethodName = null;
        if (sourceOwner == null || accessorKind is not ("get" or "set")) return false;
        if (!TryDeclaredPropertyStatement(declarations, accessorKind, out var property, out var exactMethod,
                out var declaringOwner))
            return false;
        var aliased = ResolvePropertyOwner(sourceOwner, ownerTypeArguments, out physicalOwner, out var ownerType);
        physicalPropertyName = property;
        // Metadata indexing may succeed even when reflection cannot load the referenced owner. A MethodSemantics
        // association is then already complete on its declaring TypeDef. An aliased owner is different: the
        // semantic Property row belongs to the Kotlin TypeDef, not to its CLR storage representation.
        if (ownerType == null)
        {
            if (aliased || exactMethod == null || declaringOwner == null) return false;
            (physicalOwner, physicalMethodName) = (declaringOwner, exactMethod);
            return true;
        }
        return TryStatedPropertyRowAccessor(ownerType, property, accessorKind, exactMethod,
            ref physicalOwner, out physicalMethodName);
    }

    // The declaration ids an accessor occurrence names: its own selection, then each override edge of the same
    // accessor role in the frontend's closure order. An edge to a fake override owns no declaration; it states the
    // real declarations it reaches instead.
    internal static string[] DeclaredPropertyChain(string selected, IEnumerable<BirOverride> edges, string role)
    {
        var chain = new List<string>();
        if (selected != null) chain.Add(selected);
        foreach (var edge in edges ?? [])
        {
            if (edge.Kind.OrDefault() != role) continue;
            if (edge.DeclarationId.OrDefault() is { } id) chain.Add(id);
            else foreach (var target in edge.InheritedTargets.OrEmpty())
                if (target.DeclarationId.OrDefault() is { } reached) chain.Add(reached);
        }
        return chain.Distinct(StringComparer.Ordinal).ToArray();
    }

    internal static string[] DeclaredPropertyChain(BirOverride edge) =>
        DeclaredPropertyChain(null, edge == null ? [] : [edge], edge?.Kind.OrDefault());

    bool TryDeclaredPropertyStatement(IReadOnlyList<string> declarations, string accessorKind,
        out string property, out string exactMethod, out string declaringOwner)
    {
        property = exactMethod = declaringOwner = null;
        var bindings = (declarations ?? []).Select(id => _declarationById.GetValueOrDefault(id))
            .Where(binding => binding is { IsPropertyBridge: false } && binding.AccessorKind == accessorKind)
            .ToArray();
        if (bindings.Length == 0) return false;
        var required = accessorKind == "set" ? 2 : 1;
        foreach (var binding in bindings)
        {
            if (binding.Intrinsic != null) { property = binding.Intrinsic; return true; }
            if (binding.PropertyName != null && (binding.PropertyAccess & required) != 0)
            { property = binding.PropertyName; return true; }
        }
        var first = bindings[0];
        if (first.AssociatedPropertyName is not { } associated || IsAliasedOwner(BareOwnerFqn(first.Owner))) return false;
        (property, exactMethod) = (associated, first.Name);
        declaringOwner = first.DeclaringReference?.MetadataName ?? first.DeclarationPhysicalOwner;
        return true;
    }
}
