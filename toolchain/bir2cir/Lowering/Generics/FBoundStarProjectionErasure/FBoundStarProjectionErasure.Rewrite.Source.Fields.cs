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

    // Record a source getter's exact storage while its body still describes
    // Kotlin access. Representation casts later in that body do not reselect it.
    internal static void CaptureCanonicalSourceFieldGetters(IReadOnlyList<BirFileDeclaration> files)
    {
        foreach (var type in files.SelectMany(file => file.Types.OrEmpty()))
            foreach (var getter in type.Methods.OrEmpty())
                if (KotlinPropertyAccessors.TryIdentity(getter, out var property, out var role) && role == "get"
                    && getter.Params.OrEmpty().Length == 0 && getter.TypeParams.OrEmpty().Length == 0
                    && getter.Body.OrEmpty().Where(statement => statement is not BirSourcePoint).Take(2).ToArray() is [BirReturn result]
                    && CanonicalSourceGetterField(result.Value.OrDefault()) is { Recv.HasValue: true } field
                    && field.Recv.Value is BirThis && field.Name.OrDefault() == property
                    && field.LocalFieldDefinition is { } storage
                    && type.Fields.OrEmpty().Any(declaration => declaration.LocalFieldDefinition == storage))
                    storage.CanonicalGetter = RuntimeMethodDefinitions.IdentityOf(getter);
    }

    static BirGraphValue BindStarFieldThroughCanonicalGetterSource(BirGraphValue node, SourceRewriteState state)
    {
        if (node is not BirFieldGet field || field.Outer.OrDefault() || field._nativeFieldAddress.OrDefault()) return node;
        var copyDefault = field.DataClassCopyDefault.OrDefault();
        var generatedEquals = field.GeneratedEqualsFieldRead.OrDefault();
        field.DataClassCopyDefault = default;
        field.GeneratedEqualsFieldRead = default;
        if (field.Name.OrDefault() is not string name || field.OwnerType.OrDefault() is not TypeNode.Fqn { Args: { } } owner) return node;
        (Owner Owner, SourceSlot Slot)? canonical = null;
        var definition = field.LocalFieldDefinition?.CanonicalGetter;
        if (definition != null && state.Owners.TryGetValue(owner.Name, out var start) && start.Needed)
            canonical = FindDeclaringSourceOwner(start, name, "get", 0, 0, null, null, definition, state.Demand, state.Declarations);
        if (canonical is not { } selectedGetter || selectedGetter.Owner.Name != owner.Name
            || selectedGetter.Slot.Declaration.Virtual.OrDefault() && !generatedEquals)
        {
            if (!copyDefault) return node;
            canonical = null;
            definition = null;
        }
        var result = field.MemberType.OrDefault() ?? field.Sty.OrDefault() ?? canonical?.Slot.Declaration.Ret.OrDefault();
        if (!field.Recv.HasValue || result == null) return node;
        var receiver = field.Recv.Value;
        // Tentative binding must not stamp the live field receiver when the
        // getter selection fails. A local read has no declaration children.
        if (generatedEquals && receiver is BirLocal read && state.Owners.TryGetValue(owner.Name, out var equalityOwner) && equalityOwner.Needed)
            receiver = read with { Sty = new TypeNode.Fqn(equalityOwner.ErasedName) };
        if (canonical is { } selectedSlot && KotlinPropertyAccessors.TryIdentity(selectedSlot.Slot.Declaration, out var property, out _))
            name = property;
        var call = new BirCallInstance { OwnerType = BirGraphValue.CopyType(owner), Method = name, LocalMethodDefinition = definition,
            Recv = OptionalField<IBirExpression>.Of(receiver), Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(),
            Ret = BirGraphValue.CopyType(result), Virtual = false, PropertyName = name, PropertyAccessor = "get",
            Sty = field.Sty.HasValue ? BirGraphValue.CopyType(field.Sty.Value) : default };
        var bound = BindInheritedStarMemberSource(call, state, alignResult: false);
        if (bound is not BirCallInstance selected || selected.OwnerType.OrDefault() is not TypeNode.Fqn physical
            || !IsExistentialPhysicalCarrier(physical, state.Owners, state.References)) return node;
        if (canonical is { } slot && slot.Slot.Declaration.Ret.OrDefault() is TypeNode getterResult)
        {
            var physicalResult = EraseOwnerTv(getterResult, state.Owners, state.References);
            selected.Ret = BirGraphValue.CopyType(physicalResult);
            if (field.Sty.HasValue) selected.Sty = BirGraphValue.CopyType(physicalResult);
        }
        return selected;
    }

    static BirFieldGet CanonicalSourceGetterField(IBirExpression value)
    {
        if (value is BirFieldGet direct) return direct;
        if (value is not BirValueBlock block || block.Stmts.OrDefault() is not [BirVariable variable]
            || block.Result.OrDefault() is not BirConditional conditional
            || variable.Name.OrDefault() is not string name || variable.Init.OrDefault() is not BirFieldGet field
            || conditional.Cond.OrDefault() is not BirUnaryOperation not || not.Op.OrDefault() != "!"
            || !IsSourceNullGuard(not.E.OrDefault(), name)
            || conditional.Then.OrDefault() is not BirLocal then || then.Name.OrDefault() != name
            || conditional.Else.OrDefault() is not BirThrowExpression) return null;
        return field;
    }

    static bool IsSourceNullGuard(IBirExpression test, string local)
    {
        // The source guard is still Kotlin object equality when the FieldDef
        // is captured. Only the comparison against null is referential.
        var (left, right) = test switch {
            BirObjectEquals equals => (equals.Lhs.OrDefault(), equals.Rhs.OrDefault()),
            BirBinaryOperation equals when equals.Op.OrDefault() == "===" => (equals.Lhs.OrDefault(), equals.Rhs.OrDefault()),
            _ => (null, null),
        };
        return SourceReferenceGuardOperand(left) is BirLocal value && value.Name.OrDefault() == local
            && KotlinEqualityLowering.IsNull(SourceReferenceGuardOperand(right));
    }

    static IBirExpression SourceReferenceGuardOperand(IBirExpression operand)
    {
        if (operand is not BirCast cast) return operand;
        var type = cast.Type.OrDefault();
        if (type is TypeNode.Nullable nullable) type = nullable.Of;
        return type is TypeNode.Fqn { Name: "kotlin.Any" or "System.Object" or "object" } ? cast.E.OrDefault() : operand;
    }
}
