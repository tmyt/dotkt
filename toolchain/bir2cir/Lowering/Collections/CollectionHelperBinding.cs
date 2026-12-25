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
           "params":[{"name":"m","binding":0,"type":{"t":"fqn","name":"kotlin.Any"}},
                     {"name":"view","binding":1,"type":{"t":"nullable","of":{"t":"fqn","name":"kotlin.Any"}}}],
           "ret":{"t":"fqn","name":"kotlin.collections.Set","args":[{"t":"tv","scope":"method","i":0}]},"body":[]},
          {"name":"use","declarationId":"map-use","static":true,"typeParams":[{"name":"A"},{"name":"B"}],"params":[{"name":"map","binding":2,"type":{"t":"fqn","name":"kotlin.Any"}}],
           "ret":{"t":"fqn","name":"kotlin.Unit"},"body":[
            {"k":"callInstance","target":{"kind":"kotlin","declarationId":"map.keys","ownerType":{"t":"fqn","name":"kotlin.collections.Map","args":[
              {"t":"projection","variance":"out","of":{"t":"tv","scope":"method","i":1}},
              {"t":"tv","scope":"method","i":0}]}},
             "method":"keys","prop":"get","recv":{"k":"local","binding":2},"args":[],
             "sty":{"t":"fqn","name":"kotlin.collections.Set","args":[{"t":"tv","scope":"method","i":1}]}}]}]}
        """)!.AsObject();
        var aliases = new Dictionary<string, string> {
            ["kotlin.collections.Map"] = "System.Collections.Generic.IDictionary",
            ["kotlin.collections.Set"] = "System.Collections.Generic.ISet",
        };
        ApplyFixture(root, null, aliases, CaptureFixture(root), id =>
            id == "map.keys" ? new("kotlin.collections.Map", "keys", 0, false) : null);
        var call = root["methods"][1]["body"][0];
        if (Text(call["target"][DeclarationIdentityBinding.Key]) != "map-keys" || Text(call["k"]) != "callStatic"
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
        var actual = new BirParameter { Name = "value", Type = collection };
        var caller = new BirFunctionDeclaration {
            Name = "render", DeclarationId = "render-caller", Static = true,
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Params = new[] { actual },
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
        BirLocal Operand() => new() { Binding = actual.Binding, Sty = collection };
        BirExpressionStatement Statement(IBirExpression expression) => new() { Expr = OptionalField<IBirExpression>.Of(expression) };
        var typedArguments = new IBirExpression[] { new BirLocal { Binding = actual.Binding } };
        var captured = new SourceCollectionInputs(new[] { source, description }, null);
        Func<SourceHelperCall, BirCallStatic> create = captured.Helpers.Create;
        BirCallStatic Render() => FaithfulHints.ValueDescription(new BirLocal { Binding = actual.Binding },
            FaithfulHints.CollKind.Coll, collection, create, framework);
        BirCallStatic Generic() => create(new SourceHelperCall("kotlin.collections.ClrCollectionDefaultsKt",
            "clrCollIsEmpty", [collection], typedArguments, null, [variable]));
        var typedRender = Generic();
        caller.Body = new IBirStatement[] {
            Statement(Render()),
            Statement(new BirConcat { Parts = new IBirExpression[] { Operand() } }),
            Statement(new BirObjectMethod { Method = "toString", Recv = Operand() }),
            Statement(Generic()), Statement(Generic()), Statement(Generic()),
        };
        source = (BirFileDeclaration)ObjectSlotRename.Apply(source);
        source = (BirFileDeclaration)FaithfulHintRecognition.Apply(source, create, framework);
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
        var nextFormal = 3;
        JsonObject Helper(string name, TypeNode[] signature = null) => new() {
            ["name"] = name, [DeclarationIdentityBinding.Key] = name, ["static"] = true,
            ["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" }),
            ["params"] = new JsonArray((signature ?? MemberCallSubstitution.CollectionHelperTypes(helperOwner, name))
                .Select((type, index) => (JsonNode)new JsonObject { ["name"] = "p" + index, ["binding"] = nextFormal++, ["type"] = TypeJson.Write(type) }).ToArray()),
            ["ret"] = TypeJson.Write(boolType), ["body"] = new JsonArray(),
        };
        var slots = new Dictionary<string, SourceModuleIndex.Declaration?> {
            ["collection-contains"] = new("kotlin.collections.Collection", "contains", 1, false),
        };
        JsonObject Target(string owner, TypeNode element, string member, int count)
        {
            var target = new JsonObject { ["ownerType"] = TypeJson.Write(new TypeNode.Fqn(owner, [element])) };
            if (owner == "probe.QueryOwner") target["kind"] = "inherited";
            else {
                var id = owner + "." + member;
                slots[id] = new(owner, member, count, false);
                target["kind"] = "kotlin";
                target["declarationId"] = id;
            }
            return target;
        }
        JsonObject Call(string owner, TypeNode element, string member, params JsonNode[] arguments) => new() {
            ["k"] = "callInstance", ["target"] = Target(owner, element, member, arguments.Length),
            ["method"] = member, ["args"] = new JsonArray(arguments),
            ["recv"] = new JsonObject { ["k"] = "local", ["binding"] = 0 }, ["sty"] = TypeJson.Write(boolType),
        };
        var body = new JsonArray(
            Call("kotlin.collections.Collection", variable, "isEmpty"),
            Call("kotlin.collections.Collection", new TypeNode.Star(), "isEmpty"),
            Call("kotlin.collections.List", variable, "listIterator"),
            Call("kotlin.collections.MutableCollection", new TypeNode.Projection("in", variable), "add",
                new JsonObject { ["k"] = "local", ["binding"] = 1 }));
        var bound = Call("kotlin.collections.Collection", variable, "isEmpty");
        bound["clrOwnerResolved"] = true;
        body.Add(bound);
        body.Add(Call("kotlin.collections.Set", new TypeNode.Star(), "iterator"));
        body.Add(Call("kotlin.collections.Iterable", variable, "iterator"));
        body.Add(Call("kotlin.collections.Set", variable, "contains",
            new JsonObject { ["k"] = "local", ["binding"] = 1 }));
        body.Add(Call("kotlin.collections.Collection", variable, "containsAll",
            new JsonObject { ["k"] = "local", ["binding"] = 2 }));
        body.Add(Call("kotlin.collections.MutableSet", variable, "contains",
            new JsonObject { ["k"] = "local", ["binding"] = 1 }));
        body.Add(Call("kotlin.collections.MutableCollection", new TypeNode.Star(), "containsAll",
            new JsonObject { ["k"] = "local", ["binding"] = 2 }));
        body.Add(Call("kotlin.collections.MutableList", new TypeNode.Projection("out", variable), "contains",
            new JsonObject { ["k"] = "local", ["binding"] = 1 }));
        var inheritedQuery = Call("probe.QueryOwner", variable, "contains",
            new JsonObject { ["k"] = "local", ["binding"] = 1 });
        inheritedQuery["target"]["overrides"] = new JsonArray(new JsonObject {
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
        innerQuery["target"]["ownerType"] = TypeJson.Write(new TypeNode.Fqn("probe.InnerQuery",
            new TypeNode[] { variable, new TypeNode.Fqn("kotlin.String") }));
        innerQuery["target"]["overrides"][0]["owner"]["args"][0] = TypeJson.Write(new TypeNode.Tv("type", 1));
        var innerIndex = body.Count;
        body.Add(innerQuery);
        var selectedIteratorIndex = body.Count;
        body.Add(new JsonObject {
            ["k"] = "callInstance", ["method"] = "iterator", ["target"] = new JsonObject { ["kind"] = "kotlin", [DeclarationIdentityBinding.Key] = "selected-iterator",
            ["ownerType"] = TypeJson.Write(new TypeNode.Fqn("probe.IndirectReceiver", [variable])) },
            ["recv"] = new JsonObject { ["k"] = "local", ["binding"] = 0 },
            ["args"] = new JsonArray(),
            ["sty"] = TypeJson.Write(new TypeNode.Fqn("kotlin.collections.Iterator", [variable])),
        });
        var unknown = Call("kotlin.collections.List", variable, "listIterator");
        unknown["target"][DeclarationIdentityBinding.Key] = "unknown";
        var unknownIndex = body.Count;
        body.Add(unknown);
        var methods = new JsonArray(Helper("clrProjectedViewListIterator"));
        foreach (var slot in new[] { ProjectedCollectionSlot.Add, ProjectedCollectionSlot.Empty, ProjectedCollectionSlot.Iterator,
            ProjectedCollectionSlot.Contains, ProjectedCollectionSlot.ContainsAll })
            methods.Add(Helper(slot.Helper, slot.Signature()));
        methods.Add(new JsonObject { ["name"] = "use", [DeclarationIdentityBinding.Key] = "use-collections",
            ["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" }),
            ["params"] = new JsonArray(new[] { "receiver", "value", "values" }.Select((label, binding) => (JsonNode)new JsonObject {
                ["name"] = label, ["binding"] = binding, ["type"] = TypeJson.Fqn("kotlin.Any"),
            }).ToArray()), ["ret"] = TypeJson.Write(boolType), ["body"] = body });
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
        body[0]["method"] = "iterator"; // display spelling is not authority for helper substitution
        ApplyFixture(root, framework, aliases, CaptureFixture(root), id => slots.GetValueOrDefault(id));
        if (Text(body[0]["target"][DeclarationIdentityBinding.Key]) != "clrProjectedViewIsEmpty"
            || body[0]["args"][2]["value"].GetValue<int>() != 0
            || TypeJson.Read(body[0]["args"][1]["type"]) is not TypeNode.Fqn {
                Name: "System.Collections.Generic.IReadOnlyCollection`1", Args: [TypeNode.Tv { Scope: "method", I: 0 }] }
            || Text(body[1]["target"][DeclarationIdentityBinding.Key]) != "clrProjectedViewIsEmpty"
            || Text(body[1]["args"][1]["k"]) != "const"
            || Text(body[2]["target"][DeclarationIdentityBinding.Key]) != "clrProjectedViewListIterator"
            || body[2]["args"] is not JsonArray { Count: 3 }
            || body[2]["args"][2]["value"].GetValue<int>() != 3
            || Text(body[3]["target"][DeclarationIdentityBinding.Key]) != "clrProjectedCollAdd"
            || Text(body[4]["k"]) != "callInstance"
            || Text(body[5]["target"][DeclarationIdentityBinding.Key]) != "clrProjectedViewIterator"
            || body[5]["args"][2]["value"].GetValue<int>() != 1
            || Text(body[5]["args"][1]["k"]) != "const"
            || Text(body[6]["target"][DeclarationIdentityBinding.Key]) != "clrProjectedViewIterator"
            || body[6]["args"][2]["value"].GetValue<int>() != 2
            || TypeJson.Read(body[6]["args"][1]["type"]) is not TypeNode.Fqn {
                Name: "System.Collections.Generic.IEnumerable`1", Args: [TypeNode.Tv { Scope: "method", I: 0 }] }
            || Text(body[7]["target"][DeclarationIdentityBinding.Key]) != "clrProjectedViewContains"
            || Text(body[8]["target"][DeclarationIdentityBinding.Key]) != "clrProjectedViewContainsAll"
            || Text(body[9]["target"][DeclarationIdentityBinding.Key]) != "clrProjectedViewContains"
            || body[9]["args"][2]["value"].GetValue<int>() != 4
            || TypeJson.Read(body[9]["args"][1]["type"]) is not TypeNode.Fqn {
                Name: "System.Collections.Generic.ISet`1", Args: [TypeNode.Tv { Scope: "method", I: 0 }] }
            || Text(body[10]["target"][DeclarationIdentityBinding.Key]) != "clrProjectedViewContainsAll"
            || body[10]["args"][2]["value"].GetValue<int>() != 5
            || Text(body[10]["args"][1]["k"]) != "const"
            || Text(body[11]["target"][DeclarationIdentityBinding.Key]) != "clrProjectedViewContains"
            || body[11]["args"][2]["value"].GetValue<int>() != 6
            || Text(body[inheritedIndex]["target"][DeclarationIdentityBinding.Key]) != "clrProjectedViewContains"
            || TypeJson.Read(body[inheritedIndex]["typeArgs"][0]) != variable
            || Text(body[inheritedIndex + 1]["k"]) != "callInstance"
            || TypeJson.Read(body[innerIndex]["typeArgs"][0]) != variable
            || Text(body[unknownIndex]["k"]) != "callInstance"
            || Text(body[selectedIteratorIndex]["k"]) != "callInstance"
            || Text(body[selectedIteratorIndex]["target"][DeclarationIdentityBinding.Key]) != "selected-iterator")
            throw new InvalidOperationException("Source collection helper selection changed projection, default index or exact-owner routing");
        var materialized = ReadFixture(root);
        NullableRepresentationMaterialization.Apply(new[] { materialized }, _ => false,
            policy: new GenericRepresentationPolicy(aliases));
        var materializedCall = (BirCallStatic)((BirExpressionStatement)materialized.Methods.Value[^1].Body.Value[0]).Expr.Value;
        if (materializedCall.TypeArgs.Value.Length != 1 || materializedCall.TypeArgs.Value[0] != variable)
            throw new InvalidOperationException("Source collection helper changed its canonical argument");
        // The selected iterator's declaration is not in this file. The late
        // pass must not mistake that for an implicit CLR iterator request.
        var iteratorUse = (BirExpressionStatement)materialized.Methods.Value[^1].Body.Value[selectedIteratorIndex];
        var late = new BirFileDeclaration { FileClass = "probe.IteratorConsumer", Methods = new[] {
            new BirFunctionDeclaration { Name = "call", Params = materialized.Methods.Value[^1].Params, Body = new IBirStatement[] { iteratorUse } }
        } };
        MemberCallSubstitution.Apply(late, framework, null, null, null, null, null, null, framework.SelectedStdlibDeclaration);
        if (iteratorUse.Expr.Value is not BirCallInstance { DeclarationId.Value: "selected-iterator" })
            throw new InvalidOperationException("Physical call substitution replaced a selected Kotlin iterator");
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
        IReadOnlyDictionary<string, string> aliases, SourceCollectionInputs captured,
        Func<string, SourceModuleIndex.Declaration?> selectedDeclaration)
    {
        var source = ReadFixture(root);
        Apply(new[] { source }, references, aliases, captured, selectedDeclaration: selectedDeclaration);
        var methods = root["methods"].AsArray();
        var lowered = source.ToDom()["methods"].AsArray();
        for (var method = 0; method < lowered.Count; method++)
        {
            methods[method]["params"] = lowered[method]["params"]?.DeepClone();
            if (methods[method]?["body"] is not JsonArray body) continue;
            var statements = lowered[method]["body"].AsArray();
            for (var index = 0; index < statements.Count; index++)
                body[index] = statements[index]["expr"].DeepClone();
        }
    }

    static string Text(JsonNode node) => (node as JsonValue)?.TryGetValue<string>(out var text) == true ? text : null;
}
