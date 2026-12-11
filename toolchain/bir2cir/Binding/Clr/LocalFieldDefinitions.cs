using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

internal sealed class FieldDefinitionIdentity
{
    internal string PublishedExecutableId { get; set; }
    internal MethodDefinitionIdentity CanonicalGetter { get; set; }
    internal MethodDefinitionIdentity ProjectedGetter { get; set; }
    internal MethodDefinitionIdentity ProjectedSetter { get; set; }
}

static class LocalFieldDefinitions
{
    internal static T Select<T>(T operand, BirFieldDeclaration declaration) where T : BirGraphValue
    {
        SelectSource(operand, declaration);
        return operand;
    }

    internal static T Select<T>(T operand, BirCaptureDescriptor declaration) where T : BirGraphValue
    {
        SelectSource(operand, declaration);
        return operand;
    }

    internal static T Select<T>(T operand, FieldDefinitionIdentity storage) where T : BirGraphValue
    {
        operand.LocalFieldDefinition = storage;
        return operand;
    }

    internal static FieldDefinitionIdentity IdentityOf(BirGraphValue declaration)
        => declaration.LocalFieldDefinition ??= new FieldDefinitionIdentity();

    static void SelectSource(BirGraphValue operand, BirGraphValue declaration)
    {
        operand.LocalFieldDefinition = IdentityOf(declaration);
        if (operand is BirStaticFieldGet read && read.ObjectValue.OrDefault()
            && declaration is BirFieldDeclaration singleton && singleton.ObjectSingleton.OrDefault())
            read.Name = singleton.Name;
    }

    // Read source identity only at the owning module's input boundary, before
    // executable payloads from another assembly can enter the graph.
    internal static Action<BirGraphValue> BindSource(IReadOnlyList<BirFileDeclaration> roots,
        out Action<BirGraphValue> publishField)
    {
        var fields = new Dictionary<string, BirGraphValue>(StringComparer.Ordinal);
        var references = new List<(BirGraphValue Use, string Id)>();
        foreach (var root in roots) Visit(root, node =>
        {
            var declaration = node switch {
                BirFieldDeclaration field => field.SourceFieldId,
                BirCaptureDescriptor capture => capture.SourceFieldId,
                BirRefTypeDeclaration cell => cell.SourceFieldId,
                _ => default,
            };
            if (declaration.HasValue)
            {
                if (!fields.TryAdd(declaration.Value, node))
                    throw new InvalidOperationException("bir2cir: duplicate source field identity");
            }
            else if (SourceId(node).OrDefault() is { } id)
                references.Add((node, id));
        });
        foreach (var (use, id) in references)
        {
            if (!fields.TryGetValue(id, out var field))
                throw new InvalidOperationException("bir2cir: selected source field is not declared by the input module");
            if (use is BirInlineCapture && field is not BirRefTypeDeclaration)
                throw new InvalidOperationException("bir2cir: shared inline storage was not declared by a cell");
            SelectSource(use, field);
        }
        // Retain the original source mapping, before representation projections
        // can copy a storage declaration into a different physical view.
        var published = new Dictionary<string, (FieldDefinitionIdentity Identity, string Id)>(StringComparer.Ordinal);
        foreach (var (key, value) in fields)
        {
            // An executable carries the recipe of every cell it names, so a
            // producer cell's storage is never published.
            var id = value switch {
                BirFieldDeclaration field => field.DeclarationId.OrDefault() ?? field.ExecutableFieldId.OrDefault(),
                _ => null,
            };
            if (id != null) published.Add(key, (IdentityOf(value), id));
            if (value is BirFieldDeclaration storage)
                storage.ExecutableFieldId = default;
        }
        publishField = node =>
        {
            if (node is BirStaticFieldGet objectRead && objectRead.ObjectValue.OrDefault())
            {
                // A foreign object value binds through its selected type's
                // singleton association, not a serialized physical label or
                // a second FieldDef ID. A carried local definition keeps its
                // existing source-occurrence recipe.
                objectRead.Name = default;
                if (objectRead.OwnerType.OrDefault() is TypeNode.Fqn { ProducerRelative: true })
                    objectRead.SourceFieldId = default;
                return;
            }
            if (FieldOwner(node) is not TypeNode.Fqn { ProducerRelative: true } owner
                || SourceId(node).OrDefault() is not { } key) return;
            if (!published.TryGetValue(key, out var field))
                throw new InvalidOperationException(
                    $"bir2cir: executable payload field '{key}' on '{owner.Name}' ({node.GetType().Name}) has no exportable producer identity");
            field.Identity.PublishedExecutableId = field.Id;
            WriteSourceId(node, field.Id);
        };
        // A same-module frozen default cannot serialize the graph identity.
        // Its owner authorizes rebinding exactly its carried source occurrence
        // when the body is brought back to life, before inserting caller operands.
        return expression => Visit(expression, use =>
        {
            if (use.LocalFieldDefinition == null && SourceId(use).OrDefault() is { } id
                && fields.TryGetValue(id, out var field)) SelectSource(use, field);
        });
    }

