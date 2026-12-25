using System;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CollectionHelperBinding
{
    static void SourceContextSelfTest()
    {
        TypeNode variable = new TypeNode.Tv("method", 0);
        TypeNode element = new TypeNode.Tv("method", 1);
        var constraint = new TypeNode.Fqn("kotlin.collections.MutableCollection", new[] { element });
        var concrete = new TypeNode.Fqn("kotlin.collections.MutableList", new TypeNode[] { new TypeNode.Fqn("kotlin.Int") });
        var projected = new BirCast { Type = concrete, DotktProjectedCollection = true };
        static BirLocal Local(OptionalField<BirLocalBinding> binding) => new() { Binding = binding };
        static BirExpressionStatement Read(OptionalField<BirLocalBinding> binding) => new() { Expr = Local(binding) };
        var parameter = new BirParameter { Name = "items", Type = new TypeNode.Nullable(variable) };
        var items = new BirVariable { Name = "items", Type = new TypeNode.Oblivious(new TypeNode.Nullable(concrete)), Init = projected };
        var shadow = new BirVariable { Name = "items", Type = element, Init = Local(items.Binding) };
        var lambdaParameter = new BirLambdaParameter { Name = "items", Type = element };
        var free = new BirInlineCapture { Name = "items", Mode = "free", Binding = items.Binding,
            Type = concrete, Value = Local(items.Binding) };
        var method = new BirFunctionDeclaration {
            Params = new[] { parameter },
            TypeParams = new[] { new BirTypeParameter { Name = "C", Constraints = new TypeNode[] { constraint } },
                new BirTypeParameter { Name = "E" } },
            Body = new IBirStatement[] {
                Read(parameter.Binding),
                new BirBlock { Body = new IBirStatement[] {
                    items, Read(items.Binding),
                    new BirExpressionStatement { Expr = new BirInlineLambda {
                        Captures = new[] { free }, Params = new[] { lambdaParameter },
                        Body = new IBirStatement[] { Read(lambdaParameter.Binding) },
                    } },
                    Read(items.Binding), shadow, Read(shadow.Binding),
                } },
                Read(parameter.Binding),
            },
        };
        var reads = new List<(TypeNode, bool)>();
        void Walk(BirGraphSlot slot, CollectionSourceContext scope)
        {
            if (slot.Value is BirLocal local)
            {
                if (scope.Constraints["method:0"][0] != constraint)
                    throw new InvalidOperationException("Lost collection constraint in lexical scope");
                reads.Add((scope.Receiver(local), scope.IsProjected(local.Binding.Value)));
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
        var scoped = new BirVariable { Name = "items", Type = element };
        var composite = new BirBlock { Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = new BirCallStatic { Args = new IBirExpression[] {
                new BirValueBlock { TransparentScope = true, Stmts = new IBirStatement[] { prefix }, Result = Local(prefix.Binding) },
                Local(prefix.Binding),
            } } },
            new BirExpressionStatement { Expr = new BirValueBlock {
                Stmts = new IBirStatement[] { scoped },
                Result = Local(scoped.Binding),
            } },
            Read(prefix.Binding),
            new BirExpressionStatement { Expr = new BirCallEvaluation {
                Bindings = new[] { new BirCallBinding { Id = "address", Kind = "address",
                    Expr = new BirByRefOf { Inner = Local(prefix.Binding) } } },
                Expr = new BirByRefStore { Ptr = new BirBindingReference { Id = "address" } },
            } },
        } };
        reads.Clear();
        context.VisitChildren(method with { Body = new IBirStatement[] { composite, Read(parameter.Binding) } }, Walk);
        if (!reads.SequenceEqual(new[] { (concrete, true), (concrete, true), (element, false),
                (concrete, true), (concrete, true), (variable, false) })
            || !new SourceGraphRewrite.LocalWrites(composite).Assigns(prefix, composite) || context.LocalType(prefix.Binding.Value) != null)
            throw new InvalidOperationException("A composite prefix stays visible to later arguments and statements, not outside its block");

        var unstampedCall = new BirCallStatic { Ret = concrete };
        var stampedCall = unstampedCall with { Sty = new TypeNode.Nullable(concrete) };
        var field = new BirFieldGet { Ret = concrete };
        if (context.Receiver(unstampedCall) != null || context.Receiver(stampedCall) != concrete
            || context.Receiver(field) != concrete || context.Receiver(Local(new BirLocalBinding())) != null)
            throw new InvalidOperationException("Source collection receiver recognition widened beyond its authored source facts");
        using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location]);
        var native = refs.PlatformTypeNode("System.Collections.Generic.List`1", [new TypeNode.Fqn("System.Int32")]);
        var projection = native with { Args = [new TypeNode.Star()] };
        var nativeInput = new BirParameter { Name = "items", Type = native };
        BirVariable Projected() => new() { Name = "items", Type = projection,
            Init = new BirLocal { Binding = nativeInput.Binding, Sty = native } };
        var immutable = Projected();
        var mutable = Projected();
        var alias = new BirVariable { Name = "items", Type = projection,
            Init = new BirLocal { Binding = immutable.Binding, Sty = projection } };
        var sentinel = Read(alias.Binding);
        var closedViews = new BirFunctionDeclaration { Params = new[] { nativeInput }, Body = new IBirStatement[] {
            immutable, mutable, new BirSetLocal { Binding = mutable.Binding, Value = Local(nativeInput.Binding) },
            alias, sentinel,
        } };
        var writes = new SourceGraphRewrite.LocalWrites(closedViews);
        var checkedViews = false;
        new CollectionSourceContext().VisitChildren(closedViews, (slot, scope) => {
            if (!ReferenceEquals(slot.Value, sentinel)) return;
            checkedViews = scope.ClosedView(immutable.Binding.Value) == native
                && scope.ClosedView(mutable.Binding.Value) == null
                && scope.PreferredView(Local(alias.Binding), projection, refs) == native;
        }, writes, refs);
        if (!checkedViews)
            throw new InvalidOperationException("A write through a same-display binding invalidated an unrelated closed collection view");
        Console.WriteLine("[source collection context] self-test OK (selected receiver facts, projection provenance, deferred captures, exact writes)");
    }
}
