using DotKt.Bir.Lowering;

// DeepClone is also used for inspection and for replacement of one occurrence.
// Only an actual executable instantiation creates independent local binders.
static class ExecutableLocalBindings
{
    internal static T Instantiate<T>(T source) where T : BirGraphValue
    {
        if (source == null) return null;
        var copy = (T)source.DeepClone();
        Freshen(copy);
        return copy;
    }

    internal static void Freshen(params BirGraphValue[] detachedRoots)
    {
        var owned = Owned(detachedRoots);
        if (owned.Count == 0) return;
        var bindings = owned.ToDictionary(binding => binding, _ => new BirLocalBinding());
        Replace(detachedRoots, bindings);
    }

    internal static bool AlphaEquivalent(BirGraphValue left, BirGraphValue right, Action<BirGraphValue> normalize = null)
    {
        if (left.StructurallyEquals(right)) return true;
        if (left.GetType() != right.GetType()) return false;
        var leftOwned = Owned([left]);
        var rightOwned = Owned([right]);
        if (leftOwned.Count != rightOwned.Count) return false;
        var shared = Enumerable.Range(0, leftOwned.Count).Select(_ => new BirLocalBinding()).ToArray();
        return Align(left, leftOwned).StructurallyEquals(Align(right, rightOwned));

        BirGraphValue Align(BirGraphValue graph, List<BirLocalBinding> owned)
        {
            var copy = graph.DeepClone();
            Replace([copy], owned.Select((binding, index) => (binding, replacement: shared[index]))
                .ToDictionary(entry => entry.binding, entry => entry.replacement));
            normalize?.Invoke(copy);
            return copy;
        }
    }

    static List<BirLocalBinding> Owned(BirGraphValue[] roots)
    {
        var ordered = new List<BirLocalBinding>();
        var seen = new HashSet<BirLocalBinding>();
        foreach (var root in roots)
            WalkRoot(root, node => node.VisitLocalBindings((role, binding) => {
                if (role == BirLocalBindingRole.Binder && seen.Add(binding)) ordered.Add(binding);
            }));
        return ordered;
    }

    static void Replace(BirGraphValue[] roots, IReadOnlyDictionary<BirLocalBinding, BirLocalBinding> bindings)
    {
        if (bindings.Count == 0) return;
        foreach (var root in roots)
            WalkRoot(root, node => node.RewriteLocalBindingsInPlace((_, binding) => bindings.GetValueOrDefault(binding, binding)));
    }

    static void WalkRoot(BirGraphValue root, Action<BirGraphValue> visit)
    {
        if (root == null) return;
        // The selected envelope may itself be instantiated. Nested opaque
        // templates have their own boundary and are not instantiated here.
        visit(root);
        root.VisitChildren(Walk);

        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload or BirDefaultCarrier or BirDefaultBody) return;
            visit(node);
            node.VisitChildren(Walk);
        }
    }
}
