using DotKt.Bir.Lowering;

// Adapter formals and internal locals are cloned as one instance. Replace
// selected formal uses only; a loop, catch or lambda binder has its own key.
static class ConstructorAdapterLocals
{
    internal static BirConstructorAdapterPayload Materialize(BirConstructorAdapterPayload source, BirLocal[] arguments)
    {
        var instance = ExecutableLocalBindings.Instantiate(source);
        // A terminal argument may call a helper declared in the preamble.
        LexicalDeclarationIds.Freshen(instance.Statements.Value.Cast<BirGraphValue>()
            .Concat(instance.Arguments.Value.Cast<BirGraphValue>()).ToArray());
        var inputs = instance.Parameters.Value.Zip(arguments).ToDictionary(pair => pair.First, pair => pair.Second);
        return Rewrite(instance, inputs);
    }

    static T Rewrite<T>(T instance, IReadOnlyDictionary<BirLocalBinding, BirLocal> inputs) where T : BirGraphValue
    {
        BirGraphValue Visit(BirGraphValue node)
        {
            if (node is IBirExecutablePayload or BirDefaultCarrier or BirDefaultBody) return node;
            if (node is BirLocal { Binding.HasValue: true } read && inputs.TryGetValue(read.Binding.Value, out var supplied))
                return supplied.DeepClone();
            node.RewriteLocalBindingsInPlace((role, binding) =>
                role == BirLocalBindingRole.Use && inputs.TryGetValue(binding, out var replacement) ? replacement.Binding.Value : binding);
            node.VisitChildSlots(slot => slot.Replace(Visit(slot.Value)));
            return node;
        }

        instance.VisitChildSlots(slot => slot.Replace(Visit(slot.Value)));
        return instance;
    }
}
