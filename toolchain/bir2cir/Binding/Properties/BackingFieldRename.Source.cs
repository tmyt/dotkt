using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class BackingFieldRename
{
    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots)
    {
        var renames = new Dictionary<FieldDefinitionIdentity, string>();
        foreach (var root in roots)
        {
            RenameDeclarations(root.FileClass.OrDefault(), root.Fields.OrEmpty(), root.Properties.OrEmpty());
            // Final placement has put nested CLR TypeDefs in this same vector.
            // Do not discover another declaration inside a saved executable fact.
            foreach (var type in root.Types.OrEmpty())
                RenameDeclarations(type.Name.OrDefault(),
                    type.Fields.OrEmpty(), type.Properties.OrEmpty());
        }
        foreach (var root in roots) RewriteUses(root);
        void RenameDeclarations(string owner,
            IReadOnlyList<BirFieldDeclaration> fields, IReadOnlyList<BirPropertyDeclaration> properties)
        {
            if (owner == null) return;
            var propertyNames = new HashSet<string>(properties.Where(IsReceiverless)
                .Select(property => property.Name.OrDefault()).Where(name => name != null), StringComparer.Ordinal);
            var declared = new HashSet<string>(fields.Select(field => field.Name.OrDefault())
                .Where(name => name != null), StringComparer.Ordinal);
            var instanceNames = new HashSet<string>(fields.Where(field => !field.Static.OrDefault())
                .Select(field => field.Name.OrDefault()).Where(name => name != null), StringComparer.Ordinal);
            foreach (var field in fields)
            {
                if (field.ObjectSingleton.OrDefault() || field.Name.OrDefault() is not string name) continue;
                var isStatic = field.Static.OrDefault();
                if (!propertyNames.Contains(name) || isStatic && instanceNames.Contains(name)) continue;
                var physical = Mangle(name);
                if (declared.Contains(physical))
                    throw new InvalidOperationException(
                        $"bir2cir: '{owner}' already declares a field named '{physical}'; cannot rename the backing field of property '{name}'");
                field.Name = physical;
                field.Attrs = field.Attrs.OrEmpty().Append(new BirAttribute {
                    Attr = new TypeNode.Fqn(CompilerGeneratedAttr), AttrExternal = true, AttrAssembly = "System.Runtime",
                    ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirAttributeValue>(),
                }).ToArray();
                if (field.LocalFieldDefinition is { } identity) renames.Add(identity, physical);
            }

            // Only fields whose final labels still collide displace the
            // synthetic singleton. The authored field and its identity stay put.
            if (fields.SingleOrDefault(field => field.ObjectSingleton.OrDefault()) is { } singleton)
            {
                var occupied = fields.Where(field => !ReferenceEquals(field, singleton))
                    .Select(field => field.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
                if (occupied.Contains(singleton.Name.Value))
                {
                    const string stem = "dotkt$object";
                    var label = stem;
                    for (var ordinal = 1; occupied.Contains(label); ordinal++) label = $"{stem}${ordinal}";
                    singleton.Name = label;
                    renames.Add(LocalFieldDefinitions.IdentityOf(singleton), label);
                }
            }
        }

        void RewriteUses(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            if (node.LocalFieldDefinition is { } identity && renames.TryGetValue(identity, out var name))
            {
                switch (node)
                {
                    case BirFieldGet field: field.Name = name; break;
                    case BirSetField field: field.Name = name; break;
                    case BirFieldSetExpression field: field.Name = name; break;
                    case BirStaticFieldGet field: field.Name = name; break;
                    case BirStaticFieldSet field: field.Name = name; break;
                }
            }
            node.VisitOwnChildSlots((_, role, slot) => {
                if (role != BirGenericFrameRole.FrozenSourceFact) RewriteUses(slot.Value);
            });
        }
    }

    static bool IsReceiverless(BirPropertyDeclaration property) =>
        property.IndexParameters.OrDefault() is { Length: 0 };
}