    static OptionalField<string> SourceId(BirGraphValue node) => node switch
    {
        BirFieldGet read => read.SourceFieldId,
        BirSetField write => write.SourceFieldId,
        BirFieldSetExpression write => write.SourceFieldId,
        BirStaticFieldGet read => read.SourceFieldId,
        BirStaticFieldSet write => write.SourceFieldId,
        BirLateinitGet read => read.SourceFieldId,
        BirInlineCapture capture => capture.SharedCellStorageId,
        _ => default,
    };

    internal static string PublishedFieldId(BirGraphValue node, TypeNode.Fqn owner) =>
        node.LocalFieldDefinition == null && owner.KotlinAssembly != null ? SourceId(node).OrDefault() : null;

    internal static void ConsumePublishedFieldId(BirGraphValue node) => WriteSourceId(node, default);

    static TypeNode FieldOwner(BirGraphValue node) => node switch
    {
        BirFieldGet read => read.OwnerType.OrDefault(),
        BirSetField write => write.OwnerType.OrDefault(),
        BirFieldSetExpression write => write.OwnerType.OrDefault(),
        BirStaticFieldGet read => read.OwnerType.OrDefault(),
        BirStaticFieldSet write => write.OwnerType.OrDefault(),
        BirLateinitGet read => read.OwnerType.OrDefault(),
        _ => null,
    };

    static void WriteSourceId(BirGraphValue node, OptionalField<string> id)
    {
        switch (node)
        {
            case BirFieldGet read: read.SourceFieldId = id; break;
            case BirSetField write: write.SourceFieldId = id; break;
            case BirFieldSetExpression write: write.SourceFieldId = id; break;
            case BirStaticFieldGet read: read.SourceFieldId = id; break;
            case BirStaticFieldSet write: write.SourceFieldId = id; break;
            case BirLateinitGet read: read.SourceFieldId = id; break;
            case BirInlineCapture capture: capture.SharedCellStorageId = id; break;
            default: throw new InvalidOperationException("bir2cir: invalid executable field operand");
        }
    }

    internal static void CaptureInlineCells(BirInlinePayload payload,
        IReadOnlyDictionary<FieldDefinitionIdentity, BirRefTypeDeclaration> cells)
    {
        var selected = new HashSet<FieldDefinitionIdentity>();
        foreach (var root in InlineRoots(payload))
            Visit(root, node => {
                if (node.LocalFieldDefinition is { } field && cells.ContainsKey(field)) selected.Add(field);
            });
        if (selected.Count != 0)
            payload.RefTypes = selected.Select(field => (BirRefTypeDeclaration)cells[field].DeepClone()).ToArray();
    }

