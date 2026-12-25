using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class InlineExpansion
{
    static IBirExpression HygieneClone(IBirExpression expression) => expression == null ? null
        : (IBirExpression)((BirGraphValue)expression).DeepClone();

    internal void FreshenLabelsJoint(params BirGraphValue[] roots)
    {
        var labels = new Dictionary<int, int>();
        var loops = new Dictionary<string, string>(StringComparer.Ordinal);
        void Collect(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return;
            if (node is BirLabel { Id.HasValue: true } label) labels.TryAdd(label.Id.Value, 0);
            // Freshen only loops owned by this copy. An inline argument can
            // transfer to an enclosing loop that is not part of the splice.
            var target = node switch {
                BirForIn loop => loop.Label.OrDefault(), BirForArray loop => loop.Label.OrDefault(), _ => null,
            };
            if (target != null) loops.TryAdd(target, null);
            WithoutSyntheticDeclarationSlots(node, slot => Collect(slot.Value));
        }
        foreach (var root in roots) Collect(root);
        foreach (var label in labels.Keys.ToArray()) labels[label] = Pass.NextLabel();
        foreach (var loop in loops.Keys.ToArray()) loops[loop] = "inline$loop$" + Pass.NextLabel();
        void Apply(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return;
            switch (node)
            {
                case BirLabel { Id.HasValue: true } value when labels.TryGetValue(value.Id.Value, out var next): value.Id = next; break;
                case BirGoto { Id.HasValue: true } value when labels.TryGetValue(value.Id.Value, out var next): value.Id = next; break;
                case BirBranchIf { Id.HasValue: true } value when labels.TryGetValue(value.Id.Value, out var next): value.Id = next; break;
                case BirForIn { Label.HasValue: true } loop: loop.Label = loops[loop.Label.Value]; break;
                case BirForArray { Label.HasValue: true } loop: loop.Label = loops[loop.Label.Value]; break;
                case BirBreak { Label.HasValue: true } jump when loops.TryGetValue(jump.Label.Value, out var next): jump.Label = next; break;
                case BirContinue { Label.HasValue: true } jump when loops.TryGetValue(jump.Label.Value, out var next): jump.Label = next; break;
            }
            WithoutSyntheticDeclarationSlots(node, slot => Apply(slot.Value));
        }
        foreach (var root in roots) Apply(root);
    }

    internal BirGraphValue RewriteLocalRefs(BirGraphValue node,
        IReadOnlyDictionary<BirLocalBinding, IBirExpression> substitutions)
    {
        if (node == null || substitutions.Count == 0 || node is IBirExecutablePayload or BirDefaultCarrier) return node;
        if (node is BirNewSuspendLambda or BirInlineLambda)
        {
            // A caller substitution reaches construction operands only. In
            // particular an inner binding is not its target. The capture
            // descriptor keeps the exact selection its own body uses.
            node.VisitCurrentFrameSlots(slot => slot.Replace(RewriteLocalRefs(slot.Value, substitutions)));
            return node;
        }
        // A byref load/store already owns a pointer operand. A read of a
        // ref-holding slot stays a read; an address of a value is an explicit BirByRefOf.
        WithoutSyntheticDeclarationSlots(node, slot => slot.Replace(RewriteLocalRefs(slot.Value, substitutions)));
        if (node is BirLocal { Binding.HasValue: true } read && substitutions.TryGetValue(read.Binding.Value, out var replacement))
            return ExecutableLocalBindings.Instantiate((BirGraphValue)replacement);
        if (node is BirSetLocal { Binding.HasValue: true } write && substitutions.TryGetValue(write.Binding.Value, out var target))
            write.Binding = target is BirLocal { Binding.HasValue: true } local ? local.Binding
                : throw new NotSupportedException("inline splice: a written parameter was not bound to a local location");
        return node;
    }

    internal HashSet<BirLocalBinding> AssignedLocals(params BirGraphValue[] roots)
    {
        var found = new HashSet<BirLocalBinding>();
        void Walk(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload or BirDefaultCarrier) return;
            if (node is BirSetLocal { Binding.HasValue: true } write) found.Add(write.Binding.Value);
            VisitCaptureOperands(node, slot => Walk(slot.Value));
        }
        foreach (var root in roots) Walk(root);
        return found;
    }

    internal BirGraphValue RewriteThis(BirGraphValue node, BirLocalBinding thisTemp, TypeNode thisType) =>
        RewriteReceiver(node, new BirLocal { Binding = thisTemp, Sty = BirGraphValue.CopyType(thisType) }, thisType);

    static BirGraphValue RewriteReceiver(BirGraphValue node, IBirExpression receiver, TypeNode receiverType)
    {
        if (node == null || node is IBirExecutablePayload) return node;
        if (node is BirNewSuspendLambda or BirInlineLambda)
        {
            node.VisitCurrentFrameSlots(slot => slot.Replace(RewriteReceiver(slot.Value, receiver, receiverType)));
            return node;
        }
        if (node is BirThis) return (BirGraphValue)Copy(receiver);
        if (node is BirNewClosure closure && receiverType is TypeNode.Fqn { KotlinAssembly: not null })
            RebindSplicedOuterCaptures(closure);
        WithoutSyntheticDeclarationSlots(node, slot => slot.Replace(RewriteReceiver(slot.Value, receiver, receiverType)));
        if (node is BirCallEvaluation evaluation && receiver is BirLocal { Binding.HasValue: true } thisLocal)
            foreach (var binding in evaluation.Bindings.OrEmpty())
                if (binding.Expr.OrDefault() is BirLocal local && local.Binding == thisLocal.Binding)
                {
                    binding.Type = BirGraphValue.CopyType(receiverType);
                    void Stamp(BirGraphValue child)
                    {
                        if (child is BirBindingReference read && read.Id.OrDefault() == binding.Id.OrDefault())
                            read.Sty = BirGraphValue.CopyType(receiverType);
                        else child.VisitChildren(Stamp);
                    }
                    Stamp(evaluation);
                }
        return node;
    }

    // Moving this into an explicit dispatch temporary changes the construction
    // operand from lexical this to an ordinary value. Only the owned capture
    // receiving that operand changes role; keep its producer and generic frame.
    static void RebindSplicedOuterCaptures(BirNewClosure closure)
    {
        if (closure.SynthClass.OrDefault() is not { } target || !closure.Captures.HasValue
            || target.Fields.OrEmpty() is not { Length: > 0 } fields || fields.Length != closure.Captures.Value.Length) return;
        for (var index = 0; index < fields.Length; index++)
        {
            var field = fields[index];
            if (!field.Outer.OrDefault() || !field.Name.HasValue || closure.Captures.Value[index] is not BirThis) continue;
            field.Outer = default;
            foreach (var statement in target.Body.OrEmpty()) RebindRead((BirGraphValue)statement, field.Name.Value);
        }

        void RebindRead(BirGraphValue node, string capture)
        {
            if (node is IBirExecutablePayload) return;
            if (node is BirFieldGet read && read.Outer.OrDefault() && read.Name.OrDefault() == capture
                && read.Recv.OrDefault() is BirThis
                && (!read.OwnerType.HasValue || read.OwnerType.Value is TypeNode.Fqn { DeclarationAssembly: null } owner
                    && owner.Name == target.Name.OrDefault())) read.Outer = default;
            WithoutSyntheticDeclarationSlots(node, slot => RebindRead(slot.Value, capture));
        }
    }
}
