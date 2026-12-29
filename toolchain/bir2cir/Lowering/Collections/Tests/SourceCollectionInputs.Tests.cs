using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class SourceCollectionInputs
{
    internal static void SelfTest()
    {
        var slot = new TypeNode.Tv("method", 0);
        var text = new TypeNode.Fqn("kotlin.String");
        var helper = new BirFunctionDeclaration {
            Name = "contentToString", Static = true, DeclarationId = "array-content",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Params = new[] { new BirParameter { Name = "value",
                Type = new TypeNode.Nullable(new TypeNode.Array(new TypeNode.Projection("out", slot))) } },
        };
        var iterator = new BirFunctionDeclaration { Name = "iterator", Params = Array.Empty<BirParameter>() };
        var openContract = new TypeNode.Fqn("probe.Contract", [new TypeNode.Tv("type", 1)]);
        var contract = new BirInterfaceDefinition {
            Name = "probe.Contract", Kind = "interface", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Interfaces = new TypeNode[] { new TypeNode.Fqn("probe.SuperContract", [new TypeNode.Tv("type", 0)]) },
        };
        var inner = new BirClassDefinition {
            Name = "probe.Inner", Kind = "class", SemanticOwner = "probe.Outer", OuterTypeParamCount = 1,
            Mods = new BirModifiers { Inner = true }, Methods = new[] { iterator },
            CapturedTypeParams = new[] { new BirTypeParameter { Name = "O" } },
            TypeParams = new[] { new BirTypeParameter { Name = "I" } },
            Interfaces = new TypeNode[] { openContract },
        };
        var property = new BirClassDefinition { Name = "probe.Property", Kind = "class",
            Methods = new[] { iterator with { PropertyName = "iterator", PropertyAccessor = "get" } } };
        var root = new BirFileDeclaration {
            FileClass = "kotlin.collections._ArraysKt", Methods = new[] { helper },
            Types = new IBirTypeDeclaration[] { inner, property, contract },
        };
        var typed = new SourceCollectionInputs(new[] { root }, null);
        var sourceArgs = new TypeNode[] { new TypeNode.Star() };
        var call = new SourceHelperCall("kotlin.collections._ArraysKt", "contentToString",
            [new TypeNode.Nullable(new TypeNode.Array(new TypeNode.Projection("out", slot)))],
            [new BirLocal { Binding = new BirLocalBinding() }], text, sourceArgs);
        {
            var selected = typed.Helpers.Create(call);
            var applied = new TypeNode.Fqn("probe.Inner", new TypeNode[] { slot, text });
            var application = typed.Applications.DeclarationArguments(applied);
            if (selected.DeclarationId.OrDefault() != "array-content"
                || selected.TypeArgs.Value[0] != new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"))
                || !ReferenceEquals(selected.Args.Value, call.Arguments)
                || !application.SequenceEqual(new TypeNode[] { text, slot })
                || typed.Definitions.GetValueOrDefault("probe.Inner") is not { Kind: "class", Arity: 2 } shape
                || !shape.Interfaces.SequenceEqual(new[] { openContract }))
                throw new InvalidOperationException("Source collection facts lost the helper, inner frame or declared interface");
            var reached = SupertypeGraph.Reachable(new SupertypeGraph.Def { Base = applied },
                typed.Definitions, refs: null, sourceOrder: typed.Applications);
            if (!reached.SequenceEqual(new (TypeNode.Fqn, bool)[] {
                    (applied, false), (new TypeNode.Fqn("probe.Contract", [slot]), true),
                    (new TypeNode.Fqn("probe.SuperContract", [slot]), true),
                }))
                throw new InvalidOperationException("Source collection hierarchy lost the constructed inner supertype arguments");
        }
        helper.DeclarationId = "changed-after-capture";
        inner.Mods.Value.Inner = false;
        inner.Methods = Array.Empty<BirFunctionDeclaration>();
        if (typed.Helpers.Create(call).DeclarationId.OrDefault() != "array-content"
            || typed.Applications.DeclarationArguments(new TypeNode.Fqn("probe.Inner", new TypeNode[] { slot, text }))[0] != text)
            throw new InvalidOperationException("Source collection inputs retained mutable declaration occurrences");

        foreach (var element in new TypeNode[] { text, new TypeNode.Star(), new TypeNode.Projection("in", text), new TypeNode.Projection("out", text) })
        {
            var operand = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Array(element) };
            var intrinsic = new BirIrOperation { Op = "dataClassArrayMemberToString", Args = new IBirExpression[] { operand } };
            var lowered = (BirCallStatic)DataClassArrayMemberLowering.Apply(intrinsic, typed.Helpers.Create);
            var expected = element is TypeNode.Star or TypeNode.Projection { Variance: "in" }
                ? new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"))
                : element is TypeNode.Projection projection ? projection.Of : element;
            if (lowered.DeclarationId.OrDefault() != "array-content" || lowered.TypeArgs.Value[0] != expected
                || !ReferenceEquals(lowered.Args.Value[0], operand))
                throw new InvalidOperationException("Owning array content helper lost source variance or operand ownership");
        }
        var edge = KotlinCollectionSlotSynthesis.FixtureProtocolEdge("kotlin.collections.MutableCollection", "add", "method", 1);
        edge.Owner = new TypeNode.Fqn("kotlin.collections.MutableCollection", [text]);
        var original = new BirCallInstance { Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("probe.List"), "list-add", overrides: new[] { edge, edge with { } }), Method = "add",
            Recv = new BirLocal { Binding = new BirLocalBinding() },
            Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding(), Sty = text } } };
        var statement = new BirExpressionStatement { Expr = original };
        var adapterTest = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration { Name = "use",
            Body = new IBirStatement[] { statement } } } };
        var noAliases = new Dictionary<string, string>();
        using var refs = KotlinCollectionSlotSynthesis.FixtureProtocols();
        var inputs = new SourceCollectionInputs([adapterTest], refs);
        CollectionHelperBinding.Apply([adapterTest], refs, noAliases, inputs);
        if (!ReferenceEquals(statement.Expr.Value, original) || original.DeclarationId.Value != "list-add")
            throw new InvalidOperationException("Unmaterialized collection adapter retargeted the original call");
        var collection = (TypeNode.Fqn)edge.Owner.Value;
        original.Target = original.Target.WithOwnerType(new TypeNode.Fqn("probe.List", [text, text]));
        original.Target = original.Target.WithOverrides(new[] {
            edge with { Owner = collection with { Args = [new TypeNode.Tv("type", 0)] } },
            edge with { Owner = collection with { Args = [new TypeNode.Tv("type", 1)] } },
        });
        CollectionHelperBinding.Apply([adapterTest], refs, noAliases, inputs);
        if (!ReferenceEquals(statement.Expr.Value, original))
            throw new InvalidOperationException("Equivalent applied collection edges changed the original call");
        original.Target = original.Target.WithOwnerType(new TypeNode.Fqn("probe.List", [text, new TypeNode.Fqn("kotlin.Int")]));
        void Reject()
        {
            try { CollectionHelperBinding.Apply([adapterTest], refs, noAliases, inputs); }
            catch (InvalidOperationException error) when (error.Message.Contains("one selected supplemental declaration")) { return; }
            throw new InvalidOperationException("Collection adapter accepted a conflicting or missing application");
        }
        Reject();
        // The selected body owns a direct call even when it satisfies several
        // different constructed obligations of the same collection slot.
        CollectionHelperBinding.Apply([adapterTest], refs, noAliases, inputs,
            new HashSet<string> { original.DeclarationId.Value });
        if (!ReferenceEquals(statement.Expr.Value, original) || original.DeclarationId.Value != "list-add")
            throw new InvalidOperationException("Multiple collection obligations displaced the selected authored call");
        original.Target = original.Target.WithOverrides(new[] { edge with { Owner = collection with { Args = null } } });
        Reject();
        Console.WriteLine("[source collection inputs] self-test OK (constructed supertypes, capture clock, source array projections)");
    }
}
