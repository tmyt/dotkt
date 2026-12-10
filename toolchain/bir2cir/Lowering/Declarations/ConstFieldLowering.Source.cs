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
            // A singleton load names its classifier, never a literal; its storage is selected from that classifier.
            if (node is not BirStaticFieldGet field || field.ObjectValue.OrDefault() || field.PendingStdlibSingleton.HasValue)
                return node;
            Literal literal;
            if (field.LocalFieldDefinition is { } selected)
            {
                if (!local.TryGetValue(selected, out literal)) return node;
            }
            else
            {
                if (!refs.ReadLiteralFieldValue(SelectedReferencedField(field, refs), out var type, out var value)) return node;
                literal = new(type, value);
            }
            return new BirConstant { Type = BirGraphValue.CopyType(literal.Type), Value = literal.Value };
        }
    }

    // Whether a read folds is a fact of the FieldDef its producer selected. A read without that
    // identity, or whose identity does not resolve, has no definition to ask; a namesake is never one.
    static System.Reflection.FieldInfo SelectedReferencedField(BirStaticFieldGet field, ReferenceMetadataIndex refs)
    {
        var owner = field.OwnerType.OrDefault() as TypeNode.Fqn;
        if (field.FieldRef.OrDefault() is { } reference)
            return refs.ResolveSelectedField(reference, isStatic: true) ?? throw new InvalidOperationException(
                $"bir2cir: static field '{owner?.Name}.{field.Name.OrDefault()}' does not resolve to its selected FieldDef");
        if (owner != null && LocalFieldDefinitions.PublishedFieldId(field, owner) is { } id)
            return refs.ReadPublishedField(refs.ResolveSelectedType(owner), id, isStatic: true);
        throw new InvalidOperationException(
            $"bir2cir: static field '{owner?.Name}.{field.Name.OrDefault()}' has no selected FieldDef");
    }
}
