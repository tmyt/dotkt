using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class InlineExpansion
{
    BirGraphValue ForwardLambdaArgs(BirGraphValue node, Dictionary<BirLocalBinding, BirInlineLambda> lambdas)
    {
        if (node == null) return null;
        if (node is BirInlineLambda current)
        {
            var inner = EnterCarrier(current, lambdas);
            RewriteInlineCarrier(current, slot => ForwardLambdaArgs(slot, lambdas), slot => ForwardLambdaArgs(slot, inner));
            PruneConsumedCarrierCaptures(current, inner);
            return current;
        }
        if (node is BirNewSuspendLambda)
        {
            node.VisitCurrentFrameSlots(slot => slot.Replace(ForwardLambdaArgs(slot.Value, lambdas)));
            return node;
        }
        // kotc identifies inline forwards at the source call. A plain call is
        // not permission to choose another declaration.
        IBirExpression Forward(IBirExpression value)
        {
            if (value is not BirLocal { Binding.HasValue: true } local || !lambdas.TryGetValue(local.Binding.Value, out var lambda))
                return value;
            return (BirInlineLambda)lambda.DeepClone();
        }
        if (node is BirCallInline inline && inline.Args.HasValue)
            for (var index = 0; index < inline.Args.Value.Length; index++)
                inline.Args.Value[index] = Forward(inline.Args.Value[index]);
        else if (node is BirNewArrayInit { Init.HasValue: true } array)
            array.Init = OptionalField<IBirExpression>.Of(Forward(array.Init.Value));
        else if (node is BirNew creation && creation.Args.OrDefault() is [_, var init]
            && ArrayConstructionLowering.ArrayElementOf(creation.Type.OrDefault()) != null)
            creation.Args.Value[1] = Forward(init);
        node.VisitChildSlots(slot => slot.Replace(ForwardLambdaArgs(slot.Value, lambdas)));
        return node;
    }

    internal static TypeNode CopyType(TypeNode type) => type == null ? null : BirGraphValue.CopyType(type);
    static TypeNode SubstituteInlineType(TypeNode type, TypeNode[] methodArguments, int arity, TypeNode[] ownerArguments) =>
        TypedExecutableFrames.SubstituteType(type, methodArguments, arity, ownerArguments, true);
    internal static IBirExpression Copy(IBirExpression value) => value == null ? null : (IBirExpression)((BirGraphValue)value).DeepClone();
    internal static T CopyGraph<T>(T value) where T : BirGraphValue => value == null ? null : (T)value.DeepClone();
    static readonly IReadOnlyDictionary<BirLocalBinding, TypeNode> EmptyTypes = new Dictionary<BirLocalBinding, TypeNode>();

    internal static bool IsUnit(TypeNode type) => type == null || SignatureValueTypes.IsUnitOrVoid(type);
    internal static BirConstant UnitConst() => new() { Type = new TypeNode.Fqn("kotlin.Unit"), Value = new BirLiteral.NullLiteral() };
    internal bool IsAppLocalDelegate(BirNewDelegate target) => target.DeclarationId.OrDefault() is string id
        && !target.MemberRef.HasValue
        && target.CalleeOwner.OrDefault() is not TypeNode.Fqn { DeclarationAssembly: not null }
        && target.CalleeOwner.OrDefault() is not TypeNode.Fqn { ProducerRelative: true }
        && (Pass.AppLocalMethodIds.Contains(id) || Pass.PendingHelpers.Any(method => method.DeclarationId.OrDefault() == id));
    internal static bool HasNode(BirGraphValue source, params string[] kinds)
    {
        if (source == null) return false;
        var found = false;
        source.Visit(node => { if (node is BirGraphNode expression && kinds.Contains(expression.Tag)) found = true; });
        return found;
    }
    internal static bool HasNodeNonClosure(BirGraphValue source, string kind)
    {
        if (source == null || source is BirNewClosure or BirNewDelegate or BirNewSam or BirNewSuspendLambda or BirLocalFunction) return false;
        if (source is BirGraphNode expression && expression.Tag == kind) return true;
        var found = false;
        source.VisitChildren(child => { if (!found && HasNodeNonClosure(child, kind)) found = true; });
        return found;
    }
    internal static bool HasLocalIn(BirGraphValue source, IEnumerable<BirLocalBinding> bindings)
    {
        if (source == null) return false;
        var lookup = bindings as HashSet<BirLocalBinding> ?? new HashSet<BirLocalBinding>(bindings);
        var found = false;
        void Walk(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload || found) return;
            if (node is BirLocal { Binding.HasValue: true } local && lookup.Contains(local.Binding.Value)) found = true;
            else VisitCaptureOperands(node, slot => Walk(slot.Value));
        }
        Walk(source);
        return found;
    }
    internal static int MaxLabelId(BirGraphValue source)
    {
        var maximum = -1;
        source.Visit(node => {
            var id = node switch {
                BirLabel label => label.Id.OrDefault(-1), BirGoto branch => branch.Id.OrDefault(-1),
                BirBranchIf branch => branch.Id.OrDefault(-1), _ => -1,
            };
            maximum = Math.Max(maximum, id);
        });
        return maximum;
    }
    static void AssertNoUnsplicedInline(BirGraphValue root) => root.Visit(node => {
        if (node is BirCallInline call) throw new NotSupportedException(
            $"inline splice: a `callInline` (callee={call.Callee.OrDefault()}) survived the pass un-spliced"
            + (call.Pc.IsPresent ? "" : " — it carries NO `pc`, so Rewrite silently skipped it")
            + "; ilemit cannot emit a callInline. Fix the kotc emission or the splice gate.");
    });
}
