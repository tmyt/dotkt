using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ArrayConstructionLowering
{
    public static BirFileDeclaration Apply(BirFileDeclaration root, ReferenceMetadataIndex refs = null)
    {
        Walk(new BirGraphSlot(() => root, _ => throw new InvalidOperationException("A file is not an array operation")),
            ImmutableDictionary<BirLocalBinding, TypeNode>.Empty);
        return root;
    }

    static ImmutableDictionary<BirLocalBinding, TypeNode> Walk(BirGraphSlot slot, ImmutableDictionary<BirLocalBinding, TypeNode> scope)
    {
        var node = slot.Value;
        if (node == null || node is IBirExecutablePayload) return scope;
        if (node is BirForArray loop)
        {
            // This operation owns the ordering: derive from the ORIGINAL array,
            // then lower that array, bind the variable in the body only, and
            // finally stamp the loop. An already-stamped elem is not a new
            // source-type authority for deriving the body's variable type.
            var element = DeriveArrayElem(loop.Array.OrDefault(), scope);
            if (loop.Array.HasValue)
                scope = Walk(new BirGraphSlot(() => (BirGraphValue)loop.Array.Value,
                    next => loop.Array = OptionalField<IBirExpression>.Of((IBirExpression)next)), scope);
            var bodyScope = element != null && loop.Binding.HasValue
                ? scope.SetItem(loop.Binding.Value, element) : scope;
            foreach (var index in Enumerable.Range(0, loop.Body.OrEmpty().Length))
                bodyScope = Walk(new BirGraphSlot(() => (BirGraphValue)loop.Body.Value[index],
                    next => loop.Body.Value[index] = (IBirStatement)next), bodyScope);
            if (element != null && !loop.Elem.HasValue)
            {
                loop.Elem = OptionalField<TypeNode>.Of(element);
                // Match the operation's canonical authored fields when the
                // source omitted them; physical loop IDs are assigned later.
                if (!loop.Label.IsPresent) loop.Label = OptionalField<string>.Null;
                if (!loop.Var.IsPresent) loop.Var = OptionalField<string>.Null;
                if (!loop.Body.IsPresent) loop.Body = OptionalField<IBirStatement[]>.Null;
                loop.LoopId = default;
            }
            return scope;
        }
        var outgoing = SourceGraphRewrite.VisitChildren(node, scope, Walk, parameterFact: type => type);
        var rewritten = Lower(node, scope);
        if (!ReferenceEquals(rewritten, node)) slot.Replace(rewritten);
        return rewritten is BirVariable { Binding.HasValue: true, Type.HasValue: true } variable
            ? outgoing.SetItem(variable.Binding.Value, variable.Type.Value) : outgoing;
    }

    static BirGraphValue Lower(BirGraphValue node, IReadOnlyDictionary<BirLocalBinding, TypeNode> scope)
    {
        if (node is BirNewArrayInit existing && !existing.FuncType.HasValue
            && InitializerType(existing.Init.OrDefault()) is { } existingInitializer)
            existing.FuncType = OptionalField<TypeNode>.Of(existingInitializer);
        if (node is BirNew construction && construction.Type.OrDefault() is TypeNode.Fqn { Args: null } owner
            && ArrayElementOf(owner) is { } element)
        {
            var args = construction.Args.OrEmpty();
            if (args.Length == 2)
            {
                var functionType = construction.ArgTypes.OrDefault() is { Length: > 1 } declared
                    ? declared[1] : InitializerType(args[1]);
                return new BirNewArrayInit {
                    Elem = element, Size = OptionalField<IBirExpression>.Of(args[0]),
                    Init = OptionalField<IBirExpression>.Of(args[1]),
                    FuncType = functionType == null ? default : OptionalField<TypeNode>.Of(functionType),
                };
            }
            if (args.Length == 1)
            {
                if (construction.ArgTypes.OrDefault() is { Length: 1 } declared && IsArrayTypeNode(declared[0]))
                    return construction;
                return new BirNewArraySized { Elem = element, Size = OptionalField<IBirExpression>.Of(args[0]) };
            }
            return construction;
        }
        if (node is BirArrayGet get && !get.Elem.HasValue && DeriveArrayElem(get.Array.OrDefault(), scope) is { } getElement)
            get.Elem = OptionalField<TypeNode>.Of(getElement);
        else if (node is BirArraySet set && !set.Elem.HasValue && DeriveArrayElem(set.Array.OrDefault(), scope) is { } setElement)
            set.Elem = OptionalField<TypeNode>.Of(setElement);
        return node;
    }

    static TypeNode InitializerType(IBirExpression expression) => (expression as BirGraphValue)?.FunctionTypeStamp;
    static TypeNode DeriveArrayElem(IBirExpression expression, IReadOnlyDictionary<BirLocalBinding, TypeNode> scope)
        => expression == null ? null : ArrayElementOf(BirGraphStaticType.Surface(expression, scope));
}
