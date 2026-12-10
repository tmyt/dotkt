using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Kotlin const selects a CLR literal field and metadata Constant, not executable
// initializer storage. Local folded reads retain the declaration's Kotlin type.
static partial class ConstFieldLowering
{
    sealed record Literal(TypeNode Type, OptionalField<BirLiteral> Value);

    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs, bool referenceBuild)
    {
        var names = roots.SelectMany(root => root.Types.OrEmpty().Select(type => type.Name.OrDefault())
            .Prepend(root.FileClass.OrDefault())).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var literalContext = new BirTypeLowering.PhysicalTypeContext(refs, localTypes: names);
        var local = new Dictionary<FieldDefinitionIdentity, Literal>();
        foreach (var root in roots)
        {
            LowerDeclarations(root.Fields.OrEmpty());
            foreach (var type in root.Types.OrEmpty()) LowerDeclarations(type.Fields.OrEmpty());
        }
        foreach (var root in roots) Rewrite(root);

        void LowerDeclarations(IEnumerable<BirFieldDeclaration> declarations)
        {
            foreach (var field in declarations)
            {
                var declarationType = field.Type.OrDefault();
                if (!field.Const.OrDefault()) continue;
                var name = field.Name.OrDefault() ?? "<unnamed>";
                if (!field.Static.OrDefault()) throw new InvalidOperationException($"const field '{name}' is not static");
                if (field.Init.OrDefault() is not BirConstant init || !init.Value.IsPresent)
                    throw new InvalidOperationException($"const field '{name}' has no compile-time constant initializer");
                if (referenceBuild)
                {
                    var semantic = declarationType ?? throw new InvalidOperationException($"const field '{name}' has no declaration type");
                    field.KotlinType = BirGraphValue.CopyType(semantic);
                    field.Type = BirTypeLowering.LowerSlot(semantic, literalContext,
                        BirTypeLowering.PhysicalSlotRole.Value, force: true);
                }
                field.Constant = init.Value;
                field.Init = default;
                field.Const = default;
                if (field.LocalFieldDefinition is { } selected)
                    local.Add(selected, new(declarationType ?? throw new InvalidOperationException(
                        $"const field '{name}' has no declaration type"), field.Constant));
            }
        }
        BirGraphValue Rewrite(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return node;
            node.VisitChildSlots(slot => slot.Replace(Rewrite(slot.Value)));
            if (node is not BirStaticFieldGet field || field.ObjectValue.OrDefault()) return node;
            Literal literal;
            if (field.LocalFieldDefinition is { } selected)
            {
                if (!local.TryGetValue(selected, out literal)) return node;
            }
            else
            {
                TypeNode type = null;
                BirLiteral value = null;
                var found = field.FieldRef.OrDefault() is { } reference
                    ? refs.TryResolveLiteralFieldValue(reference, out type, out value)
                    : field.OwnerType.OrDefault() is TypeNode.Fqn scope
                        && LocalFieldDefinitions.PublishedFieldId(field, scope) is { } id
                    ? refs.ReadLiteralFieldValue(refs.ReadPublishedField(refs.ResolveSelectedType(scope), id, isStatic: true), out type, out value)
                    : field.OwnerType.OrDefault() is TypeNode.Fqn owner
                        && (owner.DeclarationAssembly != null || !names.Contains(owner.Name))
                        && refs.TryResolveLiteralFieldValue(owner, field.Name.OrDefault(), out type, out value);
                if (!found) return node;
                literal = new(type, value);
            }
            return new BirConstant { Type = BirGraphValue.CopyType(literal.Type), Value = literal.Value };
        }
    }
}
