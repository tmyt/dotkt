using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Source classifiers are nominal, including in the root package. Give classifiers that
// overlap physical shorthand a disjoint module-local key before any lowering can create
// a shorthand. Only the live graph participates; saved Kotlin bodies retain source names.
sealed class LocalClassifierNames
{
    readonly Dictionary<string, string> keys = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> names = new(StringComparer.Ordinal);

    internal void Bind(IEnumerable<BirFileDeclaration> roots)
    {
        var declared = roots.SelectMany(file => file.Types.OrEmpty()).Select(type => type.Name.Value)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var name in declared)
        {
            if (DotKt.Toolchain.ExactReferenceTypeName.PrimitiveShorthand(name) == null) continue;
            var key = "dotkt$local$" + name;
            while (declared.Contains(key)) key += "$";
            keys.Add(name, key);
            names.Add(key, name);
        }
        if (keys.Count == 0) return;
        foreach (var root in roots) BindNode(root);
    }

    void BindNode(BirGraphValue node)
    {
        if (node == null || node is IBirExecutablePayload) return;
        Rename(node, keys);
        node.RewriteTypeFieldsInPlace(type => SourceDeclarationSignature.RewriteType(type,
            head => head.DeclarationAssembly == null && head.ProducerRelative != true && keys.TryGetValue(head.Name, out var key)
                ? head with { Name = key } : head));
        node.VisitChildSlots(slot => BindNode(slot.Value));
    }

    internal TypeNode.Fqn Physical(TypeNode.Fqn head)
    {
        if (keys.Count == 0 || head.DeclarationAssembly != null) return head;
        if (names.TryGetValue(head.Name, out var name)) return head with { Name = name };
        return keys.ContainsKey(head.Name) ? (TypeNode.Fqn)BirTypeLowering.CanonicalPhysicalSlotType(head) : head;
    }

    internal void Restore(BirGraphValue node)
    {
        if (names.Count != 0) Rename(node, names);
    }

    static void Rename(BirGraphValue node, Dictionary<string, string> map)
    {
        OptionalField<string> Key(OptionalField<string> name) =>
            name.HasValue && map.TryGetValue(name.Value, out var result) ? result : name;
        switch (node)
        {
            case IBirTypeDeclaration type:
                type.Name = Key(type.Name);
                type.SemanticOwner = Key(type.SemanticOwner);
                type.NestedIn = Key(type.NestedIn);
                break;
            case BirFunctionDeclaration method: method.SemanticOwner = Key(method.SemanticOwner); break;
            case BirClosureDefinition closure: closure.SemanticOwner = Key(closure.SemanticOwner); break;
            case BirCallInline inline: inline.SemanticOwner = Key(inline.SemanticOwner); break;
            case BirCallEvaluation call: call.SemanticOwner = Key(call.SemanticOwner); break;
            case BirStaticCarrier carrier: carrier.Owner = Key(carrier.Owner); break;
            case BirCompanionCarrier carrier: carrier.Owner = Key(carrier.Owner); break;
            case BirKotlinCompanion companion: companion.Owner = Key(companion.Owner); break;
        }
    }
}
