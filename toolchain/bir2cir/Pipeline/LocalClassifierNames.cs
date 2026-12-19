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
        var types = roots.SelectMany(file => file.Types.OrEmpty()).ToArray();
        var declared = types.Select(type => type.Name.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var type in types)
        {
            // Shorthand is a leaf, never a generic definition or application.
            if (type.TypeParams.OrEmpty().Length != 0) continue;
            var name = type.Name.Value;
            if (DotKt.Toolchain.ExactReferenceTypeName.PrimitiveShorthand(name) == null) continue;
            var key = "dotkt$local$" + name;
            while (declared.Contains(key)) key += "$";
            keys.Add(name, key);
            names.Add(key, name);
        }
        if (keys.Count == 0) return;
        foreach (var root in roots) BindNode(root);
    }

    internal string Binding(string name) => keys.GetValueOrDefault(name, name);
    internal string Source(string name) => names.GetValueOrDefault(name, name);
    internal bool Active => keys.Count != 0;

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

    // The inline stash also serves local expansion, so translate only its outgoing copy.
    // Defaults were already frozen in source vocabulary before binding.
    internal void Publish(BirInlinePayload payload)
    {
        if (!Active) return;
        if (payload.Owner.OrDefault() is string owner && names.TryGetValue(owner, out var source))
        {
            payload.Owner = source;
            payload.Fqn = source + payload.Fqn.Value[owner.Length..];
        }
        payload.Visit(node => {
            Restore(node);
            node.RewriteTypeFieldsInPlace(type => SourceDeclarationSignature.RewriteType(type,
                head => head.DeclarationAssembly == null ? head with { Name = Source(head.Name) } : head));
        });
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
        }
    }
}
