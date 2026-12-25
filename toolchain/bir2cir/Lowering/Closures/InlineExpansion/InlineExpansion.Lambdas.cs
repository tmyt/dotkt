using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class InlineExpansion
{
    internal BirGraphValue SpliceLambdaInvokes(BirGraphValue node,
        Dictionary<string, BirInlineLambda> lambdas)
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
            && call.Recv.OrDefault() is BirLocal { Name.HasValue: true } local
            && lambdas.TryGetValue(local.Name.Value, out var lambda))
            return BuildLambdaSplice(lambda, call.Args.OrEmpty());
        return node;
    }

    Dictionary<string, BirInlineLambda> EnterCarrier(BirInlineLambda carrier, Dictionary<string, BirInlineLambda> enclosing)
    {
        var inner = new Dictionary<string, BirInlineLambda>(StringComparer.Ordinal);
        foreach (var capture in carrier.Captures.OrEmpty())
        {
            if (capture.Value.Value is not BirLocal { Name.HasValue: true } source ||
                !enclosing.TryGetValue(source.Name.Value, out var lambda) ||
                !CarrierStillReferences(carrier, capture.Name.Value)) continue;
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
            inner.Add(capture.Name.Value, forwarded);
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
        var hostScope = InlineLambdaParamNames(host);
        CollectDeclaredLocals(BodyGraph(host.Body), hostScope);
        CollectDeclaredLocals((BirGraphValue)host.Result.OrDefault(), hostScope);
        bool SameOperand(IBirExpression first, IBirExpression second) => (first, second) switch {
            (BirThis, BirThis) => true,
            (BirLocal { Name.HasValue: true } a, BirLocal { Name.HasValue: true } b) => a.Name.Value == b.Name.Value,
            _ => ReferenceEquals(first, second),
        };
        foreach (var capture in lambda.Captures.OrEmpty())
        {
            var name = capture.Name.Value;
            var outer = capture.Outer.OrDefault();
            if (outer ? !(HasThisOutsideSynthClass(BodyGraph(lambda.Body))
                    || HasThisOutsideSynthClass((BirGraphValue)lambda.Result.OrDefault()))
                : !CarrierStillReferences(lambda, name)) continue;
            var existing = host.Captures.OrEmpty().FirstOrDefault(value =>
                (outer ? value.Outer.OrDefault() : value.Name.OrDefault() == name && !value.Outer.OrDefault())
                && SameOperand(value.Value.Value, capture.Value.Value));
            if (existing == null)
            {
                existing = (BirInlineCapture)capture.DeepClone();
                if (outer && host.Captures.OrEmpty().Any(value => value.Outer.OrDefault()))
                    existing.Outer = default;
                if (hostScope.Contains(name) || host.Captures.OrEmpty().Any(value => value.Name.OrDefault() == name))
                    existing.Name = "__inlhyg" + Pass.NextSpliceIdentity() + "$" + name;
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
            bindings.Add(capture, existing.Outer.OrDefault()
                ? new BirThis { Sty = existing.Type }
                : new BirLocal { Name = existing.Name, Sty = existing.Type });
        }
        return bindings;
    }

    internal BirValueBlock BuildLambdaSplice(BirInlineLambda lambda, IReadOnlyList<IBirExpression> arguments)
    {
        var prefix = "__inll" + Pass.NextSpliceIdentity() + "$";
        var work = new BirValueBlock {
            Stmts = lambda.Body.OrEmpty().Select(value => (IBirStatement)((BirGraphValue)value).DeepClone()).ToArray(),
            Result = lambda.Result.HasValue ? OptionalField<IBirExpression>.Of(Copy(lambda.Result.Value)) : default,
        };
        LexicalDeclarationIds.Freshen(work);
        if (SuspendCaptureHazard(work) is string hazard)
            throw new NotSupportedException($"inline splice: a carrier newSuspendLambda capture '{hazard}' collides with the SM's own inner scope");
        FreshenLabelsJoint(work);
        PrefixLocalsJoint(prefix, work);
        var statements = new List<IBirStatement>();
        var substitutions = new Dictionary<string, IBirExpression>(StringComparer.Ordinal);
        var boundNames = new HashSet<string>(StringComparer.Ordinal);
        var parameters = lambda.Params.OrEmpty();
        for (var index = 0; index < parameters.Length; index++)
        {
            var parameter = parameters[index];
            var name = parameter.Name.OrDefault();
            var temporary = prefix + name;
            if (!boundNames.Add(temporary))
            {
                temporary += "$" + (index + 1);
                while (!boundNames.Add(temporary)) temporary += "$";
            }
            statements.Add(new BirVariable {
                Name = temporary, Type = parameter.Type, _callEvalTemporary = true,
                Init = OptionalField<IBirExpression>.Of(index < arguments.Count
                    ? Copy(arguments[index]) ?? UnitConst() : UnitConst()),
            });
            substitutions[name] = new BirLocal { Name = temporary, Sty = parameter.Type };
        }
        foreach (var capture in lambda.Captures.OrEmpty())
        {
            var value = capture.Value.Value;
            if (!capture.Outer.OrDefault()) substitutions.Add(capture.Name.Value, value);
            else if (value is not BirThis)
            {
                var receiver = prefix + "capture$this";
                while (!boundNames.Add(receiver)) receiver += "$";
                statements.Insert(0, new BirVariable { Name = receiver, Type = capture.Type, Init = OptionalField<IBirExpression>.Of(Copy(value)) });
                work = (BirValueBlock)RewriteThis(work, receiver, capture.Type.Value);
            }
        }
        work = (BirValueBlock)RewriteLocalRefs(work, substitutions);
        statements.AddRange(work.Stmts.OrEmpty());
        var result = work.Result.OrDefault();
        FlattenCarrierResult(statements, ref result);
        return new BirValueBlock { Stmts = statements.ToArray(), Result = OptionalField<IBirExpression>.Of(result ?? UnitConst()) };
    }

    // This temporary is detached and exists only to apply joint operations to a
    // statement vector, never to wrap or replace a continuing declaration body.
    static BirValueBlock BodyGraph(OptionalField<IBirStatement[]> body) => body.HasValue ? new BirValueBlock { Stmts = body } : null;

    static void FlattenCarrierResult(List<IBirStatement> statements, ref IBirExpression result)
    {
        while (result is BirValueBlock block && !block.SourceScope.HasValue)
        {
            statements.AddRange(block.Stmts.OrEmpty());
            result = block.Result.OrDefault();
        }
    }
}
