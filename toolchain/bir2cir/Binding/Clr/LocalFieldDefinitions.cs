using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

internal sealed class FieldDefinitionIdentity
{
    internal string PublishedExecutableId { get; set; }
    internal MethodDefinitionIdentity CanonicalGetter { get; set; }
    internal MethodDefinitionIdentity ProjectedGetter { get; set; }
    internal MethodDefinitionIdentity ProjectedSetter { get; set; }
    internal (string Id, IReadOnlyList<string> All)? HostedClosureCapture { get; set; }
    internal sealed record ValueStorageSelection(string Property, string FieldId, string GetterId);
    internal ValueStorageSelection ValueStorage { get; set; }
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
            var id = value switch {
                BirFieldDeclaration field => field.DeclarationId.OrDefault() ?? field.ExecutableFieldId.OrDefault(),
                // An executable names the producer's cell, never a recipe of its own:
                // the producer's object literals and closures already take that cell
                // type. Synthesis gives its backing FieldDef this same identity object.
                BirRefTypeDeclaration { Name.HasValue: true } cell => SharedSyntheticSynthesis.CellStorageId(cell.Name.Value),
                _ => null,
            };
            if (id != null) published.Add(key, (IdentityOf(value), id));
            if (value is BirFieldDeclaration storage)
                storage.ExecutableFieldId = default;
        }
        foreach (var owner in roots.SelectMany(root => root.Types.OrEmpty()).OfType<BirClassDefinition>())
        {
            var roles = owner.Fields.OrEmpty().Where(field => field.ValueClassStorage.HasValue).ToArray();
            // Only the explicit inline representation selects an underlying field.
            if (roles.Length == 0) continue;
            if (roles is not [var storage] || storage.Static.OrDefault()
                || storage.ValueClassStorage.OrDefault() is not { Length: > 0 } property
                || storage.SourceFieldId.OrDefault() is not { } sourceId || !published.TryGetValue(sourceId, out var field))
                throw new InvalidOperationException($"Kotlin value class '{owner.Name.OrDefault()}' has no exact source storage");
            // Keep the fact on the exact field occurrence. A new physical
            // storage slot must not inherit the original TypeDef's publication.
            field.Identity.ValueStorage = new(property, field.Id, storage.AnnotationBackingGetter.OrDefault());
            storage.ValueClassStorage = default;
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
        BirInlineCapture capture => capture.SharedCellType.OrDefault(),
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

    // The selected declarations of a shared cell: its constructor, and its storage
    // field, either a FieldDef of this module or the field of a producer's cell,
    // selected by the identity that producer published.
    internal sealed record SharedCellStorage(FieldDefinitionIdentity Local, string OperandId, string Constructor)
    {
        internal static SharedCellStorage Of(FieldDefinitionIdentity local, string constructor) => new(local, null, constructor);

        internal static SharedCellStorage Of(BirInlineCapture capture)
        {
            var constructor = capture.SharedCellConstructorId.OrDefault()
                ?? throw new InvalidOperationException("bir2cir: inline capture lacks its selected shared cell constructor");
            var storage = capture.SharedCellStorageId.OrDefault()
                ?? throw new InvalidOperationException("bir2cir: inline capture lacks its selected shared cell storage");
            return new(capture.LocalFieldDefinition, storage, constructor);
        }

        internal T Select<T>(T operand) where T : BirGraphValue
        {
            if (Local != null) operand.LocalFieldDefinition = Local;
            // The graph identity selects local storage. A nested expansion
            // can also be published, so preserve the selected source operand
            // for the same relocation as an unexpanded capture.
            if (OperandId != null) WriteSourceId(operand, OperandId);
            return operand;
        }

        internal bool Selects(BirGraphValue operand) => Local != null
            ? ReferenceEquals(operand.LocalFieldDefinition, Local)
            : operand.LocalFieldDefinition == null && SourceId(operand).OrDefault() == OperandId;
    }

    // Newly expanded closures carry their own storage, not a reference
    // to a FieldDef in the producer. Encode the selected graph edges as
    // payload-local recipes before the in-memory identities disappear.
    internal static void PublishCaptures(BirInlinePayload payload)
    {
        var slots = new Dictionary<FieldDefinitionIdentity, string>();
        payload.Visit(node => {
            if (node is not BirCaptureDescriptor { SourceFieldId.IsPresent: false,
                    LocalFieldDefinition: { } field } capture) return;
            if (!slots.TryGetValue(field, out var id))
                slots.Add(field, id = $"inline-capture:{slots.Count}");
            capture.SourceFieldId = id;
        });
        if (slots.Count == 0) return;
        payload.Visit(node => {
            if (node is not BirCaptureDescriptor && node.LocalFieldDefinition is { } field
                && slots.TryGetValue(field, out var id)) WriteSourceId(node, id);
        });
    }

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
                    var target = new FieldDefinitionIdentity { HostedClosureCapture = original.HostedClosureCapture };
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

    internal static void BindSlots(IEnumerable<BirFileDeclaration> roots, int firstSlot, HostedDefinitionOrigins origins = null)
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
                    origins?.ConsumeFieldIdentity(field);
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
