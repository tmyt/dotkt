using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ReferenceMetadataIndex
{
    // A semantic CLR mapping authorizes an initial CLR selection. An ordinary property has already selected
    // its accessor: keep that MethodDef and its constructed declaring owner, not the property's spelling alone.
    internal bool TryDeclaredPropertyAccessor(TypeNode.Fqn sourceOwner, TypeNode[] ownerTypeArguments,
        IReadOnlyList<string> declarations, string accessorKind,
        out TypeNode.Fqn physicalOwner, out string property, out MethodInfo accessor)
    {
        physicalOwner = null;
        property = null;
        accessor = null;
        if (sourceOwner == null || accessorKind is not ("get" or "set") || declarations is not { Count: > 0 }) return false;
        var useOwner = sourceOwner with { Args = ownerTypeArguments is { Length: > 0 } ? ownerTypeArguments : sourceOwner.Args };
        var bindings = declarations.Select(id => _declarationById.GetValueOrDefault(id))
            .Where(binding => binding is { IsPropertyBridge: false } && binding.AccessorKind == accessorKind).ToArray();
        if (bindings.Length == 0) return false;
        var required = accessorKind == "set" ? 2 : 1;
        foreach (var binding in bindings)
        {
            var mapped = binding.Intrinsic ?? ((binding.PropertyAccess & required) != 0 ? binding.PropertyName : null);
            if (mapped == null) continue;
            if (FindReachedDeclaration(useOwner, [binding], out var mappedDeclaration) != SlotLookup.Declared)
                return false;
            var aliasOwner = mappedDeclaration.Declarer with { Args = mappedDeclaration.AppliedArguments(useOwner.Args) };
            if (DeclaredClrAlias(aliasOwner, out _) is not { } alias) return false;
            physicalOwner = BindAliasTarget(BirTypeLowering.PhysicalHead(aliasOwner.Name, alias.Name, aliasOwner.Args,
                selectedFrame: OwnerRepresentationFrame(aliasOwner)), alias);
            property = mapped;
            return physicalOwner != null;
        }
        if (IsAliasedOwner(useOwner)
            || FindReachedDeclaration(useOwner, bindings, out var reached) != SlotLookup.Declared
            || reached.Declaration.AssociatedPropertyName is not { } associated
            || SelectedReferenceMethod(reached.Declaration) is not { } selected) return false;
        physicalOwner = ClrDefinitionType(selected.DeclaringType) with { Args = reached.AppliedArguments(useOwner.Args) };
        property = associated;
        accessor = selected;
        return true;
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
}
