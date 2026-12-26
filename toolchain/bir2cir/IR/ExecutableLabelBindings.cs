using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A copied executable region owns its declared transfer targets, not the
// targets it references in the surrounding executable.
static class ExecutableLabelBindings
{
    static int LabelId(BirGraphValue node) => node switch {
        BirLabel label => label.Id.OrDefault(-1), BirGoto jump => jump.Id.OrDefault(-1),
        BirBranchIf jump => jump.Id.OrDefault(-1), _ => -1,
    };

    internal static int MaxId(BirGraphValue root)
    {
        var maximum = -1;
        root.Visit(node => maximum = Math.Max(maximum, LabelId(node)));
        return maximum;
    }

    internal sealed class Frame(BirGraphValue root)
    {
        bool seeded;
        int maximum = -1;

        // Operands can already have been moved into an uninstalled preamble
        // when the first copy needs labels. Keep those visited IDs reserved.
        internal void Observe(BirGraphValue node) => maximum = Math.Max(maximum, LabelId(node));

        int Allocate()
        {
            if (!seeded)
            {
                void Visit(BirGraphSlot slot)
                {
                    Observe(slot.Value);
                    slot.Value.VisitCurrentFrameSlots(Visit);
                }
                root.VisitChildSlots(Visit);
                seeded = true;
            }
            return ++maximum;
        }

        internal IBirExpression Instantiate(IBirExpression selected)
        {
            var copy = ExecutableLocalBindings.Instantiate((BirGraphValue)selected);
            // The two physical branches remain in disjoint lexical loop scopes.
            // Only numbered targets are shared across the whole executable.
            Freshen(Allocate, (node, visit) => node.VisitCurrentFrameSlots(visit), renameLoops: false, copy);
            return (IBirExpression)copy;
        }
    }

    internal static void Freshen(Func<int> allocate, Action<BirGraphValue, Action<BirGraphSlot>> visitChildren,
        bool renameLoops, params BirGraphValue[] roots)
    {
        Dictionary<int, int> labels = null;
        Dictionary<string, string> loops = null;
        void Collect(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return;
            if (node is BirLabel { Id.HasValue: true } label)
                (labels ??= new()).TryAdd(label.Id.Value, 0);
            var target = !renameLoops ? null : node switch {
                BirForIn loop => loop.Label.OrDefault(), BirForArray loop => loop.Label.OrDefault(), _ => null,
            };
            if (target != null) (loops ??= new(StringComparer.Ordinal)).TryAdd(target, null);
            visitChildren(node, slot => Collect(slot.Value));
        }
        foreach (var root in roots) Collect(root);
        if (labels == null && loops == null) return;
        if (labels != null) foreach (var id in labels.Keys.ToArray()) labels[id] = allocate();
        if (loops != null) foreach (var loop in loops.Keys.ToArray()) loops[loop] = "inline$loop$" + allocate();
        void Apply(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return;
            switch (node)
            {
                case BirLabel { Id.HasValue: true } label: label.Id = labels[label.Id.Value]; break;
                case BirGoto { Id.HasValue: true } jump when labels != null && labels.TryGetValue(jump.Id.Value, out var next):
                    jump.Id = next; break;
                case BirBranchIf { Id.HasValue: true } jump when labels != null && labels.TryGetValue(jump.Id.Value, out var next):
                    jump.Id = next; break;
                case BirForIn { Label.HasValue: true } loop when renameLoops: loop.Label = loops[loop.Label.Value]; break;
                case BirForArray { Label.HasValue: true } loop when renameLoops: loop.Label = loops[loop.Label.Value]; break;
                case BirBreak { Label.HasValue: true } jump when loops != null && loops.TryGetValue(jump.Label.Value, out var next):
                    jump.Label = next; break;
                case BirContinue { Label.HasValue: true } jump when loops != null && loops.TryGetValue(jump.Label.Value, out var next):
                    jump.Label = next; break;
            }
            visitChildren(node, slot => Apply(slot.Value));
        }
        foreach (var root in roots) Apply(root);
    }
}
