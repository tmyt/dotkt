using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class InlineExpansion
{
    // A construction's value operands execute here; its synthetic declaration
    // does not. This is the capture-rewrite boundary, not the TV-frame policy.
    static void WithoutSyntheticDeclarationSlots(BirGraphValue node, Action<BirGraphSlot> visit)
    {
        if (node == null) return;
        BirGraphValue synthetic = node switch {
            BirNewClosure value => value.SynthClass.OrDefault(), BirNewSam value => value.SynthClass.OrDefault(), _ => null,
        };
        node.VisitChildSlots(slot => { if (!ReferenceEquals(slot.Value, synthetic)) visit(slot); });
    }

    static bool DispatchCapture(BirInlineCapture capture) => capture.Mode.OrDefault() == "dispatch";

    static HashSet<BirLocalBinding> InlineLambdaParameters(BirInlineLambda lambda) =>
        lambda.Params.OrEmpty().Select(value => value.Binding.Value).ToHashSet();

    internal static void CollectDeclaredLocals(BirGraphValue node, HashSet<BirLocalBinding> bindings)
    {
        if (node == null || node is IBirExecutablePayload or BirLocalFunction or BirInlineLambda) return;
        node.VisitLocalBindings((role, binding) => {
            if (role == BirLocalBindingRole.Binder) bindings.Add(binding);
        });
        VisitCaptureOperands(node, slot => CollectDeclaredLocals(slot.Value, bindings));
    }

    internal static bool HasThisOutsideSynthClass(BirGraphValue node)
    {
        if (node is BirThis) return true;
        var result = false;
        VisitCaptureOperands(node, slot => result |= HasThisOutsideSynthClass(slot.Value));
        return result;
    }

    static bool HasStrayLocal(BirGraphValue node, HashSet<BirLocalBinding> allowed)
    {
        var result = false;
        node?.VisitLocalBindings((role, binding) => result |= role == BirLocalBindingRole.Use && !allowed.Contains(binding));
        VisitCaptureOperands(node, slot => result |= HasStrayLocal(slot.Value, allowed));
        return result;
    }

    bool HasUnmaterializableNested(BirGraphValue node)
    {
        if (node is BirInlineLambda) return true;
        if (node is BirNewDelegate target && !IsAppLocalDelegate(target)) return true;
        var result = false;
        VisitCaptureOperands(node, slot => result |= HasUnmaterializableNested(slot.Value));
        return result;
    }

    bool HasNonAppLocalDelegate(BirGraphValue node)
    {
        if (node is BirNewDelegate target && !IsAppLocalDelegate(target)) return true;
        var result = false;
        WithoutSyntheticDeclarationSlots(node, slot => result |= HasNonAppLocalDelegate(slot.Value));
        return result;
    }

    static void CollectWrittenCaptures(BirGraphValue node, HashSet<BirLocalBinding> captures, HashSet<BirLocalBinding> written)
    {
        if (node is BirSetLocal { Binding.HasValue: true } write && captures.Contains(write.Binding.Value)) written.Add(write.Binding.Value);
        VisitCaptureOperands(node, slot => CollectWrittenCaptures(slot.Value, captures, written));
    }

    static bool CarrierStillReferences(BirInlineLambda lambda, BirLocalBinding selected)
    {
        bool Uses(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return false;
            var uses = false;
            node.VisitLocalBindings((role, binding) => uses |= role == BirLocalBindingRole.Use && binding == selected);
            if (!uses) VisitCaptureOperands(node, slot => uses |= Uses(slot.Value));
            return uses;
        }
        return Uses(BodyGraph(lambda.Body)) || Uses((BirGraphValue)lambda.Result.OrDefault());
    }

    static void PruneConsumedCarrierCaptures(BirInlineLambda carrier, Dictionary<BirLocalBinding, BirInlineLambda> lambdas)
    {
        if (lambdas.Count != 0)
            carrier.Captures = carrier.Captures.Value.Where(capture => !capture.Binding.HasValue
                || !lambdas.ContainsKey(capture.Binding.Value) || CarrierStillReferences(carrier, capture.Binding.Value)).ToArray();
    }

    static IEnumerable<BirNewSuspendLambda> FirstLevelNestedSuspendLambdas(BirGraphValue node)
    {
        if (node == null) yield break;
        if (node is BirNewSuspendLambda lambda) { yield return lambda; yield break; }
        var children = new List<BirGraphValue>();
        node.VisitChildren(children.Add);
        foreach (var child in children) foreach (var nested in FirstLevelNestedSuspendLambdas(child)) yield return nested;
    }

}
