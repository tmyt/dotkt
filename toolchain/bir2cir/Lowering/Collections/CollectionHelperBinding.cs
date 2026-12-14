using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Select the binding-owned Kotlin implementation while receiver arguments still denote source types.
// The resulting ordinary declaration-bound call participates in demand analysis and frame materialization;
// selecting it after erasure would require guessing source arguments from an invariant CLR storage type.
static partial class CollectionHelperBinding
{
    const string HelperOwner = "kotlin.collections.ClrMapDefaultsKt";


    public static void SelfTest()
    {
        var root = JsonNode.Parse("""
        {"fileClass":"kotlin.collections.ClrMapDefaultsKt","methods":[
          {"name":"clrMapKeys","declarationId":"map-keys","static":true,"typeParams":[{"name":"K"},{"name":"V"}],
           "params":[{"name":"m","type":{"t":"fqn","name":"kotlin.Any"}},
                     {"name":"view","type":{"t":"nullable","of":{"t":"fqn","name":"kotlin.Any"}}}],
           "ret":{"t":"fqn","name":"kotlin.collections.Set","args":[{"t":"tv","scope":"method","i":0}]},"body":[]},
          {"name":"use","declarationId":"map-use","static":true,"typeParams":[{"name":"A"},{"name":"B"}],"params":[],
           "ret":{"t":"fqn","name":"kotlin.Unit"},"body":[
            {"k":"callInstance","ownerType":{"t":"fqn","name":"kotlin.collections.Map","args":[
              {"t":"projection","variance":"out","of":{"t":"tv","scope":"method","i":1}},
              {"t":"tv","scope":"method","i":0}]},
             "method":"keys","prop":"get","recv":{"k":"local","name":"map"},"args":[],
             "sty":{"t":"fqn","name":"kotlin.collections.Set","args":[{"t":"tv","scope":"method","i":1}]}}]}]}
        """)!.AsObject();
        var aliases = new Dictionary<string, string> {
            ["kotlin.collections.Map"] = "System.Collections.Generic.IDictionary",
            ["kotlin.collections.Set"] = "System.Collections.Generic.ISet",
        };
        ApplyFixture(root, null, aliases, CaptureFixture(root));
        var call = root["methods"][1]["body"][0];
        if (Text(call[DeclarationIdentityBinding.Key]) != "map-keys" || Text(call["k"]) != "callStatic"
            || TypeJson.Read(call["typeArgs"][0]) != new TypeNode.Tv("method", 1))
            throw new InvalidOperationException("Map helper binding lost the selected source argument");
        var materialized = ReadFixture(root);
        NullableRepresentationMaterialization.Apply(new[] { materialized }, _ => false,
            policy: new GenericRepresentationPolicy(aliases));
        var materializedCall = (BirCallStatic)((BirExpressionStatement)materialized.Methods.Value[1].Body.Value[0]).Expr.Value;
        if (materializedCall.TypeArgs.Value.Length != 2
            || materialized.Methods.Value[1].NullableRepresentationFrame.IsPresent
            || materializedCall.TypeArgs.Value[0] != new TypeNode.Tv("method", 1))
            throw new InvalidOperationException("Source-bound map helper did not retain its canonical source argument");
        Console.WriteLine("[map default binding] self-test OK (source selection, projected argument, canonical representation)");
        CollectionSelectionSelfTest();
        SemanticHelperSelfTest();
        SourceContextSelfTest();
    }

