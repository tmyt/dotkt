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

    static HashSet<string> LocalFunctionScope(BirFunctionDeclaration method)
    {
        var inner = method.Params.OrEmpty().Select(p => p.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
        CollectDeclaredLocals(BodyGraph(method.Body), inner);
        return inner;
    }

    internal static void PrefixLocalsJoint(string prefix, params BirGraphValue[] roots)
    {
        string rename(string name) => prefix + name;
        var declared = new HashSet<string>(StringComparer.Ordinal);
        void Collect(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload or BirLocalFunction) return;
            if (node is BirNewSuspendLambda or BirInlineLambda)
            {
                node.VisitCurrentFrameSlots(slot => Collect(slot.Value));
                return;
            }
            switch (node)
            {
                case BirVariable { Name.HasValue: true } value: declared.Add(value.Name.Value); break;
                case BirFor { Var.HasValue: true } value: declared.Add(value.Var.Value); break;
                case BirForRange { Var.HasValue: true } value: declared.Add(value.Var.Value); break;
                case BirForIn { Var.HasValue: true } value: declared.Add(value.Var.Value); break;
                case BirForArray { Var.HasValue: true } value: declared.Add(value.Var.Value); break;
                case BirCatch { Var.HasValue: true } value: declared.Add(value.Var.Value); break;
            }
            WithoutSyntheticDeclarationSlots(node, slot => Collect(slot.Value));
        }
        foreach (var root in roots) Collect(root);
        foreach (var root in roots) Prefix(root, declared);

        void Prefix(BirGraphValue node, HashSet<string> names)
        {
            if (node == null || node is IBirExecutablePayload || names.Count == 0) return;
            if (node is BirLocalFunction { Decl.HasValue: true } local)
            {
                var method = local.Decl.Value;
                var inner = LocalFunctionScope(method);
                var captured = new HashSet<string>(names, StringComparer.Ordinal);
                captured.ExceptWith(inner);
                foreach (var statement in method.Body.OrEmpty()) Prefix((BirGraphValue)statement, captured);
                return;
            }
            if (node is BirNewSuspendLambda or BirInlineLambda)
            {
                node.VisitCurrentFrameSlots(slot => Prefix(slot.Value, names));
                return;
            }
            string Rename(string name) => name != null && names.Contains(name) ? rename(name) : name;
            switch (node)
            {
                case BirVariable { Name.HasValue: true } value: value.Name = Rename(value.Name.Value); break;
                case BirLocal { Name.HasValue: true } value: value.Name = Rename(value.Name.Value); break;
                case BirSetLocal { Name.HasValue: true } value: value.Name = Rename(value.Name.Value); break;
                case BirByRefLoad { Local.HasValue: true } value: value.Local = Rename(value.Local.Value); break;
                case BirByRefStore { Local.HasValue: true } value: value.Local = Rename(value.Local.Value); break;
                case BirFor { Var.HasValue: true } value: value.Var = Rename(value.Var.Value); break;
                case BirForRange { Var.HasValue: true } value: value.Var = Rename(value.Var.Value); break;
                case BirForIn { Var.HasValue: true } value: value.Var = Rename(value.Var.Value); break;
                case BirForArray { Var.HasValue: true } value: value.Var = Rename(value.Var.Value); break;
                case BirCatch { Var.HasValue: true } value: value.Var = Rename(value.Var.Value); break;
            }
            WithoutSyntheticDeclarationSlots(node, slot => Prefix(slot.Value, names));
        }
    }

    internal BirGraphValue RewriteLocalRefs(BirGraphValue node,
        IReadOnlyDictionary<string, IBirExpression> substitutions)
    {
        if (node == null || substitutions.Count == 0 || node is IBirExecutablePayload) return node;
        if (node is BirLocalFunction { Decl.HasValue: true } function)
        {
            var inner = LocalFunctionScope(function.Decl.Value);
            substitutions = substitutions.Where(pair => !inner.Contains(pair.Key))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        }
        if (node is BirNewSuspendLambda or BirInlineLambda)
        {
            // A caller substitution reaches construction operands only. In
            // particular an inner slot with the same spelling is not its target.
            node.VisitCurrentFrameSlots(slot => slot.Replace(RewriteLocalRefs(slot.Value, substitutions)));
            return node;
        }
        IBirExpression Pointer(IBirExpression pointer) => pointer is BirLocal { Name.HasValue: true } local
            && substitutions.TryGetValue(local.Name.Value, out var binding)
            ? new BirByRefOf { Inner = OptionalField<IBirExpression>.Of(HygieneClone(binding)) } : pointer;
        if (node is BirByRefLoad load && load.Ptr.HasValue) load.Ptr = OptionalField<IBirExpression>.Of(Pointer(load.Ptr.Value));
        if (node is BirByRefStore store && store.Ptr.HasValue) store.Ptr = OptionalField<IBirExpression>.Of(Pointer(store.Ptr.Value));
        WithoutSyntheticDeclarationSlots(node, slot => slot.Replace(RewriteLocalRefs(slot.Value, substitutions)));
        if (node is BirLocal { Name.HasValue: true } read && substitutions.TryGetValue(read.Name.Value, out var replacement))
            return (BirGraphValue)HygieneClone(replacement);
        if (node is BirSetLocal { Name.HasValue: true } write && substitutions.TryGetValue(write.Name.Value, out var target))
            write.Name = target is BirLocal { Name.HasValue: true } local ? local.Name.Value
                : throw new NotSupportedException($"inline splice: the payload assigns to '{write.Name.Value}' but its operand is not a local location");
        return node;
    }

    internal HashSet<string> AssignedLocals(params BirGraphValue[] roots)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        void Walk(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return;
            if (node is BirSetLocal { Name.HasValue: true } write) found.Add(write.Name.Value);
            VisitCaptureOperands(node, slot => Walk(slot.Value));
        }
        foreach (var root in roots) Walk(root);
        return found;
    }

    internal BirGraphValue RewriteThis(BirGraphValue node, string thisTemp, TypeNode thisType) =>
        RewriteReceiver(node, new BirLocal { Name = thisTemp, Sty = BirGraphValue.CopyType(thisType) }, thisType);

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
        if (node is BirCallEvaluation evaluation && receiver is BirLocal { Name.HasValue: true } thisLocal)
            foreach (var binding in evaluation.Bindings.OrEmpty())
                if (binding.Expr.OrDefault() is BirLocal local && local.Name.OrDefault() == thisLocal.Name.Value)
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
