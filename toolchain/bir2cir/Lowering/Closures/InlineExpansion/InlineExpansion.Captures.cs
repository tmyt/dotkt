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

    internal static HashSet<string> InlineLambdaParamNames(BirInlineLambda lambda) =>
        lambda.Params.OrEmpty().Where(value => value.Name.HasValue).Select(value => value.Name.Value).ToHashSet(StringComparer.Ordinal);

    internal static void CollectDeclaredLocals(BirGraphValue node, HashSet<string> names)
    {
        if (node == null || node is BirLocalFunction or BirInlineLambda) return;
        var name = node switch {
            BirVariable value => value.Name.OrDefault(), BirForArray value => value.Var.OrDefault(),
            BirForIn value => value.Var.OrDefault(), BirFor value => value.Var.OrDefault(),
            BirForRange value => value.Var.OrDefault(),
            BirCatch value => value.Var.OrDefault(), _ => null,
        };
        if (name != null) names.Add(name);
        VisitCaptureOperands(node, slot => CollectDeclaredLocals(slot.Value, names));
    }

    internal static HashSet<string> SuspendLambdaInnerScope(BirNewSuspendLambda lambda)
    {
        var names = lambda.Params.OrEmpty().Where(value => value.Name.HasValue)
            .Select(value => value.Name.Value).ToHashSet(StringComparer.Ordinal);
        CollectDeclaredLocals(BodyGraph(lambda.Body), names);
        var captures = lambda.Captures.OrEmpty();
        if (captures.Any(value => value.Outer.OrDefault()) && !captures.Any(value => value.Name.OrDefault() == "__self")) names.Add("__self");
        return names;
    }

    internal static string SuspendCaptureHazard(BirGraphValue node)
    {
        if (node == null) return null;
        if (node is BirNewSuspendLambda lambda)
        {
            var inner = SuspendLambdaInnerScope(lambda);
            foreach (var capture in lambda.Captures.OrEmpty())
                if (capture.Name.HasValue && inner.Contains(capture.Name.Value))
                    return capture.Name.Value;
        }
        string result = null;
        WithoutSyntheticDeclarationSlots(node, slot => result ??= SuspendCaptureHazard(slot.Value));
        return result;
    }

    internal static bool HasThisOutsideSynthClass(BirGraphValue node)
    {
        if (node is BirThis) return true;
        var result = false;
        VisitCaptureOperands(node, slot => result |= HasThisOutsideSynthClass(slot.Value));
        return result;
    }

    static bool HasStrayLocal(BirGraphValue node, HashSet<string> allowed)
    {
        if (node is BirLocal local) return local.Name.HasValue && !allowed.Contains(local.Name.Value);
        var result = false;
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

    static void CollectWrittenCaptures(BirGraphValue node, HashSet<string> captures, HashSet<string> written)
    {
        if (node is BirSetLocal { Name.HasValue: true } write && captures.Contains(write.Name.Value)) written.Add(write.Name.Value);
        VisitCaptureOperands(node, slot => CollectWrittenCaptures(slot.Value, captures, written));
    }

    static bool CarrierStillReferences(BirInlineLambda lambda, string name)
    {
        bool Uses(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return false;
            if (node switch {
                BirLocal read => read.Name.OrDefault() == name,
                BirSetLocal write => write.Name.OrDefault() == name,
                BirByRefLoad read => read.Local.OrDefault() == name,
                BirByRefStore write => write.Local.OrDefault() == name,
                _ => false,
            }) return true;
            var uses = false;
            VisitCaptureOperands(node, slot => uses |= Uses(slot.Value));
            return uses;
        }
        return Uses(BodyGraph(lambda.Body)) || Uses((BirGraphValue)lambda.Result.OrDefault());
    }

    static void PruneConsumedCarrierCaptures(BirInlineLambda carrier, Dictionary<string, BirInlineLambda> lambdas)
    {
        if (lambdas.Count != 0)
            carrier.Captures = carrier.Captures.Value.Where(capture => !lambdas.ContainsKey(capture.Name.Value)
                || capture.Outer.OrDefault() || CarrierStillReferences(carrier, capture.Name.Value)).ToArray();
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