    static void SemanticHelperSelfTest()
    {
        using var framework = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var variable = new TypeNode.Tv("method", 0);
        var collection = new TypeNode.Fqn("kotlin.collections.Collection", new TypeNode[] { variable });
        var caller = new BirFunctionDeclaration {
            Name = "render", DeclarationId = "render-caller", Static = true,
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Params = Array.Empty<BirParameter>(),
            Ret = new TypeNode.Fqn("kotlin.String"), Body = Array.Empty<IBirStatement>(),
        };
        var source = new BirFileDeclaration {
            FileClass = "kotlin.collections.ClrCollectionDefaultsKt",
            Methods = new[] {
                new BirFunctionDeclaration {
                    Name = "clrCollIsEmpty", DeclarationId = "is-empty-collection", Static = true,
                    TypeParams = new[] { new BirTypeParameter { Name = "T" } },
                    Params = new[] { new BirParameter { Name = "value", Type = collection } },
                    Ret = new TypeNode.Fqn("kotlin.Boolean"), Body = Array.Empty<IBirStatement>(),
                }, caller,
            },
        };
        var aliases = new Dictionary<string, string> {
            ["kotlin.collections.Collection"] = "System.Collections.Generic.IReadOnlyCollection",
        };
        var anyN = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"));
        var description = new BirFileDeclaration {
            FileClass = "DotKt.Runtime.CompilerServices.ValueDescriptionRuntimeKt",
            Methods = new[] { new BirFunctionDeclaration {
                Name = "kotlinValueDescription", DeclarationId = "render-description", Static = true,
                Params = new[] { new BirParameter { Name = "value", Type = anyN },
                    new BirParameter { Name = "view", Type = anyN }, new BirParameter { Name = "family", Type = new TypeNode.Fqn("kotlin.Int") } },
                Ret = new TypeNode.Fqn("kotlin.String"), Body = Array.Empty<IBirStatement>(),
            } },
        };
        BirLocal Operand() => new() { Name = "value", Sty = collection };
        BirExpressionStatement Statement(IBirExpression expression) => new() { Expr = OptionalField<IBirExpression>.Of(expression) };
        var typedArguments = new IBirExpression[] { new BirLocal { Name = "value" } };
        var captured = new SourceCollectionInputs(new[] { source, description }, null);
        var bind = captured.Helpers.Bind;
        BirCallStatic Render() => FaithfulHints.ValueDescription(new BirLocal { Name = "value" },
            FaithfulHints.CollKind.Coll, collection, bind, framework);
        BirCallStatic Generic() => bind(new BirCallStatic {
            Owner = new TypeNode.Fqn("kotlin.collections.ClrCollectionDefaultsKt"), Method = "clrCollIsEmpty",
            Sig = new TypeNode[] { collection }, TypeArgs = new TypeNode[] { variable }, Args = typedArguments,
        });
        var typedRender = Generic();
        caller.Body = new IBirStatement[] {
            Statement(Render()),
            Statement(new BirConcat { Parts = new IBirExpression[] { Operand() } }),
            Statement(new BirObjectMethod { Method = "toString", Recv = Operand() }),
            Statement(Generic()), Statement(Generic()), Statement(Generic()),
        };
        source = (BirFileDeclaration)ObjectSlotRename.Apply(source);
        source = (BirFileDeclaration)FaithfulHintRecognition.Apply(source, bind, framework);
        Apply(new[] { source }, framework, aliases, captured);
        var body = caller.Body.Value;
        if (typedRender.DeclarationId.Value != "is-empty-collection"
            || !ReferenceEquals(typedRender.Args.Value, typedArguments)
            || typedRender.TypeArgs.Value.Single() != variable
            || ((BirExpressionStatement)body[0]).Expr.Value is not BirCallStatic { DeclarationId.Value: "render-description" }
            || ((BirExpressionStatement)body[1]).Expr.Value is not BirConcat {
                Parts.Value: [BirCallStatic { DeclarationId.Value: "render-description" }] }
            || ((BirExpressionStatement)body[2]).Expr.Value is not BirCallStatic { DeclarationId.Value: "render-description" })
            throw new InvalidOperationException("Semantic helper source binding changed the selected declaration");
        NullableRepresentationMaterialization.Apply(new[] { source, description }, _ => false,
            policy: new GenericRepresentationPolicy(aliases));
        var materializedCalls = new List<BirCallStatic>();
        caller.Visit(node => {
            if (node is BirCallStatic selected && selected.DeclarationId.OrDefault() == "is-empty-collection") materializedCalls.Add(selected);
        });
        if (materializedCalls.Count != 3 || materializedCalls.Any(selected => selected.TypeArgs.Value.Length != 1)
            || materializedCalls[0].TypeArgs.Value[0] != variable)
            throw new InvalidOperationException("Semantic helper changed its canonical argument");
        Console.WriteLine("[semantic helper binding] self-test OK (source identity, scoped binding, canonical argument)");
    }

