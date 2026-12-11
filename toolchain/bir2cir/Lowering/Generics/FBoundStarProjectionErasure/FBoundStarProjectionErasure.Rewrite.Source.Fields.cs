using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    static BirGraphValue BindProjectedFieldStorageSource(BirGraphValue node, SourceRewriteState state)
    {
        var (ownerType, name, receiver, value, result) = node switch {
            BirFieldGet field => (field.OwnerType.OrDefault(), field.Name.OrDefault(), field.Recv.OrDefault(),
                (IBirExpression)null, field.Ret.OrDefault() ?? field.MemberType.OrDefault() ?? field.Sty.OrDefault()),
            BirLateinitGet field => (field.OwnerType.OrDefault(), field.Name.OrDefault(), field.Recv.OrDefault(),
                (IBirExpression)null, field.Ret.OrDefault() ?? field.MemberType.OrDefault() ?? field.Sty.OrDefault()),
            BirFieldSetExpression field => (field.OwnerType.OrDefault(), field.Name.OrDefault(), field.Recv.OrDefault(),
                field.Value.OrDefault(), field.Ret.OrDefault() ?? field.MemberType.OrDefault()),
            BirSetField field => (field.OwnerType.OrDefault(), field.Name.OrDefault(), field.Recv.OrDefault(),
                field.Value.OrDefault(), field.MemberType.OrDefault()),
            _ => (null, null, null, null, null),
        };
        if (ownerType is not TypeNode.Fqn owner || name == null || receiver == null
            || node is BirFieldGet addressed && addressed._nativeFieldAddress.OrDefault() || SourceExactOuter(node)
            || receiver is BirThis || SourceExactOuter((BirGraphValue)receiver) && !state.SharedOuters.Contains(owner.Name)) return node;
        var setter = node is BirFieldSetExpression or BirSetField;
        var role = setter ? "set" : "get";
        MethodDefinitionIdentity localProjection = null;
        ReferenceMetadataIndex.ReferencedFieldProjection referenceProjection = null;
        if (owner.DeclarationAssembly == null)
        {
            var storage = node.LocalFieldDefinition;
            localProjection = setter ? storage?.ProjectedSetter : storage?.ProjectedGetter;
            if (localProjection == null) return node;
        }
        else
        {
            var (member, fieldKey) = node switch {
                BirFieldGet read => (read.MemberRef.OrDefault(), read.NativeFieldKey.OrDefault()),
                BirFieldSetExpression write => (write.MemberRef.OrDefault(), write.NativeFieldKey.OrDefault()),
                BirSetField write => (write.MemberRef.OrDefault(), write.NativeFieldKey.OrDefault()),
                BirLateinitGet read => (read.FieldRef.OrDefault(), null),
                _ => default,
            };
            if (member is { Kind.HasValue: true } && member.Kind.Value != MemberRefNode.Kinds.Field) return node;
            var field = member != null ? state.References.ResolveSelectedField(member, isStatic: false)
                : fieldKey != null ? NetInteropBinding.SelectedProjectedField(state.References, owner, fieldKey, false, out _, out _)
                : LocalFieldDefinitions.PublishedFieldId(node, owner) is { } id
                    ? state.References.ReadPublishedField(state.References.ResolveSelectedType(owner), id, isStatic: false) : null;
            referenceProjection = state.References.ProjectedFieldSlot(field, setter);
            if (referenceProjection == null) return node;
        }
        var call = new BirCallInstance { OwnerType = BirGraphValue.CopyType(owner), Method = name,
            Recv = OptionalField<IBirExpression>.Of(receiver), Virtual = true,
            Args = setter ? new[] { value } : Array.Empty<IBirExpression>(),
            Ret = BirGraphValue.CopyType(setter ? new TypeNode.Fqn("kotlin.Unit") : result),
            PropertyName = name, PropertyAccessor = role, LocalMethodDefinition = localProjection };
        var bound = BindInheritedStarMemberSource(call, state, fieldProjection: referenceProjection);
        var selected = bound is BirCast cast ? cast.E.OrDefault() as BirCallInstance : bound as BirCallInstance;
        if (selected?.OwnerType.OrDefault() is not TypeNode.Fqn physical
            || !IsExistentialPhysicalCarrier(physical, state.Owners, state.References)) return node;
        // The receiver and assigned value move into the selected call. A
        // statement write remains a statement; no executable operand is cloned.
        return node is BirSetField ? new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of((IBirExpression)bound) } : bound;
    }

    // Bind each source field's stated default getter (the getter that reads
    // exactly that storage) to the field's definition. The relation is the
    // frontend's; a stated getter the owner does not declare is a dropped link.
    internal static void CaptureCanonicalSourceFieldGetters(IReadOnlyList<BirFileDeclaration> files)
    {
        foreach (var type in files.SelectMany(file => file.Types.OrEmpty()))
            foreach (var field in type.Fields.OrEmpty())
            {
                if (field.CanonicalGetterId.OrDefault() is not { } id) continue;
                field.CanonicalGetterId = default;
                var getter = type.Methods.OrEmpty().SingleOrDefault(method => method.DeclarationId.OrDefault() == id)
                    ?? throw new InvalidOperationException($"bir2cir: field '{type.Name.OrDefault()}.{field.Name.OrDefault()}' "
                        + $"names default getter '{id}', which its owner does not declare");
                LocalFieldDefinitions.IdentityOf(field).CanonicalGetter = RuntimeMethodDefinitions.IdentityOf(getter);
            }
    }

    static BirGraphValue BindStarFieldThroughCanonicalGetterSource(BirGraphValue node, SourceRewriteState state)
    {
        if (node is not BirFieldGet field || field.Outer.OrDefault() || field._nativeFieldAddress.OrDefault()) return node;
        var generatedEquals = field.GeneratedEqualsFieldRead.OrDefault();
        field.GeneratedEqualsFieldRead = default;
        if (field.Name.OrDefault() is not string name || field.OwnerType.OrDefault() is not TypeNode.Fqn { Args: { } } owner) return node;
        (Owner Owner, SourceSlot Slot)? canonical = null;
        var definition = field.LocalFieldDefinition?.CanonicalGetter;
        if (definition != null && state.Owners.TryGetValue(owner.Name, out var start) && start.Needed)
            canonical = FindDeclaringSourceOwner(start, name, "get", 0, 0, null, null, definition, state.Demand, state.Declarations);
        if (canonical is not { } selectedGetter || selectedGetter.Owner.Name != owner.Name
            || selectedGetter.Slot.Declaration.Virtual.OrDefault() && !generatedEquals)
            return node;
        var result = field.MemberType.OrDefault() ?? field.Sty.OrDefault() ?? selectedGetter.Slot.Declaration.Ret.OrDefault();
        if (!field.Recv.HasValue || result == null) return node;
        var receiver = field.Recv.Value;
        // Tentative binding must not stamp the live field receiver when the
        // getter selection fails. A local read has no declaration children.
        if (generatedEquals && receiver is BirLocal read && state.Owners.TryGetValue(owner.Name, out var equalityOwner) && equalityOwner.Needed)
            receiver = read with { Sty = new TypeNode.Fqn(equalityOwner.ErasedName) };
        if (KotlinPropertyAccessors.TryIdentity(selectedGetter.Slot.Declaration, out var property, out _))
            name = property;
        var call = new BirCallInstance { OwnerType = BirGraphValue.CopyType(owner), Method = name, LocalMethodDefinition = definition,
            Recv = OptionalField<IBirExpression>.Of(receiver), Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(),
            Ret = BirGraphValue.CopyType(result), Virtual = false, PropertyName = name, PropertyAccessor = "get",
            Sty = field.Sty.HasValue ? BirGraphValue.CopyType(field.Sty.Value) : default };
        var bound = BindInheritedStarMemberSource(call, state, alignResult: false);
        if (bound is not BirCallInstance selected || selected.OwnerType.OrDefault() is not TypeNode.Fqn physical
            || !IsExistentialPhysicalCarrier(physical, state.Owners, state.References)) return node;
        if (selectedGetter.Slot.Declaration.Ret.OrDefault() is TypeNode getterResult)
        {
            var physicalResult = EraseOwnerTv(getterResult, state.Owners, state.References);
            selected.Ret = BirGraphValue.CopyType(physicalResult);
            if (field.Sty.HasValue) selected.Sty = BirGraphValue.CopyType(physicalResult);
        }
        return selected;
    }
}
