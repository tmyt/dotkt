using System;
using System.Collections.Generic;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Source-surface policy over the shared owning node-local deriver. Only lexical
// locals and the surface representation of arrays belong to this reader.
static class BirGraphStaticType
{
    // Recognition asks for the value below a source cast, rather than its
    // declared cast surface. Keep nullable-value extraction's exact element.
    internal static TypeNode Value(IBirExpression node, IReadOnlyDictionary<BirLocalBinding, TypeNode> locals)
        => node switch {
            BirCast { E.HasValue: true } cast => Value(cast.E.Value, locals),
            BirNullableValue { E.HasValue: true } value => value.Elem.OrDefault() ?? Value(value.E.Value, locals),
            _ => Surface(node, locals),
        };

    internal static TypeNode Surface(IBirExpression node, IReadOnlyDictionary<BirLocalBinding, TypeNode> locals)
        => Surface(node as BirGraphValue, locals);

    internal static TypeNode Surface(BirGraphValue node, IReadOnlyDictionary<BirLocalBinding, TypeNode> locals)
        => SurfaceWithLookup(node, binding => locals.GetValueOrDefault(binding));

    internal static TypeNode SurfaceWithLookup(BirGraphValue node, Func<BirLocalBinding, TypeNode> lookup)
    {
        if (node == null) return null;
        if (node is BirValueBlock block)
        {
            if (block.Type.HasValue) return block.Type.Value;
            var inner = new Dictionary<BirLocalBinding, TypeNode>();
            foreach (var statement in block.Stmts.OrEmpty())
                if (statement is BirVariable { Binding.HasValue: true, Type.HasValue: true } variable)
                    inner[variable.Binding.Value] = variable.Type.Value;
            return SurfaceWithLookup(block.Result.OrDefault() as BirGraphValue,
                binding => inner.TryGetValue(binding, out var declared) ? declared : lookup(binding));
        }
        if (node.ResultTypeStamp is { } stamp) return stamp;
        TypeNode Array(TypeNode element) => element == null ? null : new TypeNode.Fqn("kotlin.Array", new[] { element });
        return node switch {
            BirLocal local => local.Binding.HasValue ? lookup(local.Binding.Value) : null,
            BirNewArray value => Array(value.Elem.OrDefault()),
            BirNewArrayInit value => Array(value.Elem.OrDefault()),
            BirNewArraySized value => Array(value.Elem.OrDefault()),
            BirSpreadConcat value => Array(value.Elem.OrDefault()),
            BirEnumValues value => Array(value.Type.OrDefault()),
            _ => BirNodeType.Of(node as BirGraphNode, value => SurfaceWithLookup(value as BirGraphValue, lookup),
                BirTypeLowering.PrimitiveArrayElement),
        };
    }
}