    // A default expression owns the cells its own body allocates. Select their
    // recipes from the source registry by the exact storage and cell type the
    // body names, so every consumer realizes storage of its own.
    internal static BirRefTypeDeclaration[] CaptureDefaultCells(BirGraphValue body,
        IReadOnlyCollection<BirRefTypeDeclaration> registry)
    {
        if (registry.Count == 0) return Array.Empty<BirRefTypeDeclaration>();
        var byId = registry.Where(cell => cell.SourceFieldId.HasValue)
            .ToDictionary(cell => cell.SourceFieldId.Value, StringComparer.Ordinal);
        var byName = registry.ToDictionary(cell => cell.Name.Value, StringComparer.Ordinal);
        var selected = new List<BirRefTypeDeclaration>();
        void Select(BirRefTypeDeclaration cell) { if (!selected.Contains(cell)) selected.Add(cell); }
        Visit(body, node => {
            if (SourceId(node).OrDefault() is { } id && byId.TryGetValue(id, out var storage)) Select(storage);
            node.VisitOwnTypeFields((_, type) => SourceDeclarationSignature.RewriteType(type, classifier => {
                if (classifier is { DeclarationAssembly: null, ProducerRelative: not true }
                    && byName.TryGetValue(classifier.Name, out var cell)) Select(cell);
                return classifier;
            }));
        });
        return selected.Select(cell => (BirRefTypeDeclaration)cell.DeepClone()).ToArray();
    }

    // A splice allocates new physical storage for its own source locals. The
    // transported IDs identify recipes within that payload, never fields in the
    // consumer or a same-named RefCell in the producer's metadata.
    internal static void RealizeInlineCells(BirInlinePayload payload, BirFileDeclaration destination, string suffix)
    {
        if (!payload.RefTypes.HasValue) return;
        RealizeCells(payload.RefTypes.Value, InlineRoots(payload), destination, suffix);
    }

    internal static void RealizeDefaultCells(BirDefaultCarrier carrier, BirFileDeclaration destination, string suffix)
    {
        if (!carrier.RefTypes.HasValue) return;
        var cells = carrier.RefTypes.Value;
        carrier.RefTypes = default;
        RealizeCells(cells, carrier.Lifted.OrEmpty().Cast<BirGraphValue>().Prepend((BirGraphValue)carrier.Expr.Value),
            destination, suffix);
    }

    // Each realized cell and its operands take a storage ID unique to this
    // splice: a later inline publication of the destination body then carries
    // the realized recipe like any other cell of its own.
    static void RealizeCells(BirRefTypeDeclaration[] cells, IEnumerable<BirGraphValue> roots,
        BirFileDeclaration destination, string suffix)
    {
        var byId = cells.ToDictionary(cell => cell.SourceFieldId.Value, StringComparer.Ordinal);
        var names = cells.ToDictionary(cell => cell.Name.Value, cell => cell.Name.Value + suffix, StringComparer.Ordinal);
        foreach (var cell in cells)
        {
            cell.Name = names[cell.Name.Value];
            cell.LocalFieldDefinition = new FieldDefinitionIdentity();
            cell.SourceFieldId = cell.SourceFieldId.Value + suffix;
        }
        TypeNode Rewrite(TypeNode type) => SourceDeclarationSignature.RewriteType(type, classifier =>
            classifier is { DeclarationAssembly: null, ProducerRelative: not true }
                && names.TryGetValue(classifier.Name, out var name) ? classifier with { Name = name } : classifier);
        foreach (var root in roots.Concat(cells))
            Visit(root, node => {
                if (SourceId(node).OrDefault() is { } id && byId.TryGetValue(id, out var cell))
                {
                    SelectSource(node, cell);
                    WriteSourceId(node, cell.SourceFieldId);
                }
                node.RewriteOwnTypeFieldsInPlace((_, _, type) => Rewrite(type));
            });
        destination.RefTypes = destination.RefTypes.OrEmpty().Concat(cells).ToArray();
    }

    static IEnumerable<BirGraphValue> InlineRoots(BirInlinePayload payload)
        => payload.Body.OrEmpty().Cast<BirGraphValue>().Concat(payload.Lifted.OrEmpty());

