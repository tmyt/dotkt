using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class InlineExpansion
{
    internal BirGraphValue SpliceLambdaInvokes(BirGraphValue node,
        Dictionary<BirLocalBinding, BirInlineLambda> lambdas)
    {
        if (node == null) return null;
        if (node is BirInlineLambda current)
        {
            var inner = EnterCarrier(current, lambdas);
            RewriteInlineCarrier(current, slot => SpliceLambdaInvokes(slot, lambdas),
                slot => SpliceLambdaInvokes(slot, inner));
            PruneConsumedCarrierCaptures(current, inner);
            return current;
        }
        if (node is BirNewSuspendLambda)
        {
            node.VisitCurrentFrameSlots(slot => slot.Replace(SpliceLambdaInvokes(slot.Value, lambdas)));
            return node;
        }
        node.VisitChildSlots(slot => slot.Replace(SpliceLambdaInvokes(slot.Value, lambdas)));
        if (node is BirFunctionInvoke call
            && call.Recv.OrDefault() is BirLocal { Binding.HasValue: true } local
            && lambdas.TryGetValue(local.Binding.Value, out var lambda))
            return BuildLambdaSplice(lambda, call.Args.OrEmpty());
        return node;
    }

    Dictionary<BirLocalBinding, BirInlineLambda> EnterCarrier(BirInlineLambda carrier,
        Dictionary<BirLocalBinding, BirInlineLambda> enclosing)
    {
        var inner = new Dictionary<BirLocalBinding, BirInlineLambda>();
        foreach (var capture in carrier.Captures.OrEmpty())
        {
            if (!capture.Binding.HasValue || capture.Value.Value is not BirLocal { Binding.HasValue: true } source ||
                !enclosing.TryGetValue(source.Binding.Value, out var lambda) ||
                !CarrierStillReferences(carrier, capture.Binding.Value)) continue;
            var bindings = PropagateSplicedCaptures(lambda, carrier);
            var forwarded = (BirInlineLambda)lambda.DeepClone();
            var inputs = new List<BirInlineCapture>();
            for (var index = 0; index < lambda.Captures.OrEmpty().Length; index++)
                if (bindings.TryGetValue(lambda.Captures.Value[index], out var value))
                {
                    var input = forwarded.Captures.Value[index];
                    input.Value = OptionalField<IBirExpression>.Of(value);
                    inputs.Add(input);
                }
            forwarded.Captures = inputs.ToArray();
            inner.Add(capture.Binding.Value, forwarded);
        }
        return inner;
    }

    static void RewriteInlineCarrier(BirInlineLambda carrier, Func<BirGraphValue, BirGraphValue> caller, Func<BirGraphValue, BirGraphValue> body)
    {
        carrier.VisitCurrentFrameSlots(slot => slot.Replace(caller(slot.Value)));
        if (carrier.Body.HasValue)
            for (var index = 0; index < carrier.Body.Value.Length; index++)
                carrier.Body.Value[index] = (IBirStatement)body((BirGraphValue)carrier.Body.Value[index]);
        if (carrier.Result.HasValue)
            carrier.Result = OptionalField<IBirExpression>.Of((IBirExpression)body((BirGraphValue)carrier.Result.Value));
    }

    Dictionary<BirInlineCapture, IBirExpression> PropagateSplicedCaptures(BirInlineLambda lambda, BirInlineLambda host)
    {
        var bindings = new Dictionary<BirInlineCapture, IBirExpression>(ReferenceEqualityComparer.Instance);
        bool SameOperand(IBirExpression first, IBirExpression second) => (first, second) switch {
            (BirThis, BirThis) => true,
            (BirLocal { Binding.HasValue: true } a, BirLocal { Binding.HasValue: true } b) => a.Binding == b.Binding,
            _ => ReferenceEquals(first, second),
        };
        foreach (var capture in lambda.Captures.OrEmpty())
        {
            var name = capture.Name.OrDefault() ?? "capture";
            var outer = DispatchCapture(capture);
            if (outer ? !(HasThisOutsideSynthClass(BodyGraph(lambda.Body))
                    || HasThisOutsideSynthClass((BirGraphValue)lambda.Result.OrDefault()))
                : !CarrierStillReferences(lambda, capture.Binding.Value)) continue;
            var existing = host.Captures.OrEmpty().FirstOrDefault(value =>
                value.Mode == capture.Mode && value.Binding == capture.Binding
                && SameOperand(value.Value.Value, capture.Value.Value));
            if (existing == null)
            {
                existing = (BirInlineCapture)capture.DeepClone();
                // The receiving carrier owns an independent input when it
                // cannot reuse this exact free binding or dispatch receiver.
                if (outer && host.Captures.OrEmpty().Any(DispatchCapture)
                    || !outer && (capture.Mode.OrDefault() == "binding"
                        || host.Captures.OrEmpty().Any(value => value.Binding == capture.Binding)))
                {
                    existing.Mode = "binding";
                    existing.Binding = new BirLocalBinding();
                }
                host.Captures = host.Captures.OrEmpty().Append(existing).ToArray();
            }
            else if (!TypeNodeDataEquality.Equal(existing.Type.Value, capture.Type.Value))
                throw new NotSupportedException($"inline splice: forwarded carrier capture '{name}' conflicts with the host's selected capture type");
            if (capture.SharedCellType.HasValue)
            {
                if (existing.SharedCellType.HasValue
                    && (!TypeNodeDataEquality.Equal(existing.SharedCellType.Value, capture.SharedCellType.Value)
                        || !ReferenceEquals(existing.LocalFieldDefinition, capture.LocalFieldDefinition)
                        || existing.SharedCellStorageId.OrDefault() != capture.SharedCellStorageId.OrDefault()
                        || existing.SharedCellConstructorId.OrDefault() != capture.SharedCellConstructorId.OrDefault()))
                    throw new InvalidOperationException($"inline capture '{name}' has conflicting shared locations");
                existing.SharedCellType = capture.SharedCellType;
                existing.SharedCellStorageId = capture.SharedCellStorageId;
                existing.SharedCellConstructorId = capture.SharedCellConstructorId;
                existing.LocalFieldDefinition = capture.LocalFieldDefinition;
                existing.SharedCellTypeParams = capture.SharedCellTypeParams.HasValue
                    ? capture.SharedCellTypeParams.Value.Select(value => (BirTypeParameter)value.DeepClone()).ToArray()
                    : capture.SharedCellTypeParams;
            }
            // Select the host's inner binding now. A forwarded carrier cannot
            // recover this edge later from its own descriptor or the host name.
            bindings.Add(capture, DispatchCapture(existing)
                ? new BirThis { Sty = existing.Type }
                : new BirLocal { Binding = existing.Binding, Sty = existing.Type });
        }
        return bindings;
    }

    internal BirValueBlock BuildLambdaSplice(BirInlineLambda lambda, IReadOnlyList<IBirExpression> arguments)
    {
        var prefix = "__inll" + Pass.NextSpliceIdentity() + "$";
        lambda = ExecutableLocalBindings.Instantiate(lambda);
        var work = new BirValueBlock {
            Stmts = lambda.Body.OrEmpty(), Result = lambda.Result,
        };
        // An owned adapter may now call a different physical method in each
        // splice. Its definition and every use must move together.
        if (LexicalDeclarationIds.Freshen(work))
            FreshenOwnedSyntheticTypes(work, "$" + prefix);
        FreshenLabelsJoint(work);
        CallEvalLowering.FreshenPlanIds(work);
        CollectDeclaredLocals(work, Pass.SplicedBindings);
        var statements = new List<IBirStatement>();
        var substitutions = new Dictionary<BirLocalBinding, IBirExpression>();
        var parameters = lambda.Params.OrEmpty();
        for (var index = 0; index < parameters.Length; index++)
        {
            var parameter = parameters[index];
            var temporary = Spliced(new BirVariable {
                Name = prefix + parameter.Name.OrDefault(), Type = parameter.Type, _callEvalTemporary = true,
                Init = OptionalField<IBirExpression>.Of(index < arguments.Count
                    ? Copy(arguments[index]) ?? UnitConst() : UnitConst()),
            });
            statements.Add(temporary);
            substitutions[parameter.Binding.Value] = new BirLocal { Binding = temporary.Binding, Sty = parameter.Type };
        }
        foreach (var capture in lambda.Captures.OrEmpty())
        {
            var value = capture.Value.Value;
            if (!DispatchCapture(capture)) substitutions.Add(capture.Binding.Value, value);
            else if (value is not BirThis)
            {
                var receiver = Spliced(new BirVariable { Name = prefix + "capture$this", Type = capture.Type,
                    Init = OptionalField<IBirExpression>.Of(Copy(value)) });
                statements.Insert(0, receiver);
                work = (BirValueBlock)RewriteThis(work, receiver.Binding.Value, capture.Type.Value);
            }
        }
        work = (BirValueBlock)RewriteLocalRefs(work, substitutions);
        statements.AddRange(work.Stmts.OrEmpty());
        var result = work.Result.OrDefault();
        // Mark the replacement emitted by the splice, not its enclosing lexical
        // declaration. A carrier which was only forwarded or materialized never
        // claims a splice, and a later move keeps the mark on the moving block.
        var splices = FlattenCarrierResult(statements, ref result,
            lambda.HostedInputRegion is { } input && Pass.Origins is { } origins ? new[] { origins.BeginSplice(input) } : null);
        return new BirValueBlock { Stmts = statements.ToArray(), Result = OptionalField<IBirExpression>.Of(result ?? UnitConst()),
            HostedInlineSplices = splices };
    }

    // This temporary is detached and exists only to apply joint operations to a
    // statement vector, never to wrap or replace a continuing declaration body.
    static BirValueBlock BodyGraph(OptionalField<IBirStatement[]> body) => body.HasValue ? new BirValueBlock { Stmts = body } : null;

    static IReadOnlyList<HostedDefinitionOrigins.Splice> FlattenCarrierResult(List<IBirStatement> statements, ref IBirExpression result,
        IReadOnlyList<HostedDefinitionOrigins.Splice> splices = null)
    {
        while (result is BirValueBlock block && !block.SourceScope.HasValue)
        {
            statements.AddRange(block.Stmts.OrEmpty());
            splices = HostedDefinitionOrigins.CombineSplices(splices, block.HostedInlineSplices);
            result = block.Result.OrDefault();
        }
        return splices;
    }
}
