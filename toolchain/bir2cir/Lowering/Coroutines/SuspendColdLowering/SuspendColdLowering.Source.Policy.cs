using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    internal static bool IsSourceOtherFrame(BirGraphValue node) =>
        node is BirNewClosure or BirNewDelegate or BirInlineLambda or BirNewSuspendLambda;

    internal static bool VisitOuterCaptureInputs(BirGraphValue node, Action<BirGraphSlot> visit)
    {
        switch (node)
        {
            case BirNewSam sam: Visit(sam.Captures.OrEmpty()); return true;
            case BirNewClosure closure: Visit(closure.Captures.OrEmpty()); return true;
            case BirNewSuspendLambda lambda: Visit(lambda.CapValues.OrEmpty()); return true;
            case BirNewDelegate: return true;
            case BirInlineLambda inline:
                foreach (var capture in inline.Captures.OrEmpty())
                    visit(SourceOperand(() => capture.Value.OrDefault(), value => capture.Value = SourceOperandField(value)).Slot);
                return true;
            default: return false;
        }

        void Visit(IBirExpression[] inputs)
        {
            foreach (var input in SourceOperandList(inputs).Slots) visit(input.Slot);
        }
    }

    internal static bool TrySourceSuspension(BirGraphValue node, out string callee)
    {
        var selected = node switch {
            BirFunctionInvoke call => (call.InvokedType.OrDefault() is TypeNode.Fn { Suspend: true }, (string)null),
            BirCallStatic call => (call.SuspendCall.OrDefault(), call.Method.OrDefault()),
            BirCallInstance call => (call.SuspendCall.OrDefault(), call.Method.OrDefault()),
            BirCallLocal call => (call.SuspendCall.OrDefault(), (string)null),
            BirConstrainedCall call => (call.SuspendCall.OrDefault(), call.Method.OrDefault()),
            BirGenericStatic call => (call.SuspendCall.OrDefault(), call.Method.OrDefault()),
            BirGenericInstance call => (call.SuspendCall.OrDefault(), call.Method.OrDefault()),
            BirNativeStatic call => (call.SuspendCall.OrDefault(), call.Method.OrDefault()),
            BirNativeInstance call => (call.SuspendCall.OrDefault(), call.Method.OrDefault()),
            _ => (false, (string)null),
        };
        callee = selected.Item1 ? selected.Item2 ?? "a suspending call" : null;
        return selected.Item1;
    }

    internal static bool HasOwnSuspensionSource(BirGraphValue node) => SourceSuspensionIn(node, false);
    internal static bool HasSuspensionSource(BirGraphValue node) => SourceSuspensionIn(node, true);
    internal static bool HasOwnSuspensionSource(IEnumerable<IBirStatement> statements) =>
        statements.Any(statement => HasOwnSuspensionSource((BirGraphValue)statement));
    internal static bool HasSuspensionSource(IEnumerable<IBirStatement> statements) =>
        statements.Any(statement => HasSuspensionSource((BirGraphValue)statement));

    static bool SourceSuspensionIn(BirGraphValue node, bool otherFrames)
    {
        if (node == null || node is IBirExecutablePayload) return false;
        if (!otherFrames && IsSourceOtherFrame(node)) return false;
        if (TrySourceSuspension(node, out _)) return true;
        var found = false;
        node.VisitChildren(child => { if (!found) found = SourceSuspensionIn(child, otherFrames); });
        return found;
    }

    internal static bool IsAwaitMarkerSource(BirGraphValue node) => node switch {
        BirCallStatic call => call.SuspendCall.OrDefault() && call.AwaitProtocol.HasValue,
        BirCallInstance call => call.SuspendCall.OrDefault() && call.AwaitProtocol.HasValue,
        _ => false,
    };

    internal static bool ShouldCheckSuspendBodySource(BirFunctionDeclaration method, bool topLevel, bool appBuild) =>
        method.Mods.OrDefault()?.Suspend.OrDefault() != true || IsSourceColdCandidate(method, topLevel, appBuild);

    static bool IsSourceColdCandidate(BirFunctionDeclaration method, bool topLevel, bool appBuild) =>
        method.Mods.OrDefault()?.Suspend.OrDefault() == true
        && (!topLevel || method.Static.OrDefault())
        && (appBuild || method.Mods.OrDefault()?.Inline.OrDefault() != true);

    internal sealed partial class SourceFunGen
    {
        string SuspendIntrinsic(BirGraphValue node)
        {
            if (node is not BirCallStatic call || !call.SuspendCall.OrDefault()
                || call.DeclarationId.OrDefault() is not { } id
                || _module.SelectedStdlibDeclaration(id) is not ({ } owner, { } method, 1, true)
                || !SuspendCoroutineIntrinsicOwners.TryGetValue(method, out var expected) || owner != expected)
                return null;
            return method;
        }

        string SuspensionRefusalReasonSource(IEnumerable<IBirStatement> statements, bool inHandler, int tryDepth)
        {
            foreach (var statement in statements)
                if (SuspensionRefusalReasonSource((BirGraphValue)statement, inHandler, tryDepth) is { } reason) return reason;
            return null;
        }

        string SuspensionRefusalReasonSource(BirGraphValue node, bool inHandler, int tryDepth)
        {
            if (node == null || node is IBirExecutablePayload) return null;
            if (SuspendIntrinsic(node) != null || node is BirNewSuspendLambda) return null;
            if (node is BirNewClosure or BirNewDelegate && !HasSuspensionSource(node)) return null;
            if (node is BirForRange range && HasOwnSuspensionSource(range.Body.OrEmpty()))
                return "suspension buried in an unsupported 'forRange' loop position";
            if (IsSourceOtherFrame(node))
                return $"suspension buried in an unsupported '{((BirGraphNode)node).Tag}' lambda/closure position";
            if (node is BirTry attempt)
            {
                var bodySuspends = HasOwnSuspensionSource(attempt.Body.OrEmpty());
                if (SuspensionRefusalReasonSource(attempt.Body.OrEmpty(), inHandler,
                    bodySuspends ? tryDepth + 1 : tryDepth) is { } bodyReason) return bodyReason;
                foreach (var handler in attempt.Catches.OrEmpty())
                    if (SuspensionRefusalReasonSource(handler.Body.OrEmpty(), inHandler, tryDepth) is { } handlerReason)
                        return handlerReason;
                return SuspensionRefusalReasonSource(attempt.Finally.OrEmpty(), inHandler, tryDepth);
            }
            string result = null;
            node.VisitChildren(child => result ??= SuspensionRefusalReasonSource(child, inHandler, tryDepth));
            return result;
        }
    }
}