    // A materialized closure owns fresh FieldDefs. A local recipe can have
    // opaque bindings; an imported recipe carries the same edges as source IDs.
    internal static void BindMaterializedStorage(BirClassDefinition owner,
        IEnumerable<(BirGraphValue Recipe, BirFieldDeclaration Storage)> captures)
    {
        var arity = TypeParameterFrame.Count(owner);
        var self = new TypeNode.Fqn(owner.Name.Value, arity == 0 ? null
            : Enumerable.Range(0, arity).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray());
        var byOccurrence = new Dictionary<FieldDefinitionIdentity, BirFieldDeclaration>();
        var bySourceId = new Dictionary<string, BirFieldDeclaration>(StringComparer.Ordinal);
        foreach (var (recipe, storage) in captures)
        {
            if (recipe.LocalFieldDefinition is { } logical) byOccurrence.Add(logical, storage);
            var id = recipe switch {
                BirCaptureDescriptor capture => capture.SourceFieldId.OrDefault(),
                BirFieldDeclaration field => field.SourceFieldId.OrDefault(),
                _ => throw new InvalidOperationException("bir2cir: invalid materialized storage recipe"),
            };
            if (id != null) bySourceId.Add(id, storage);
            if (ReferenceEquals(recipe, storage)) storage.LocalFieldDefinition = null;
        }
        Visit(owner, use =>
        {
            var id = SourceId(use).OrDefault();
            var storage = use.LocalFieldDefinition is { } selected
                ? byOccurrence.GetValueOrDefault(selected)
                : id == null ? null : bySourceId.GetValueOrDefault(id);
            if (storage == null) return;
            SelectSource(use, storage);
            // Capture lowering may add representation parameters. The exact
            // selected field and the materialized owner travel together when the
            // receiver is the closure itself; the source frame is no longer its ABI.
            switch (use)
            {
                case BirFieldGet read:
                    if (read.Recv.OrDefault() is BirThis) read.OwnerType = self;
                    if (!read.Sty.HasValue && storage.Type.HasValue)
                    {
                        read.Sty = BirGraphValue.CopyType(storage.Type.Value);
                        if (storage.Outer.OrDefault()) read.Outer = true;
                    }
                    break;
                case BirSetField { Recv.Value: BirThis } write: write.OwnerType = self; break;
                case BirFieldSetExpression { Recv.Value: BirThis } write: write.OwnerType = self; break;
                case BirLateinitGet { Recv.Value: BirThis } lateinit: lateinit.OwnerType = self; break;
            }
        });
    }

    // Copying a TypeDef creates a new physical field, while copying the
    // code alone does not. Only operands whose application was redirected
    // by the projection use that copy of their already-selected definition.
    internal static void BindProjectedCopies(IReadOnlyList<IBirTypeDeclaration> copies)
    {
        var rebased = new Dictionary<FieldDefinitionIdentity, (string Owner, FieldDefinitionIdentity Target)>();
        foreach (var owner in copies)
            foreach (var field in owner.Fields.OrEmpty())
                if (field.LocalFieldDefinition is { } original)
                {
                    var target = new FieldDefinitionIdentity();
                    rebased.Add(original, (owner.Name.Value, target));
                    field.LocalFieldDefinition = target;
                    field.LocalFieldDefinitionSlot = default;
                    field.SourceFieldId = default;
                }
        if (rebased.Count == 0) return;
        foreach (var owner in copies) Visit((BirGraphValue)owner, node =>
        {
            if (node.LocalFieldDefinition is not { } original || !rebased.TryGetValue(original, out var selected)) return;
            var application = node switch {
                BirFieldGet read => read.OwnerType.OrDefault(),
                BirSetField write => write.OwnerType.OrDefault(),
                BirFieldSetExpression write => write.OwnerType.OrDefault(),
                BirStaticFieldGet read => read.OwnerType.OrDefault(),
                BirStaticFieldSet write => write.OwnerType.OrDefault(),
                BirLateinitGet read => read.OwnerType.OrDefault(),
                BirFieldInfo info => info.Owner.OrDefault(),
                BirEventAccessorBody => new TypeNode.Fqn(owner.Name.Value),
                _ => null,
            };
            if (application is TypeNode.Fqn { DeclarationAssembly: null } type && type.Name == selected.Owner)
                node.LocalFieldDefinition = selected.Target;
        });
    }

