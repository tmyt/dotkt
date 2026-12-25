using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static class LocalCallableOwnershipTests
{
    internal static void SelfTest()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        BirConstant Constant() => new() { Type = integer, Value = new BirLiteral.IntegerLiteral(3) };
        BirCallLocal Call(string id) => new() { Id = id, Args = Array.Empty<IBirExpression>() };
        BirLocalFunction Local(string id, IBirExpression result) => new() {
            Id = id, Decl = new BirFunctionDeclaration { Static = true, Params = Array.Empty<BirParameter>(), Ret = integer,
                Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(result) } } },
        };
        BirInlineLambda Literal(BirCallLocal result, params IBirStatement[] body) => new() {
            Params = Array.Empty<BirLambdaParameter>(), Captures = Array.Empty<BirInlineCapture>(), Body = body, Result = result,
        };
        var entry = Local("entry", Call("peer"));
        var peer = Local("peer", Call("entry"));
        var own = Local("own", Constant());
        var second = Local("second", Constant());
        var firstLiteral = Literal(Call("own"), entry, peer, own);
        var secondLiteral = Literal(Call("second"), second);
        var invocation = new BirCallInline { Args = new IBirExpression[] { firstLiteral, secondLiteral },
            RetType = new TypeNode.Tv("method", 0) };
        var effect = new BirVariable { Name = "evaluated-before", Type = integer, Init = Constant() };
        var root = new BirValueBlock { Stmts = new IBirStatement[] { effect }, Result = invocation };
        var use = Call("entry");
        var signature = new TypeNode.Fn(false, integer, Array.Empty<TypeNode>());
        var reference = new BirLocalFunctionReference { Id = "second", FuncType = signature };
        var lift = new BirFunctionDeclaration {
            Name = "lift", Generated = true, Static = true, DeclarationId = "selected-lift",
            Params = Array.Empty<BirParameter>(), Ret = integer, Body = new IBirStatement[] {
                new BirVariable { Name = "delegate", Type = signature, Init = reference },
                new BirReturn { Value = use },
            },
        };
        LocalCallableOwnership.AnchorShared(root, [lift]);
        if (root.Stmts.Value is not [var original] || !ReferenceEquals(original, effect)
            || root.Result.Value is not BirValueBlock { Stmts.Value: [var movedEntry, var movedPeer, var movedSecond] } host
            || !ReferenceEquals(host.Result.Value, invocation) || host.Type.IsPresent
            || !ReferenceEquals(movedEntry, entry) || !ReferenceEquals(movedPeer, peer) || !ReferenceEquals(movedSecond, second)
            || firstLiteral.Body.Value is not [var stillOwned] || !ReferenceEquals(stillOwned, own)
            || secondLiteral.Body.Value.Length != 0 || use.Id.Value != "entry" || reference.Id.Value != "second")
            throw new InvalidOperationException("Local callable ownership lost an outside selection, evaluation order or the clone-owned declaration");

        // The producer-default case carries detached lifts beside the body.
        // Instantiating both together preserves all selected uses with fresh
        // identities without publishing any changes to the caller's graph.
        var copy = (BirValueBlock)root.DeepClone();
        var copiedLift = (BirFunctionDeclaration)lift.DeepClone();
        var relocated = (BirValueBlock)LexicalDeclarationIds.RelocateLifts(copy, [copiedLift], "Destination", () => "moved-lift");
        var shared = ((BirValueBlock)relocated.Result.Value).Stmts.Value.Cast<BirLocalFunction>().ToArray();
        string Selected(BirFunctionDeclaration method, int index) => (method.Body.Value[index] switch {
            BirReturn ret => ret.Value.Value,
            BirVariable variable => variable.Init.Value,
            _ => null,
        }) switch {
                BirCallLocal call => call.Id.Value,
                BirLocalFunctionReference local => local.Id.Value,
                _ => throw new InvalidOperationException("Expected a selected lexical call"),
            };
        if (shared.Length != 3 || shared[0].Id.Value == "entry" || Selected(copiedLift, 1) != shared[0].Id.Value
            || Selected(shared[0].Decl.Value, 0) != shared[1].Id.Value || Selected(shared[1].Decl.Value, 0) != shared[0].Id.Value
            || Selected(copiedLift, 0) != shared[2].Id.Value || use.Id.Value != "entry")
            throw new InvalidOperationException("Executable copy severed the shared callable group or changed its original");

        // Every dependency is encountered before the caller that demands its
        // move. Keeping the last declaration must find the entire chain.
        var chain = Enumerable.Range(0, 48).Select(index => Local($"chain{index}",
            index == 0 ? Constant() : Call($"chain{index - 1}"))).ToArray();
        var last = $"chain{chain.Length - 1}";
        var chainLiteral = Literal(Call(last), chain);
        var chainHost = new BirCallInline { Args = new IBirExpression[] { chainLiteral } };
        var detached = new BirFunctionDeclaration { Body = new IBirStatement[] { new BirReturn { Value = Call(last) } } };
        var preserved = (BirValueBlock)LocalCallableOwnership.AnchorShared(chainHost, [detached]);
        if (!preserved.Stmts.Value.SequenceEqual(chain, ReferenceEqualityComparer.Instance)
            || chainLiteral.Body.Value.Length != 0 || !ReferenceEquals(preserved.Result.Value, chainHost))
            throw new InvalidOperationException("Local callable ownership did not close a chain of selected dependencies");
        Console.WriteLine("[lexical callable ownership] self-test OK (multiple literals, recursive and chained dependencies, retained order and imported lift selection)");
    }
}
