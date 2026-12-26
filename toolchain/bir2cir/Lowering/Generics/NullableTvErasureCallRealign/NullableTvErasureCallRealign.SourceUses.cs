using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class NullableTvErasureCallRealign
{
    // A producer supplies only newly authored executable roots. Earlier source
    // flow already aligned the cloned local-read stamps with their declarations,
    // so these exact roots need no enclosing-method repair or visibility recapture.
    internal static void ApplyMaterialized(IEnumerable<ClosureSynthesis.MaterializedOccurrence> roots,
        DeclIndex index, ValueTypeOracle isValue, ReferenceMetadataIndex references)
    {
        _isValue = isValue ?? (_ => false);
        _refs = references;
        _sourceApplicationOrder = index.SourceApplicationOrder;
        foreach (var root in roots)
            root.Slot.Replace(SourceUseEval(root.Slot.Value, new Ctx { Idx = index }, out _));
    }

    // Delegate alignment changed these newly synthesized declarations, not the
    // enclosing file. Reflow exactly their owned bodies in the same index view.
    internal static void ApplyAfterDelegateSlotAlignment(BirClassDefinition owner, DeclIndex index,
        ValueTypeOracle isValue, ReferenceMetadataIndex references)
    {
        _isValue = isValue ?? (_ => false);
        _refs = references;
        _sourceApplicationOrder = index.SourceApplicationOrder;
        SourceUseOwner(owner, index);
    }

    // The declaration changed after initial flow; retain the same captured
    // facts and per-file visibility view for this explicit capability entry.
    internal static void ApplyAfterDelegateSlotAlignment(BirFileDeclaration file, DeclIndex index,
        ValueTypeOracle isValue, ReferenceMetadataIndex references)
        => ApplySourceUses(file, index, isValue, references);

    internal static BirFileDeclaration ApplySourceUses(BirFileDeclaration file, DeclIndex index,
        ValueTypeOracle isValue, ReferenceMetadataIndex references)
    {
        _isValue = isValue ?? (_ => false);
        _refs = references;
        _sourceApplicationOrder = index.SourceApplicationOrder;
        foreach (var method in file.Methods.OrEmpty()) SourceUseMethod(method, index, null);
        foreach (var owner in file.Types.OrEmpty()) SourceUseOwner(owner, index);
        return file;
    }

    // MCS has supplied the selected referenced owner. Reuse the original
    // per-file view, including its source application order/admission ceiling;
    // neither the declaration snapshot nor source flow is rediscovered here.
    internal static BirFileDeclaration ApplyAfterReferencedOwnerBinding(BirFileDeclaration file, DeclIndex index,
        ValueTypeOracle isValue, ReferenceMetadataIndex references)
        => ApplySourceUses(file, index, isValue, references);

    static void SourceUseOwner(IBirTypeDeclaration owner, DeclIndex index)
    {
        var frame = NullableRepresentationViews.TypeFacts((BirGraphValue)owner)?.NullableFrame;
        foreach (var constructor in owner.Ctors.OrEmpty())
        {
            var context = SourceUseContext(index, constructor.Params.OrEmpty(), null, frame, null);
            var identity = constructor.DelegationDeclarationId.OrDefault();
            if (constructor.BaseArgs.HasValue)
            {
                var selected = SelectConstructorUse(owner.Base.OrDefault() as TypeNode.Fqn, identity, constructor.LocalCtorIndex, index);
                SourceDelegation(constructor.BaseArgs.Value, selected.Parameters, selected.OwnerArguments, context);
            }
            if (constructor.ThisArgs.HasValue)
            {
                var own = new TypeNode.Fqn(owner.Name.OrDefault());
                var selected = SelectConstructorUse(own, identity, constructor.LocalCtorIndex, index);
                var arity = owner.TypeParams.OrEmpty().Length;
                var ownArguments = arity == 0 ? null : Enumerable.Range(0, arity)
                    .Select(position => (TypeNode)new TypeNode.Tv("type", position)).ToArray();
                SourceDelegation(constructor.ThisArgs.Value, selected.Parameters, ownArguments, context);
            }
            SourceUseStatements(constructor.Body.OrEmpty(), context);
        }
        foreach (var method in owner.Methods.OrEmpty()) SourceUseMethod(method, index, frame);
    }

    static Ctx SourceUseContext(DeclIndex index, BirParameter[] parameters, TypeNode result,
        NullableRepresentationFrame owner, NullableRepresentationFrame method)
    {
        var context = new Ctx { Idx = index, Ret = result, OwnerNullableFrame = owner, MethodNullableFrame = method };
        foreach (var parameter in parameters)
            if (parameter.Binding.HasValue && parameter.Type.HasValue)
                context.Env[parameter.Binding.Value] = parameter.Type.Value;
        return context;
    }

    static void SourceUseMethod(BirFunctionDeclaration method, DeclIndex index, NullableRepresentationFrame owner)
        => SourceUseStatements(method.Body.OrEmpty(), SourceUseContext(index, method.Params.OrEmpty(),
            method.Ret.OrDefault(), owner, method.NullableRepresentationFrame.OrDefault()));

    static void SourceUseStatements(IBirStatement[] statements, Ctx context)
    {
        for (var index = 0; index < statements.Length; index++)
            statements[index] = (IBirStatement)SourceUseEval((BirGraphValue)statements[index], context, out _);
    }

    static OptionalField<IBirExpression> SourceUseEdge(OptionalField<IBirExpression> edge, Ctx context, out TypeNode type)
    {
        type = null;
        return edge.HasValue ? OptionalField<IBirExpression>.Of((IBirExpression)SourceUseEval(
            (BirGraphValue)edge.Value, context, out type)) : edge;
    }

    static void SourceUseChildren(BirGraphValue node, Ctx context, params string[] excluded)
    {
        node.VisitSourceChildren((field, role, slot) => {
            if (excluded.Contains(field) || field is "attrs" or "overrides"
                || role is BirGenericFrameRole.ReferencedDeclaration or BirGenericFrameRole.ResolvedDeclaration
                    or BirGenericFrameRole.OverrideDeclaration or BirGenericFrameRole.FrozenSourceFact
                    or BirGenericFrameRole.StorageSourceType) return;
            slot.Replace(SourceUseEval(slot.Value, context, out _));
        }, region => {
            // Suspend-lambda bodies still exist at this clock. Like the
            // remaining declared-use capability, flow their executable regions
            // as well as construction operands; later synthesis does not
            // replace this source-use analysis.
            // A suspend lambda returns an object to the coroutine, not the
            // result of the enclosing function.
            var enclosing = context.Ret;
            if (node is BirNewSuspendLambda) context.Ret = null;
            SourceUseStatements(region.Statements, context);
            if (region.Result is { } result) result.Replace(SourceUseEval(result.Value, context, out _));
            context.Ret = enclosing;
        });
    }

    static BirGraphValue SourceUseEval(BirGraphValue node, Ctx context, out TypeNode type)
    {
        type = null;
        if (node == null || node is IBirExecutablePayload or BirMemberReference or BirAttribute
            or BirParameter or BirTypeParameter or BirFunctionDeclaration or BirConstructor or IBirTypeDeclaration)
            return node;
        switch (node)
        {
            case BirVariable variable:
            {
                variable.Init = SourceUseEdge(variable.Init, context, out var initializer);
                if (!variable.Binding.HasValue) return node;
                var declared = variable.Type.OrDefault();
                if (declared != null && initializer != null && !initializer.Equals(declared))
                {
                    // Platform nullability is flexible: retain the actual
                    // initializer representation rather than inserting a seam.
                    if (declared is TypeNode.Oblivious platform && (initializer.Equals(platform.Of)
                        || initializer is TypeNode.Nullable nullable && nullable.Of.Equals(platform.Of)))
                        variable.Type = BirGraphValue.CopyType(initializer);
                    else if (SourceCoerce(variable.Init.OrDefault(), initializer, declared) is { } conversion)
                        variable.Init = OptionalField<IBirExpression>.Of(conversion);
                    else if (IsObjectErasureOf(initializer, declared)) variable.Type = BirGraphValue.CopyType(initializer);
                }
                context.Env[variable.Binding.Value] = variable.Type.OrDefault() ?? initializer;
                return node;
            }
            case BirLocal local:
            {
                type = local.Binding.HasValue ? context.Env.GetValueOrDefault(local.Binding.Value) : null;
                if (type != null) SourceRestamp(local, type);
                type ??= local.ResultTypeStamp;
                return node;
            }
            case BirConstant constant:
            {
                type = constant.Type.OrDefault(); return node;
            }
            case BirCast cast:
            {
                cast.E = SourceUseEdge(cast.E, context, out _);
                type = cast.Type.OrDefault(); return node;
            }
            case BirNew construction:
            {
                return SourceUseNew(construction, context, out type);
            }
            case BirCallStatic call:
            {
                return SourceUseStaticCall(call, context, out type);
            }
            case BirCallInstance call:
            {
                return SourceUseInstanceCall(call, context, out type);
            }
            case BirGraphNode operation when IsClrBoundKind(operation.Tag):
            {
                return SourceUseClrCall(operation, context, out type);
            }
            case BirGraphNode operation when ClrBoundNode.IsMemberAccess(operation.Tag):
            {
                return SourceUseClrAccess(operation, context, out type);
            }
            case BirArrayGet access:
            {
                access.Array = SourceUseEdge(access.Array, context, out var array);
                access.Index = SourceUseEdge(access.Index, context, out _);
                if (array is TypeNode.Array flowed)
                {
                    if (access.Elem.HasValue && !access.Elem.Value.Equals(flowed.Elem) && IsObjectErasureOf(flowed.Elem, access.Elem.Value))
                    { access.Elem = BirGraphValue.CopyType(flowed.Elem); SourceRestamp(access, flowed.Elem); }
                    type = flowed.Elem;
                }
                else type = access.Elem.OrDefault();
                return node;
            }
            case BirDelegateInvoke invoke:
            {
                return SourceUseDelegate(invoke, context, out type);
            }
            case BirFieldGet field:
            {
                field.Recv = SourceUseEdge(field.Recv, context, out _);
                type = SelectFieldSlot(field, field.OwnerType.OrDefault(), context.Idx);
                if (type == null) { type = field.Type.OrDefault(); return node; }
                if (field.Type.HasValue && !field.Type.Value.Equals(type) && IsObjectErasureOf(type, field.Type.Value))
                { field.Type = BirGraphValue.CopyType(type); SourceRestamp(field, type); }
                else if (field.Sty.HasValue && !field.Sty.Value.Equals(type) && IsObjectErasureOf(type, field.Sty.Value)) SourceRestamp(field, type);
                return node;
            }
            case BirSetLocal set:
            {
                set.Value = SourceUseEdge(set.Value, context, out var value);
                if (set.Binding.HasValue && context.Env.GetValueOrDefault(set.Binding.Value) is { } target
                    && SourceCoerce(set.Value.OrDefault(), value, target) is { } wrapped)
                    set.Value = OptionalField<IBirExpression>.Of(wrapped);
                return node;
            }
            case BirSetField set:
            {
                set.Recv = SourceUseEdge(set.Recv, context, out _);
                set.Value = SourceStore(set.Value, SelectFieldSlot(set, set.OwnerType.OrDefault(), context.Idx), context);
                return node;
            }
            case BirFieldSetExpression set:
            {
                set.Recv = SourceUseEdge(set.Recv, context, out _);
                set.Value = SourceStore(set.Value, SelectFieldSlot(set, set.OwnerType.OrDefault(), context.Idx), context);
                return node;
            }
            case BirStaticFieldSet set:
            {
                set.Value = SourceStore(set.Value, SelectFieldSlot(set, set.OwnerType.OrDefault(), context.Idx), context);
                return node;
            }
            case BirArraySet set:
            {
                set.Array = SourceUseEdge(set.Array, context, out var array);
                set.Index = SourceUseEdge(set.Index, context, out _);
                set.Value = SourceUseEdge(set.Value, context, out var value);
                if (array is TypeNode.Array flowed)
                {
                    if (set.Elem.HasValue && !set.Elem.Value.Equals(flowed.Elem) && IsObjectErasureOf(flowed.Elem, set.Elem.Value))
                        set.Elem = BirGraphValue.CopyType(flowed.Elem);
                    if (SourceCoerce(set.Value.OrDefault(), value, set.Elem.OrDefault() ?? flowed.Elem) is { } wrapped)
                        set.Value = OptionalField<IBirExpression>.Of(wrapped);
                }
                return node;
            }
            case BirReturn result:
            {
                result.Value = SourceStore(result.Value, context.Ret, context); return node;
            }
            case BirReturnExpression result:
            {
                result.Value = SourceStore(result.Value, context.Ret, context); return node;
            }
            case BirConditional conditional:
            {
                conditional.Cond = SourceUseEdge(conditional.Cond, context, out _);
                conditional.Then = SourceUseEdge(conditional.Then, context, out var thenType);
                conditional.Else = SourceUseEdge(conditional.Else, context, out var elseType);
                type = conditional.Type.OrDefault();
                if (type == null) { type = thenType ?? elseType; return node; }
                if (SourceCoerce(conditional.Then.OrDefault(), thenType, type) is { } thenValue)
                    conditional.Then = OptionalField<IBirExpression>.Of(thenValue);
                if (SourceCoerce(conditional.Else.OrDefault(), elseType, type) is { } elseValue)
                    conditional.Else = OptionalField<IBirExpression>.Of(elseValue);
                return node;
            }
            case BirNewArray array:
            {
                SourceArrayElements(array.Elems.OrDefault(), array.Elem.OrDefault(), context); type = array.Elem.HasValue ? new TypeNode.Array(array.Elem.Value) : null; return node;
            }
            case BirNewArraySized array:
            {
                array.Size = SourceUseEdge(array.Size, context, out _);
                type = array.Elem.HasValue ? new TypeNode.Array(array.Elem.Value) : null; return node;
            }
            case BirNewArrayInit array:
            {
                array.Size = SourceUseEdge(array.Size, context, out _);
                array.Init = SourceUseEdge(array.Init, context, out _);
                type = array.Elem.HasValue ? new TypeNode.Array(array.Elem.Value) : null; return node;
            }
            case BirForArray loop:
            {
                loop.Array = SourceUseEdge(loop.Array, context, out var array);
                if (array is TypeNode.Array flowed && loop.Elem.HasValue && !loop.Elem.Value.Equals(flowed.Elem)
                    && IsObjectErasureOf(flowed.Elem, loop.Elem.Value)) loop.Elem = BirGraphValue.CopyType(flowed.Elem);
                if (loop.Binding.HasValue && loop.Elem.HasValue) context.Env[loop.Binding.Value] = loop.Elem.Value;
                SourceUseStatements(loop.Body.OrEmpty(), context); return node;
            }
            // The type field of a classifier operation is the tested type,
            // not the expression result (Boolean for is, T? for as?).
            case BirIsInstance or BirInstanceOrNull:
                SourceUseChildren(node, context);
                type = BirNodeType.Of((BirGraphNode)node);
                return node;
            case BirNullableHasValue nullable:
            {
                nullable.E = SourceNullableRead(nullable.E, nullable.Elem.OrDefault(), context);
                type = new TypeNode.Fqn("kotlin.Boolean"); return node;
            }
            case BirNullableValue nullable:
            {
                nullable.E = SourceNullableRead(nullable.E, nullable.Elem.OrDefault(), context);
                type = nullable.Elem.OrDefault(); return node;
            }
            case BirValueBlock block:
            {
                SourceUseStatements(block.Stmts.OrEmpty(), context);
                block.Result = SourceUseEdge(block.Result, context, out type); return node;
            }
            default:
            {
                SourceUseChildren(node, context);
                type = SourceOwnType(node, "type") ?? SourceOwnType(node, "dynRet") ?? SourceOwnType(node, "ret");
                return node;
            }
        }
    }

    static IBirExpression SourceCoerce(IBirExpression value, TypeNode source, TypeNode target, bool exactProperty = false)
        => CoerceForOwnedFixedSlot(value, source, target, _isValue, _refs, exactProperty);

    static OptionalField<IBirExpression> SourceStore(OptionalField<IBirExpression> value, TypeNode target, Ctx context)
    {
        value = SourceUseEdge(value, context, out var source);
        return SourceCoerce(value.OrDefault(), source, target) is { } wrapped ? OptionalField<IBirExpression>.Of(wrapped) : value;
    }

    static void SourceArrayElements(IBirExpression[] elements, TypeNode element, Ctx context)
    {
        if (elements == null) return;
        for (var index = 0; index < elements.Length; index++)
        {
            elements[index] = (IBirExpression)SourceUseEval((BirGraphValue)elements[index], context, out var source);
            elements[index] = SourceCoerce(elements[index], source, element) ?? elements[index];
        }
    }

    static OptionalField<IBirExpression> SourceNullableRead(OptionalField<IBirExpression> value, TypeNode element, Ctx context)
    {
        value = SourceUseEdge(value, context, out var source);
        if (element == null || value.OrDefault() is not BirGraphNode graph) return value;
        var selection = SelectObjectSlotCoercion(graph.Tag, graph is BirCast cast ? cast.Type.OrDefault() : null,
            source, new TypeNode.Nullable(element), false, _isValue);
        return selection.Kind == SlotCoercionKind.Cast ? new BirCast { Type = selection.Type,
            E = OptionalField<IBirExpression>.Of(value.Value) } : value;
    }
}