    internal static void BindSlots(IEnumerable<BirFileDeclaration> roots, int firstSlot)
    {
        var definitions = new Dictionary<FieldDefinitionIdentity, (string Owner, BirFieldDeclaration Field)>();
        var operands = new List<(BirGraphValue Use, FieldDefinitionIdentity Identity)>();
        foreach (var root in roots)
        {
            var owner = root.FileClass.OrDefault();
            Visit(root, node =>
            {
                if (node is IBirTypeDeclaration type) owner = type.Name.OrDefault();
                if (node is BirFieldDeclaration field)
                {
                    field.ObjectSingleton = default;
                    field.SourceFieldId = default;
                    field.ExecutableFieldId = default;
                    if (field.LocalFieldDefinition is { } selected && !definitions.TryAdd(selected, (owner, field)))
                    {
                        var previous = definitions[selected];
                        throw new InvalidOperationException("bir2cir: emitted fields '" + previous.Owner + "." + previous.Field.Name.Value
                            + "' and '" + owner + "." + field.Name.Value + "' share one local FieldDef identity");
                    }
                }
                else if (node.LocalFieldDefinition is { } selected) operands.Add((node, selected));
                else if (SourceId(node).OrDefault() is { } sourceId)
                    throw new InvalidOperationException($"bir2cir: unbound source field '{sourceId}' in '{root.FileClass.Value}' " +
                        $"({node.GetType().Name}{(node is BirFieldGet read ? $" {read.OwnerType.OrDefault()}.{read.Name.OrDefault()}" : "")})");
            });
        }
        var next = firstSlot;
        foreach (var (use, selection) in operands)
        {
            if (!definitions.TryGetValue(selection, out var definition))
                throw new InvalidOperationException("bir2cir: selected local FieldDef is not emitted");
            var field = definition.Field;
            if (!field.LocalFieldDefinitionSlot.HasValue) field.LocalFieldDefinitionSlot = next++;
            var slot = field.LocalFieldDefinitionSlot;
            switch (use)
            {
                case BirFieldGet read when !read.MemberRef.IsPresent && read.Member.OrDefault() != "accessor":
                    read.LocalFieldDefinitionSlot = slot; read.SourceFieldId = default; break;
                case BirSetField write when !write.MemberRef.IsPresent && write.Member.OrDefault() != "accessor":
                    write.LocalFieldDefinitionSlot = slot; write.SourceFieldId = default; break;
                case BirFieldSetExpression write when !write.MemberRef.IsPresent && write.Member.OrDefault() != "accessor":
                    write.LocalFieldDefinitionSlot = slot; write.SourceFieldId = default; break;
                case BirStaticFieldGet read when !read.FieldRef.IsPresent:
                    read.LocalFieldDefinitionSlot = slot; read.SourceFieldId = default; break;
                case BirStaticFieldSet write when !write.FieldRef.IsPresent:
                    write.LocalFieldDefinitionSlot = slot; write.SourceFieldId = default; break;
                case BirLateinitGet read when !read.FieldRef.IsPresent && !read.Value.IsPresent:
                    read.LocalFieldDefinitionSlot = slot; read.SourceFieldId = default; break;
                case BirFieldInfo info when !info.MemberRef.IsPresent:
                    info.LocalFieldDefinitionSlot = slot; break;
                case BirEventAccessorBody body:
                    body.LocalFieldDefinitionSlot = slot; break;
                default:
                    throw new InvalidOperationException("bir2cir: a direct local FieldDef selection survived a different storage operation");
            }
        }
    }

    static void Visit(BirGraphValue root, Action<BirGraphValue> visit)
    {
        if (root is IBirExecutablePayload) return;
        visit(root);
        root.VisitOwnChildSlots((_, role, slot) => {
            if (role != BirGenericFrameRole.FrozenSourceFact) Visit(slot.Value, visit);
        });
    }
}
