using System;
using DotKt.Bir;
using DotKt.Bir.Lowering;

static partial class CollectionHelperBinding
{
    static void SourceContextSelfTest()
    {
        TypeNode variable = new TypeNode.Tv("method", 0);
        TypeNode element = new TypeNode.Tv("method", 1);
        var constraint = new TypeNode.Fqn("kotlin.collections.MutableCollection", new[] { element });
        var concrete = new TypeNode.Fqn("kotlin.collections.MutableList", new TypeNode[] { new TypeNode.Fqn("kotlin.Int") });
        var projected = new BirCast { Type = concrete, DotktProjectedCollection = true };
        BirExpressionStatement Read() => new() { Expr = new BirLocal { Name = "items" } };
        var method = new BirFunctionDeclaration {
            Params = new[] { new BirParameter { Name = "items", Type = new TypeNode.Nullable(variable) } },
            TypeParams = new[] { new BirTypeParameter { Name = "C", Constraints = new TypeNode[] { constraint } },
                new BirTypeParameter { Name = "E" } },
            Body = new IBirStatement[] {
                Read(),
                new BirBlock { Body = new IBirStatement[] {
                    new BirVariable { Name = "items", Type = new TypeNode.Oblivious(new TypeNode.Nullable(concrete)), Init = projected },
                    Read(),
                    new BirExpressionStatement { Expr = new BirInlineLambda {
                        Captures = new[] { new BirInlineCapture { Name = "captured", Type = concrete, Value = new BirLocal { Name = "items" } } },
                        Params = new[] { new BirLambdaParameter { Name = "items", Type = element } },
                        Body = new IBirStatement[] { Read() },
                    } },
                    Read(),
                    new BirVariable { Name = "items", Type = element, Init = new BirLocal { Name = "items" } },
                    Read(),
                } },
                Read(),
            },
        };
        var reads = new List<(TypeNode, bool)>();
        void Walk(BirGraphSlot slot, CollectionSourceContext scope)
        {
            if (slot.Value is BirLocal local)
            {
                if (scope.Constraints["method:0"][0] != constraint)
                    throw new InvalidOperationException("Lost collection constraint in lexical scope");
                reads.Add((scope.Receiver(local), scope.IsProjected(local.Name.Value)));
            }
            if (ReferenceEquals(slot.Value, projected)) projected.DotktProjectedCollection = default;
            scope.VisitChildren(slot.Value, Walk);
        }
        var context = new CollectionSourceContext();
        context.VisitChildren(method, Walk);
        if (!reads.SequenceEqual(new[] { (variable, false), (concrete, true), (concrete, true), (element, false),
                (concrete, true), (concrete, true), (element, false), (variable, false) }))
            throw new InvalidOperationException("Collection receiver type and projected origin must follow the same lexical declaration");

        var prefix = new BirVariable { Name = "items", Type = concrete, Init = new BirCast { DotktProjectedCollection = true } };
        var composite = new BirBlock { Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = new BirCallStatic { Args = new IBirExpression[] {
                new BirValueBlock { TransparentScope = true, Stmts = new IBirStatement[] { prefix }, Result = new BirLocal { Name = "items" } },
                new BirLocal { Name = "items" },
            } } },
            new BirExpressionStatement { Expr = new BirValueBlock {
                Stmts = new IBirStatement[] { new BirVariable { Name = "items", Type = element } },
                Result = new BirLocal { Name = "items" },
            } },
            Read(),
            new BirExpressionStatement { Expr = new BirCallEvaluation {
                Bindings = new[] { new BirCallBinding { Id = "address", Kind = "address",
                    Expr = new BirByRefOf { Inner = new BirLocal { Name = "items" } } } },
                Expr = new BirByRefStore { Ptr = new BirBindingReference { Id = "address" } },
            } },
        } };
        reads.Clear();
        context.VisitChildren(method with { Params = Array.Empty<BirParameter>(), Body = new IBirStatement[] { composite, Read() } }, Walk);
        if (!reads.SequenceEqual(new[] { (concrete, true), (concrete, true), (element, false),
                (concrete, true), (concrete, true), ((TypeNode)null, false) })
            || !new SourceGraphRewrite.LocalWrites(composite).Assigns(prefix, composite) || context.LocalType("items") != null)
            throw new InvalidOperationException("A composite prefix stays visible to later arguments and statements, not outside its block");

        var unstampedCall = new BirCallStatic { Ret = concrete };
        var stampedCall = unstampedCall with { Sty = new TypeNode.Nullable(concrete) };
        var field = new BirFieldGet { Ret = concrete };
        if (context.Receiver(unstampedCall) != null || context.Receiver(stampedCall) != concrete
            || context.Receiver(field) != concrete || context.Receiver(new BirLocal { Name = "items" }) != null)
            throw new InvalidOperationException("Source collection receiver recognition widened beyond its authored source facts");
        Console.WriteLine("[source collection context] self-test OK (lexical projection provenance, constraints, nested scope, exact receiver facts)");
    }
}