    static void CollectionSelectionSelfTest()
    {
        using var framework = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        const string helperOwner = "kotlin.collections.ClrCollectionDefaultsKt";
        var variable = new TypeNode.Tv("method", 0);
        var boolType = new TypeNode.Fqn("kotlin.Boolean");
        JsonObject Helper(string name) => new() {
            ["name"] = name, [DeclarationIdentityBinding.Key] = name, ["static"] = true,
            ["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" }),
            ["params"] = new JsonArray(MemberCallSubstitution.CollectionHelperTypes(helperOwner, name)
                .Select((type, index) => (JsonNode)new JsonObject { ["name"] = "p" + index, ["type"] = TypeJson.Write(type) }).ToArray()),
            ["ret"] = TypeJson.Write(boolType), ["body"] = new JsonArray(),
        };
        JsonObject Call(string owner, TypeNode element, string member, params JsonNode[] arguments) => new() {
            ["k"] = "callInstance", ["ownerType"] = TypeJson.Write(new TypeNode.Fqn(owner, new[] { element })),
            ["method"] = member, ["args"] = new JsonArray(arguments),
            ["recv"] = new JsonObject { ["k"] = "local", ["name"] = "receiver" }, ["sty"] = TypeJson.Write(boolType),
        };
        var body = new JsonArray(
            Call("kotlin.collections.Collection", variable, "isEmpty"),
            Call("kotlin.collections.Collection", new TypeNode.Star(), "isEmpty"),
            Call("kotlin.collections.List", variable, "listIterator"),
            Call("kotlin.collections.MutableCollection", new TypeNode.Projection("in", variable), "add",
                new JsonObject { ["k"] = "local", ["name"] = "value" }));
        var bound = Call("kotlin.collections.Collection", variable, "isEmpty");
        bound["clrOwnerResolved"] = true;
        body.Add(bound);
        body.Add(Call("kotlin.collections.Set", new TypeNode.Star(), "iterator"));
        body.Add(Call("kotlin.collections.Iterable", variable, "iterator"));
        body.Add(Call("kotlin.collections.Set", variable, "contains",
            new JsonObject { ["k"] = "local", ["name"] = "value" }));
        body.Add(Call("kotlin.collections.Collection", variable, "containsAll",
            new JsonObject { ["k"] = "local", ["name"] = "values" }));
        body.Add(Call("kotlin.collections.MutableSet", variable, "contains",
            new JsonObject { ["k"] = "local", ["name"] = "value" }));
        body.Add(Call("kotlin.collections.MutableCollection", new TypeNode.Star(), "containsAll",
            new JsonObject { ["k"] = "local", ["name"] = "values" }));
        body.Add(Call("kotlin.collections.MutableList", new TypeNode.Projection("out", variable), "contains",
            new JsonObject { ["k"] = "local", ["name"] = "value" }));
        var inheritedQuery = Call("probe.QueryOwner", variable, "contains",
            new JsonObject { ["k"] = "local", ["name"] = "value" });
        inheritedQuery["overrides"] = new JsonArray(new JsonObject {
            ["owner"] = TypeJson.Write(new TypeNode.Fqn("kotlin.collections.Collection",
                new TypeNode[] { new TypeNode.Tv("type", 0) })),
            ["member"] = "contains", ["kind"] = "method", ["arity"] = 1,
            [DeclarationIdentityBinding.Key] = "collection-contains",
        });
        var inheritedIndex = body.Count;
        body.Add(inheritedQuery);
        var superQuery = inheritedQuery.DeepClone().AsObject();
        superQuery["super"] = true;
        body.Add(superQuery);
        var innerQuery = inheritedQuery.DeepClone().AsObject();
        innerQuery["ownerType"] = TypeJson.Write(new TypeNode.Fqn("probe.InnerQuery",
            new TypeNode[] { variable, new TypeNode.Fqn("kotlin.String") }));
        innerQuery["overrides"][0]["owner"]["args"][0] = TypeJson.Write(new TypeNode.Tv("type", 1));
        var innerIndex = body.Count;
        body.Add(innerQuery);
        BirClassDefinition IteratorOwner(string name, bool abstractSlot = false, bool propertySlot = false) => new() {
            Name = name, Kind = "class", Methods = new[] { new BirFunctionDeclaration {
                Name = "iterator", Abstract = abstractSlot, Params = Array.Empty<BirParameter>(), Body = Array.Empty<IBirStatement>(),
                PropertyName = propertySlot ? OptionalField<string>.Of("iterator") : default,
                PropertyAccessor = propertySlot ? OptionalField<string>.Of("get") : default,
            } },
        };
        var iteratorOwner = new TypeNode.Fqn("kotlin.collections.NestedIteratorProbe", new[] { variable });
        var declarations = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration {
            Name = "nestedIterator", Body = new IBirStatement[] {
                new BirExpressionStatement { Expr = new BirNewSam { SynthClass = IteratorOwner(iteratorOwner.Name) } },
            },
        } }, Types = new IBirTypeDeclaration[] {
            IteratorOwner("kotlin.collections.AbstractIteratorProbe", true),
            IteratorOwner("probe.IteratorProperty", propertySlot: true),
        } };
        var declaredIterators = MemberCallSubstitution.CollectDeclaredIteratorTypes(declarations);
        var iteratorCall = new BirCallInstance {
            OwnerType = iteratorOwner, Method = "iterator", Recv = new BirLocal { Name = "receiver" },
            Args = Array.Empty<IBirExpression>(),
            Ret = new TypeNode.Fqn("kotlin.collections.Iterator", new[] { variable }),
            Sty = new TypeNode.Fqn("kotlin.collections.Iterator", new[] { variable }),
        };
        BirCallStatic Missing(BirCallInstance call, bool declared)
        {
            var property = KotlinPropertyAccessors.TryCallIdentity(call.PropertyName.OrDefault(), call.PropertyAccessor.OrDefault(),
                call.Method.OrDefault(), call.Prop.OrDefault(), out _, out _);
            var plan = MemberCallSubstitution.SelectMissingCollectionIterator(call.Method.OrDefault(), call.Args.OrEmpty().Length,
                declared ? MemberCallSubstitution.IteratorProtocol.Declared : MemberCallSubstitution.IteratorProtocol.Generic,
                property, call.TypeArgs.OrEmpty().Length, call.Sty.OrDefault() ?? call.Ret.OrDefault());
            return plan == null ? null : RenderCollectionOperation(plan, call, framework, MemberCallSubstitution.CollectionOperationPhase.Physical);
        }
        if (!declaredIterators.Contains(iteratorOwner.Name)
            || !declaredIterators.Contains("kotlin.collections.AbstractIteratorProbe")
            || declaredIterators.Contains("probe.IteratorProperty")
            || Missing(iteratorCall, true) != null || Missing(iteratorCall, false) == null)
            throw new InvalidOperationException("Source iterator binding lost a concrete or abstract source iterator declaration");
        var mutableCall = (BirCallInstance)iteratorCall.DeepClone();
        mutableCall.OwnerType = new TypeNode.Fqn("probe.OtherOwner", new TypeNode[] { boolType, variable });
        mutableCall.Ret = new TypeNode.Fqn("kotlin.collections.MutableIterator", new TypeNode[] { new TypeNode.Tv("type", 0) });
        mutableCall.Sty = new TypeNode.Fqn("kotlin.collections.MutableIterator", new[] { variable });
        var mutableHelper = Missing(mutableCall, false);
        var readonlyCall = (BirCallInstance)mutableCall.DeepClone();
        readonlyCall.Ret = new TypeNode.Fqn("kotlin.collections.Iterator", new TypeNode[] { new TypeNode.Tv("type", 0) });
        readonlyCall.Sty = iteratorCall.Sty;
        var readonlyHelper = Missing(readonlyCall, false);
        var genericIteratorCall = (BirCallInstance)mutableCall.DeepClone();
        genericIteratorCall.TypeArgs = new[] { variable };
        var propertyCall = (BirCallInstance)mutableCall.DeepClone();
        propertyCall.Prop = "get";
        var preservedPropertyCall = (BirCallInstance)mutableCall.DeepClone();
        preservedPropertyCall.PropertyName = "iterator";
        preservedPropertyCall.PropertyAccessor = "get";
        if (mutableHelper.Method.Value != "clrMutableIterator" || mutableHelper.TypeArgs.Value[0] != variable
            || readonlyHelper.Method.Value != "iteratorOverEnumerable" || readonlyHelper.TypeArgs.Value[0] != variable
            || readonlyHelper.RuntimeStaticSlot is not { GenericArity: 1, Return: TypeNode.Fqn { Name: "kotlin.collections.Iterator$star", ProducerRelative: true } }
            || Missing(genericIteratorCall, false) != null || Missing(propertyCall, false) != null
            || Missing(preservedPropertyCall, false) != null)
            throw new InvalidOperationException("Undeclared iterator binding lost its source protocol or element");
        var iteratorDefinitions = new Dictionary<string, SupertypeGraph.Def> {
            ["probe.Derived"] = new() { Base = iteratorOwner },
        };
        if (MemberCallSubstitution.ResolveIteratorProtocol(new TypeNode.Fqn("probe.Derived"), declaredIterators,
                iteratorDefinitions, null, new Dictionary<string, string>(), out _) != MemberCallSubstitution.IteratorProtocol.Declared
            || MemberCallSubstitution.ResolveIteratorProtocol(new TypeNode.Fqn("probe.Derived"), declaredIterators,
                iteratorDefinitions, null, new Dictionary<string, string> { [iteratorOwner.Name] = "System.Object" }, out _) == MemberCallSubstitution.IteratorProtocol.Declared)
            throw new InvalidOperationException("Iterator binding lost inheritance or treated an alias as a Kotlin slot");
        var methods = new JsonArray(new[] { "clrProjectedViewIsEmpty", "clrProjectedViewIterator",
                "clrProjectedViewContains", "clrProjectedViewContainsAll", "clrProjectedViewListIterator", "clrProjectedCollAdd" }
            .Select(name => (JsonNode)Helper(name)).ToArray());
        methods.Add(new JsonObject { ["name"] = "use", [DeclarationIdentityBinding.Key] = "use-collections",
            ["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" }), ["params"] = new JsonArray(), ["ret"] = TypeJson.Write(boolType), ["body"] = body });
        var aliases = new Dictionary<string, string> {
            ["kotlin.collections.Collection"] = "System.Collections.Generic.IReadOnlyCollection",
            ["kotlin.collections.List"] = "System.Collections.Generic.IReadOnlyList",
            ["kotlin.collections.MutableCollection"] = "System.Collections.Generic.ICollection",
            ["kotlin.collections.Set"] = "System.Collections.Generic.IReadOnlyCollection",
            ["kotlin.collections.MutableSet"] = "System.Collections.Generic.ISet",
            ["kotlin.collections.MutableList"] = "System.Collections.Generic.IList",
            ["kotlin.collections.Iterable"] = "System.Collections.Generic.IEnumerable",
        };
        var root = new JsonObject { ["fileClass"] = helperOwner, ["methods"] = methods,
            ["types"] = new JsonArray(aliases.Keys.Select(name => (JsonNode)new JsonObject {
                ["name"] = name, ["kind"] = "interface", ["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" }), ["methods"] = new JsonArray(),
            }).ToArray()) };
        root["types"].AsArray().Add(new JsonObject {
            ["name"] = "probe.Outer", ["kind"] = "class", ["typeParams"] = new JsonArray(new JsonObject { ["name"] = "A" }),
        });
        root["types"].AsArray().Add(new JsonObject {
            ["name"] = "probe.InnerQuery", ["kind"] = "class", ["typeParams"] = new JsonArray(new JsonObject { ["name"] = "B" }),
            ["capturedTypeParams"] = new JsonArray(new JsonObject { ["name"] = "A" }), ["outerTypeParamCount"] = 1,
            ["semanticOwner"] = "probe.Outer", ["mods"] = new JsonObject { ["inner"] = true },
        });
        ApplyFixture(root, framework, aliases, CaptureFixture(root));
        if (Text(body[0][DeclarationIdentityBinding.Key]) != "clrProjectedViewIsEmpty"
            || body[0]["args"][2]["value"].GetValue<int>() != 0
            || TypeJson.Read(body[0]["args"][1]["type"]) is not TypeNode.Fqn {
                Name: "System.Collections.Generic.IReadOnlyCollection`1", Args: [TypeNode.Tv { Scope: "method", I: 0 }] }
            || Text(body[1][DeclarationIdentityBinding.Key]) != "clrProjectedViewIsEmpty"
            || Text(body[1]["args"][1]["k"]) != "const"
            || Text(body[2][DeclarationIdentityBinding.Key]) != "clrProjectedViewListIterator"
            || body[2]["args"] is not JsonArray { Count: 3 }
            || body[2]["args"][2]["value"].GetValue<int>() != 3
            || Text(body[3][DeclarationIdentityBinding.Key]) != "clrProjectedCollAdd"
            || Text(body[4]["k"]) != "callInstance"
            || Text(body[5][DeclarationIdentityBinding.Key]) != "clrProjectedViewIterator"
            || body[5]["args"][2]["value"].GetValue<int>() != 1
            || Text(body[5]["args"][1]["k"]) != "const"
            || Text(body[6][DeclarationIdentityBinding.Key]) != "clrProjectedViewIterator"
            || body[6]["args"][2]["value"].GetValue<int>() != 2
            || TypeJson.Read(body[6]["args"][1]["type"]) is not TypeNode.Fqn {
                Name: "System.Collections.Generic.IEnumerable`1", Args: [TypeNode.Tv { Scope: "method", I: 0 }] }
            || Text(body[7][DeclarationIdentityBinding.Key]) != "clrProjectedViewContains"
            || Text(body[8][DeclarationIdentityBinding.Key]) != "clrProjectedViewContainsAll"
            || Text(body[9][DeclarationIdentityBinding.Key]) != "clrProjectedViewContains"
            || body[9]["args"][2]["value"].GetValue<int>() != 4
            || TypeJson.Read(body[9]["args"][1]["type"]) is not TypeNode.Fqn {
                Name: "System.Collections.Generic.ISet`1", Args: [TypeNode.Tv { Scope: "method", I: 0 }] }
            || Text(body[10][DeclarationIdentityBinding.Key]) != "clrProjectedViewContainsAll"
            || body[10]["args"][2]["value"].GetValue<int>() != 5
            || Text(body[10]["args"][1]["k"]) != "const"
            || Text(body[11][DeclarationIdentityBinding.Key]) != "clrProjectedViewContains"
            || body[11]["args"][2]["value"].GetValue<int>() != 6
            || Text(body[inheritedIndex][DeclarationIdentityBinding.Key]) != "clrProjectedViewContains"
            || TypeJson.Read(body[inheritedIndex]["typeArgs"][0]) != variable
            || Text(body[inheritedIndex + 1]["k"]) != "callInstance"
            || TypeJson.Read(body[innerIndex]["typeArgs"][0]) != variable)
            throw new InvalidOperationException("Source collection helper selection changed projection, default index or exact-owner routing");
        var materialized = ReadFixture(root);
        NullableRepresentationMaterialization.Apply(new[] { materialized }, _ => false,
            policy: new GenericRepresentationPolicy(aliases));
        var materializedCall = (BirCallStatic)((BirExpressionStatement)materialized.Methods.Value[^1].Body.Value[0]).Expr.Value;
        if (materializedCall.TypeArgs.Value.Length != 1 || materializedCall.TypeArgs.Value[0] != variable)
            throw new InvalidOperationException("Source collection helper changed its canonical argument");
        Console.WriteLine("[collection helper binding] self-test OK (static family/preference, source selection, mutation, default index, exact owner, canonical argument)");
    }

    // These DOM-consumer fixtures keep direct expression handles for assertions.
    // Author their statement wrappers only in the owning capture fixture, before
    // helper preparation or collection binding mutates the original graph.
    static SourceCollectionInputs CaptureFixture(JsonObject root)
        => new(new[] { ReadFixture(root) }, null);

    static BirFileDeclaration ReadFixture(JsonObject root)
    {
        var source = root.DeepClone().AsObject();
        foreach (var method in (source["methods"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            if (method["body"] is JsonArray body)
                for (var index = 0; index < body.Count; index++)
                {
                    var expression = body[index];
                    body[index] = null;
                    body[index] = new JsonObject { ["k"] = "exprStmt", ["expr"] = expression };
                }
        return BirGraphDom.ReadBirFileDeclaration(source);
    }

    // Only fixture input/output is adapted: production never sends executable
    // bodies across a temporary DOM boundary to call this owning consumer.
    static void ApplyFixture(JsonObject root, ReferenceMetadataIndex references,
        IReadOnlyDictionary<string, string> aliases, SourceCollectionInputs captured)
    {
        var source = ReadFixture(root);
        Apply(new[] { source }, references, aliases, captured);
        var methods = root["methods"].AsArray();
        for (var method = 0; method < source.Methods.Value.Length; method++)
        {
            if (methods[method]?["body"] is not JsonArray body) continue;
            var statements = source.Methods.Value[method].Body.OrEmpty();
            for (var index = 0; index < statements.Length; index++)
                body[index] = ((BirGraphValue)((BirExpressionStatement)statements[index]).Expr.Value).ToDom();
        }
    }

    static string Text(JsonNode node) => (node as JsonValue)?.TryGetValue<string>(out var text) == true ? text : null;
}
