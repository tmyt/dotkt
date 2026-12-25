using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;

static class SourceOwnerClosureTests
{
    internal static void Run()
    {
        TypeNode variable = new TypeNode.Tv("method", 0);
        TypeNode integer = new TypeNode.Fqn("kotlin.Int");
        TypeNode text = new TypeNode.Fqn("kotlin.String");
        TypeNode.Fqn Bound(TypeNode argument) => new("Owner", new[] { argument });
        BirCallInstance Call(IBirExpression receiver, TypeNode owner = null) => new() {
            Target = BirInstanceTarget.Lowered(owner ?? new TypeNode.Fqn("Owner")), Method = "read",
            Recv = DotKt.Cir.OptionalField<IBirExpression>.Of(receiver), Args = Array.Empty<IBirExpression>(),
        };
        BirReturn Return(IBirExpression value) => new() { Value = DotKt.Cir.OptionalField<IBirExpression>.Of(value) };
        var foreign = new TypeNode.Fqn("Owner") { Assembly = "Other" };
        var item = new BirParameter { Name = "item", Type = variable };
        var nullable = new BirParameter { Name = "nullable", Type = new TypeNode.Nullable(variable) };
        var platform = new BirParameter { Name = "platform", Type = new TypeNode.Oblivious(variable) };
        var capturedItem = new BirCaptureDescriptor { Name = "item", Binding = new BirLocalBinding(), Type = integer };
        var captureCall = Call(new BirLocal { Binding = item.Binding });
        var suspendedCall = Call(new BirLocal { Binding = capturedItem.Binding });
        var lambda = new BirNewSuspendLambda {
            Params = Array.Empty<BirLambdaParameter>(),
            TypeParams = new[] { new BirTypeParameter { Name = "S", Constraints = new TypeNode[] { Bound(text) } } },
            Captures = new[] { capturedItem },
            CapValues = new IBirExpression[] { captureCall }, Body = new IBirStatement[] { Return(suspendedCall) },
        };
        var method = new BirFunctionDeclaration {
            Name = "source", TypeParams = new[] { new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { Bound(integer) } } },
            Params = new[] { item, nullable, platform },
            Body = new IBirStatement[] {
                Return(Call(new BirLocal { Binding = item.Binding, Sty = text })),
                Return(Call(new BirCallStatic { Ret = variable, Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Factory")),
                Method = "get" })),
                Return(Call(new BirLocal { Binding = item.Binding }, Bound(text))),
                Return(lambda),
                Return(Call(new BirLocal { Binding = nullable.Binding })), Return(Call(new BirLocal { Binding = platform.Binding })),
                new BirExpressionStatement { Expr = new BirNativeInstance {
                    Type = new TypeNode.Fqn("Owner"), Recv = new BirLocal { Binding = item.Binding }, Method = "read" } },
                new BirExpressionStatement { Expr = new BirGenericInstance {
                    Type = new TypeNode.Fqn("Owner"), Recv = new BirLocal { Binding = item.Binding }, Method = "read" } },
                new BirExpressionStatement { Expr = new BirPropertyGet {
                    Type = new TypeNode.Fqn("Owner"), Recv = new BirLocal { Binding = item.Binding } } },
                new BirExpressionStatement { Expr = new BirPropertySet {
                    Type = new TypeNode.Fqn("Owner"), Recv = new BirLocal { Binding = item.Binding } } },
                Return(Call(new BirLocal { Binding = item.Binding }, foreign)),
            },
        };
        var memberInner = new BirParameter { Name = "inner", Type = new TypeNode.Tv("type", 1) };
        var ctorInner = new BirParameter { Name = "inner", Type = memberInner.Type };
        var captured = new BirClassDefinition {
            Name = "Captured", Kind = "class",
            CapturedTypeParams = new[] { new BirTypeParameter { Name = "Outer", Constraints = new TypeNode[] { Bound(text) } } },
            TypeParams = new[] { new BirTypeParameter { Name = "Inner", Constraints = new TypeNode[] { new TypeNode.Tv("type", 0) } } },
            Methods = new[] { new BirFunctionDeclaration {
                Name = "inheritedFrame", Params = new[] { memberInner },
                Body = new IBirStatement[] { Return(Call(new BirLocal { Binding = memberInner.Binding })) },
            } },
            Ctors = new[] { new BirConstructor {
                Params = new[] { ctorInner },
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = Call(new BirLocal { Binding = ctorInner.Binding }) } },
            } },
        };
        var input = new BirFileDeclaration { FileClass = "Source", Methods = new[] { method }, Types = new IBirTypeDeclaration[] {
            captured,
            new BirInterfaceDefinition { Name = "Contract", Kind = "interface", Methods = new[] { method } },
            new BirEnumDefinition { Name = "Enum", Kind = "enum", Methods = new[] { method } },
        } };
        var before = input.ToDom();
        var rewritten = SourceOwnerClosure.Apply(input);
        if (!JsonNode.DeepEquals(before, input.ToDom()))
            throw new InvalidOperationException("Owning source closure mutated its input");
        var statements = rewritten.Methods.Value[0].Body.Value;
        BirCallInstance Returned(int index) => (BirCallInstance)((BirReturn)statements[index]).Value.Value;
        if (Returned(0).OwnerType.Value != Bound(integer) || Returned(1).OwnerType.Value != Bound(integer)
            || Returned(2).OwnerType.Value != Bound(text) || !Returned(0)._erasedConstraintDispatch.HasValue
            || Returned(4).OwnerType.Value != Bound(integer) || Returned(5).OwnerType.Value != Bound(integer)
            || Returned(0)._erasedConstraintDispatch.Value || Returned(10).OwnerType.Value != foreign
            || ((BirCallInstance)((BirReturn)((BirClassDefinition)rewritten.Types.Value[0]).Methods.Value[0].Body.Value[0]).Value.Value)
                .OwnerType.Value != Bound(text))
            throw new InvalidOperationException("Source closure lost declaration, result or captured/transitive frames");
        var rewrittenLambda = (BirNewSuspendLambda)((BirReturn)statements[3]).Value.Value;
        if (((BirCallInstance)rewrittenLambda.CapValues.Value[0]).OwnerType.Value != Bound(integer)
            || !ReferenceEquals(rewrittenLambda.Body.Value, lambda.Body.Value)
            || suspendedCall.OwnerType.Value != new TypeNode.Fqn("Owner"))
            throw new InvalidOperationException("Source closure crossed the suspend-lambda declaration frame");

        var concreteItem = new BirVariable { Name = "item", Type = integer };
        var genericItem = new BirVariable { Name = "item", Type = variable };
        var shadowed = input with { Methods = new[] { method with { Body = new IBirStatement[] {
            concreteItem, genericItem, Return(Call(new BirLocal { Binding = concreteItem.Binding })),
            Return(Call(new BirLocal { Binding = genericItem.Binding })),
        } } } };
        var shadowedBody = SourceOwnerClosure.Apply(shadowed).Methods.Value[0].Body.Value;
        var unresolved = (BirCallInstance)((BirReturn)shadowedBody[^2]).Value.Value;
        var resolved = (BirCallInstance)((BirReturn)shadowedBody[^1]).Value.Value;
        if (unresolved._erasedConstraintDispatch.IsPresent || unresolved.OwnerType.Value != new TypeNode.Fqn("Owner")
            || resolved.OwnerType.Value != Bound(integer))
            throw new InvalidOperationException("Source closure conflated same-display declarations instead of selecting the exact binding");

        TypeNode next = new TypeNode.Tv("method", 1);
        foreach (var (constraints, erased, expectedErasure) in new (TypeNode[], TypeNode[], bool?)[] {
            (new TypeNode[] { Bound(integer), Bound(text) }, Array.Empty<TypeNode>(), null),
            (new[] { variable }, Array.Empty<TypeNode>(), null),
            (Array.Empty<TypeNode>(), new TypeNode[] { Bound(integer) }, true),
            (Array.Empty<TypeNode>(), new[] { next }, true),
            (new[] { next }, new[] { next }, null),
            (new[] { next, Bound(integer) }, Array.Empty<TypeNode>(), false),
        })
        {
            var local = new BirVariable { Name = "item", Type = variable };
            var source = input with { Methods = new[] { method with {
                TypeParams = new[] { new BirTypeParameter { Name = "T", Constraints = constraints, ErasedInnerConstraints = erased },
                    new BirTypeParameter { Name = "U", Constraints = new TypeNode[] { new TypeNode.Nullable(Bound(integer)) } } },
                Body = new IBirStatement[] { local, Return(Call(new BirLocal { Binding = local.Binding })) },
            } } };
            var call = (BirCallInstance)((BirReturn)SourceOwnerClosure.Apply(source).Methods.Value[0].Body.Value[^1]).Value.Value;
            if (call.OwnerType.Value != (expectedErasure.HasValue ? Bound(integer) : new TypeNode.Fqn("Owner"))
                || call._erasedConstraintDispatch.IsPresent != expectedErasure.HasValue
                || expectedErasure.HasValue && call._erasedConstraintDispatch.Value != expectedErasure.Value)
                throw new InvalidOperationException("Source closure guessed an ambiguous/cyclic bound or lost erased-edge provenance");
        }
        var stamp = new BirCallInstance { Sty = text, Ret = integer, DynRet = variable };
        var empty = new Dictionary<BirLocalBinding, TypeNode>();
        if (BirGraphStaticType.Surface((IBirExpression)stamp, empty) != text
            || BirGraphStaticType.Surface((IBirExpression)(stamp with { Sty = default }), empty) != integer
            || BirGraphStaticType.Surface((IBirExpression)(stamp with { Sty = default, Ret = default }), empty) != variable)
            throw new InvalidOperationException("Owning source type facts changed result-stamp precedence");
        var array = new BirLocalBinding();
        var outer = new BirLocalBinding();
        var blockLocal = new BirVariable { Name = "inner", Type = variable };
        var scope = new Dictionary<BirLocalBinding, TypeNode> {
            [array] = new TypeNode.Array(variable), [outer] = text,
        };
        foreach (var (node, expectedType) in new (BirGraphValue, TypeNode)[] {
            (new BirConditional { Then = new BirThrowExpression(), Else = new BirConstant { Type = integer } }, integer),
            (new BirValueBlock { Stmts = new IBirStatement[] { blockLocal }, Result = new BirLocal { Binding = blockLocal.Binding } }, variable),
            (new BirValueBlock { Result = new BirLocal { Binding = outer } }, text),
            (new BirArrayGet { Array = new BirLocal { Binding = array } }, variable),
            (new BirArrayGet { Array = new BirConstant { Type = new TypeNode.Fqn("kotlin.IntArray") } }, integer),
            (new BirNewArray { Elem = variable }, new TypeNode.Fqn("kotlin.Array", new[] { variable })),
            (new BirNewArrayInit { Elem = variable }, new TypeNode.Fqn("kotlin.Array", new[] { variable })),
            (new BirNewArraySized { Elem = variable }, new TypeNode.Fqn("kotlin.Array", new[] { variable })),
            (new BirSpreadConcat { Elem = variable }, new TypeNode.Fqn("kotlin.Array", new[] { variable })),
            (new BirEnumValues { Type = variable }, new TypeNode.Fqn("kotlin.Array", new[] { variable })),
            (new BirNewClosure { ClosureType = new TypeNode.Fqn("CapturedValue", new[] { integer }) }, new TypeNode.Fqn("CapturedValue")),
            (new BirNullableWrap { Elem = variable }, new TypeNode.Nullable(variable)),
            (new BirCast { Type = integer, E = new BirLocal { Binding = outer } }, integer),
            (new BirDelegateInvoke { FuncType = new TypeNode.Fn(false, variable, Array.Empty<TypeNode>()) }, variable),
        })
            if (BirGraphStaticType.Surface(node, scope) != expectedType)
                throw new InvalidOperationException("Owning structural type changed for " + node.GetType().Name);
        Console.WriteLine("[owning source owner closure] self-test OK (frames, source ownership, scoped suspension, ambiguity, cycles, erased proofs, stamps)");
    }
}
