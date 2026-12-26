using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class TypedEscapingFinally
{
    internal static void OwnedSelfTest()
    {
        static void Check(bool condition, string reason)
        { if (!condition) throw new InvalidOperationException("Owning escaping finally: " + reason); }
        var integer = new TypeNode.Fqn("kotlin.Int");
        BirNewSuspendLambda Lambda(int result)
        {
            var capture = new BirCaptureDescriptor { Name = "captured", Binding = new BirLocalBinding(), Type = integer };
            return new BirNewSuspendLambda {
                Arity = 0, SuspendRet = integer, Params = Array.Empty<BirLambdaParameter>(), Captures = new[] { capture },
                CapValues = new IBirExpression[] { new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(result) } },
                Body = new IBirStatement[] { new BirReturn { Value = new BirLocal { Binding = capture.Binding } } },
            };
        }
        var localLambda = Lambda(1); var returnedLambda = Lambda(2); var cleanupLambda = Lambda(3);
        var declaration = new BirVariable { Name = "callback", Type = new TypeNode.Fn(true, integer, []), Init = localLambda };
        var returned = new BirReturn { Value = returnedLambda };
        var sourceBody = new IBirStatement[] { declaration, returned };
        var handler = new BirCatch { ExcType = new TypeNode.Fqn("System.Exception"), Var = "failure", Binding = new BirLocalBinding() };
        handler.Body = new IBirStatement[] { new BirThrow { Value = new BirLocal { Binding = handler.Binding } } };
        var sourceCatches = new[] { handler };
        var cleanup = new BirExpressionStatement { Expr = cleanupLambda };
        var source = new BirTry { Body = sourceBody, Catches = sourceCatches,
            Finally = new IBirStatement[] { cleanup, new BirReturn {
                Value = new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(99) } } } };
        var body = new IBirStatement[] { source };
        // The exception-dispatch capture and rethrow are selected from the core library.
        ApplyOwned(TypedProtectedRegions.Statements(body), new TypeNode.Fqn("kotlin.Any"), ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location }), physicalMembers: false);
        Check(body[0] is BirBlock, "an escaping finally was not routed to a shared cleanup");
        var occurrences = new List<BirGraphValue>();
        void Visit(BirGraphValue value) { occurrences.Add(value); value.VisitChildren(Visit); }
        Visit((BirGraphValue)body[0]);
        foreach (var actual in new BirGraphValue[] { declaration, localLambda, returnedLambda, cleanupLambda, returned, handler, cleanup })
            Check(occurrences.Count(value => ReferenceEquals(value, actual)) == 1,
                "a continuing declaration/operand was cloned, dropped or attached twice");
        Check(occurrences.OfType<BirTry>().Any(region => ReferenceEquals(region.Body.OrDefault(), sourceBody)
                && ReferenceEquals(region.Catches.OrDefault(), sourceCatches))
            && returned.Value.Value is BirLocal pending
            && occurrences.OfType<BirSetLocal>().Any(store => store.Binding.Value == pending.Binding.Value
                && ReferenceEquals(store.Value.OrDefault(), returnedLambda)),
            "the body/catch arrays or pending-return value were not moved to their actual continuing owner");
        foreach (var lambda in new[] { localLambda, returnedLambda, cleanupLambda })
            Check(lambda.Body.Value[0] is BirReturn { Value.Value: BirLocal captureRead }
                && captureRead.Binding.Value == lambda.Captures.Value[0].Binding.Value, "routing crossed a nested declaration frame");
        Console.WriteLine("[owning escaping finally] self-test OK (single live operands, declarations, body/catch vectors and cleanup)");
    }
}
