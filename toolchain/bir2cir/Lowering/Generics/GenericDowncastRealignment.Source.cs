using System.Collections.Immutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class GenericDowncastRealignment
{
    internal static void Apply(BirFileDeclaration root, IReadOnlyDictionary<string, Def> defs, ReferenceMetadataIndex refs = null)
    {
        var originalTargets = new Dictionary<BirCast, TypeNode.Fqn>(ReferenceEqualityComparer.Instance);
        RewriteCasts(root);
        Align(root, ImmutableDictionary<BirLocalBinding, TypeNode.Fqn>.Empty);

        void RewriteCasts(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            // Preserve this owner's pre-order cast decision: child realignment
            // must not become a new source-type inference for its parent.
            if (node is BirCast { Type.HasValue: true, Type.Value: TypeNode.Fqn target } cast
                && SourceExpressionType(cast.E.OrDefault() as BirGraphValue) is TypeNode.Fqn source
                && Realign(target, source, defs, refs) is TypeNode.Fqn aligned)
            {
                originalTargets.Add(cast, target);
                cast.Type = aligned;
            }
            node.VisitOwnChildSlots((_, role, slot) => {
                if (!NullableRepresentationViews.Frozen(role)) RewriteCasts(slot.Value);
            });
        }

        void Align(BirGraphValue node, ImmutableDictionary<BirLocalBinding, TypeNode.Fqn> locals)
        {
            if (node is IBirExecutablePayload) return;
            if (node is BirVariable { Init.HasValue: true,
                    Init.Value: BirCast { Type.HasValue: true, Type.Value: TypeNode.Fqn type } init } variable
                && originalTargets.TryGetValue(init, out var original) && variable.Type.OrDefault() == original)
                variable.Type = BirGraphValue.CopyType(type);
            if (node is BirCallInstance { Recv.HasValue: true, Recv.Value: BirLocal { Binding.HasValue: true } local,
                    OwnerType.HasValue: true, OwnerType.Value: TypeNode.Fqn owner } call
                && locals.TryGetValue(local.Binding.Value, out var actual) && SameDefinition(actual, owner, refs))
                call.Target = call.Target.WithOwnerType(owner with { Args = actual.Args.Select(BirGraphValue.CopyType).ToArray() });

            var childScope = locals;
            node.VisitSourceParameterBindings((binding, _) => childScope = childScope.Remove(binding));
            node.VisitSourceChildren((_, role, slot) => {
                if (!NullableRepresentationViews.Frozen(role)) Align(slot.Value, childScope);
            }, region => {
                var current = childScope;
                foreach (var statement in region.Statements)
                {
                    Align((BirGraphValue)statement, current);
                    if (statement is BirVariable { Binding.HasValue: true } declared)
                    {
                        current = current.Remove(declared.Binding.Value);
                        if (declared.Init.OrDefault() is BirCast { Type.HasValue: true, Type.Value: TypeNode.Fqn selected } initCast
                            && originalTargets.ContainsKey(initCast) && declared.Type.OrDefault() == selected)
                            current = current.SetItem(declared.Binding.Value, selected);
                    }
                }
                if (region.Result is { } result) Align(result.Value, current);
            });
        }
    }

    // Ret then own type is this pass's existing read policy, not Sty-first
    // static type inference. The old unproduced `stype` spelling has no model.
    static TypeNode SourceExpressionType(BirGraphValue expression)
    {
        TypeNode result = null, own = null;
        expression?.VisitOwnTypeFields((field, type) => {
            if (field == "ret") result = type;
            else if (field == "type") own = type;
        });
        return result ?? own;
    }
}
