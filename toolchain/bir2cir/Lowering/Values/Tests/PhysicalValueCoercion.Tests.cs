using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class PhysicalValueCoercion
{
    internal static void SelfTest()
    {
        NumericOperandsSelfTest();
        NativeLocalAllocationSelfTest();
        static void BindResults(BirFileDeclaration file, int caller, params int[] selected)
        {
            var calls = new List<BirCallStatic>();
            file.Methods.Value[caller].Visit(node => { if (node is BirCallStatic call) calls.Add(call); });
            if (calls.Count != selected.Length) throw new InvalidOperationException("Test lost a selected call");
            for (var i = 0; i < selected.Length; i++)
                calls[i].LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(file.Methods.Value[selected[i]]);
        }
        var root = JsonNode.Parse("""
        {"fileClass":"ValueEdges","methods":[
          {"name":"nativeSlot","typeParams":[{"name":"T"}],"params":[{"name":"value","binding":0,"type":{"t":"tv","scope":"method","i":0}}],
           "ret":{"t":"tv","scope":"method","i":0},"body":[]},
          {"name":"read","typeParams":[{"name":"T"},{"name":"P"}],"params":[{"name":"value","binding":1,"type":{"t":"tv","scope":"method","i":0}}],
           "ret":{"t":"tv","scope":"method","i":1},"body":[{"k":"return","value":{
             "k":"callStatic","target":{"owner":{"t":"fqn","name":"ValueEdges"}},"method":"nativeSlot",
             "sig":[{"t":"tv","scope":"method","i":0}],"typeArgs":[{"t":"tv","scope":"method","i":0}],
             "args":[{"k":"local","binding":1}],"ret":{"t":"tv","scope":"method","i":1}}}]},
          {"name":"view","params":[{"name":"value","binding":2,"type":{"t":"fqn","name":"System.Object"}}],
           "ret":{"t":"fqn","name":"System.Collections.Generic.IReadOnlyList","args":[{"t":"fqn","name":"System.String"}]},
           "body":[{"k":"return","value":{"k":"local","binding":2}}]}]}
        """)!.AsObject();
        static JsonObject CopyView(JsonNode source, string name, int binding)
        {
            var view = source.DeepClone().AsObject();
            view["name"] = name;
            view["params"][0]["binding"] = binding;
            view["body"][0]["value"]["binding"] = binding;
            return view;
        }
        var carrierView = CopyView(root["methods"][2], "carrierView", 3);
        carrierView["params"][0]["type"] = TypeJson.Fqn("Carrier");
        root["methods"].AsArray().Add(carrierView);
        root["types"] = new JsonArray(new JsonObject { ["name"] = "PlainOwner", ["kind"] = "class" });
        root["types"].AsArray().Add(new JsonObject {
            ["name"] = "GenericOwner", ["kind"] = "class", ["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" }),
            ["base"] = TypeJson.Fqn("PlainOwner"),
            ["interfaces"] = new JsonArray(TypeJson.Fqn("Carrier")),
        });
        root["types"].AsArray().Add(new JsonObject {
            ["name"] = "UnrelatedOwner", ["kind"] = "class", ["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" }),
        });
        root["types"].AsArray().Add(new JsonObject {
            ["name"] = "InterfaceOwner", ["kind"] = "interface", ["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" }),
            ["interfaces"] = new JsonArray(TypeJson.Fqn("Carrier")),
        });
        root["types"].AsArray().Add(new JsonObject {
            ["name"] = "DerivedCarrier", ["kind"] = "interface",
            ["interfaces"] = new JsonArray(TypeJson.Fqn("Carrier")),
        });
        var exactLocalView = CopyView(carrierView, "exactLocalView", 4);
        exactLocalView["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" });
        exactLocalView["ret"] = TypeJson.Write(new TypeNode.Fqn("GenericOwner", new TypeNode[] { new TypeNode.Tv("method", 0) }));
        root["methods"].AsArray().Add(exactLocalView);
        var localBaseView = CopyView(carrierView, "localBaseView", 5);
        localBaseView["ret"] = TypeJson.Fqn("PlainOwner");
        root["methods"].AsArray().Add(localBaseView);
        var interfaceView = CopyView(exactLocalView, "interfaceView", 6);
        interfaceView["params"][0]["type"] = TypeJson.Fqn("DerivedCarrier");
        interfaceView["ret"] = TypeJson.Write(new TypeNode.Fqn("InterfaceOwner", new TypeNode[] { new TypeNode.Tv("method", 0) }));
        root["methods"].AsArray().Add(interfaceView);
        var blockLocalView = CopyView(exactLocalView, "blockLocalView", 7);
        blockLocalView["body"][0]["value"] = new JsonObject {
            ["k"] = "valueBlock", ["type"] = blockLocalView["ret"].DeepClone(),
            ["stmts"] = new JsonArray(new JsonObject {
                ["k"] = "var", ["name"] = "stored", ["binding"] = 8, ["type"] = TypeJson.Fqn("Carrier"),
                ["init"] = blockLocalView["body"][0]["value"].DeepClone(),
            }),
            ["result"] = new JsonObject { ["k"] = "local", ["binding"] = 8 },
        };
        root["methods"].AsArray().Add(blockLocalView);
        var unrelatedView = CopyView(exactLocalView, "unrelatedView", 9);
        unrelatedView["ret"] = TypeJson.Write(new TypeNode.Fqn("UnrelatedOwner", new TypeNode[] { new TypeNode.Tv("method", 0) }));
        root["methods"].AsArray().Add(unrelatedView);
        var referencedView = CopyView(exactLocalView, "referencedView", 10);
        referencedView["ret"] = TypeJson.Fqn("ReferencedOwner");
        root["methods"].AsArray().Add(referencedView);
        var localReceiver = JsonNode.Parse("""
          {"name":"localReceiver","typeParams":[{"name":"P"}],
           "params":[{"name":"value","binding":11,"type":{"t":"tv","scope":"method","i":0}}],
           "ret":{"t":"fqn","name":"System.Int32"},"body":[{"k":"return","value":{
             "k":"constrainedCall","target":{"iface":{"t":"fqn","name":"PlainOwner"}},
             "recvType":{"t":"tv","scope":"method","i":0},"method":"Read",
             "recv":{"k":"local","binding":11},"sig":[],"args":[],
             "ret":{"t":"fqn","name":"System.Int32"}}}]}
          """).AsObject();
        root["methods"].AsArray().Add(localReceiver);
        void AddScopedReceiver(string label, string assembly, int binding)
        {
            var method = localReceiver.DeepClone().AsObject();
            method["name"] = label;
            method["params"][0]["binding"] = binding;
            method["body"][0]["value"]["recv"]["binding"] = binding;
            method["body"][0]["value"]["target"]["kind"] = "external";
            method["body"][0]["value"]["target"]["memberRef"] = new JsonObject {
                ["kind"] = "method", ["assembly"] = assembly, ["declaringType"] = TypeJson.Fqn("PlainOwner"),
                ["name"] = "Read", ["returnType"] = TypeJson.Fqn("System.Int32"), ["parameterTypes"] = new JsonArray(),
            };
            root["methods"].AsArray().Add(method);
        }
        AddScopedReceiver("externalReceiver", "ClassProvider", 12);
        AddScopedReceiver("namesakeInterfaceReceiver", "InterfaceProvider", 13);
        root["types"].AsArray().Add(JsonNode.Parse("""
          {"name":"CapturedValue","kind":"class","typeParams":[{"name":"T"}],
           "ctors":[{"params":[{"name":"value","binding":14,"type":{"t":"tv","scope":"type","i":0}}],"body":[]}]}
          """));
        var closureCapture = JsonNode.Parse("""
          {"name":"closureCapture","typeParams":[{"name":"T"},{"name":"P"}],
           "params":[{"name":"value","binding":15,"type":{"t":"tv","scope":"method","i":1}}],
           "ret":{"t":"fqn","name":"void"},"body":[
             {"k":"exprStmt","expr":{"k":"newClosure","closureType":{"t":"fqn","name":"CapturedValue"},
               "typeArgs":[{"t":"tv","scope":"method","i":0}],"captures":[{"k":"local","binding":15}]}},
             {"k":"exprStmt","expr":{"k":"newClosure","closureType":{"t":"fqn","name":"CapturedValue"},
               "typeArgs":[{"t":"tv","scope":"method","i":1}],"captures":[{"k":"local","binding":15}]}}]}
          """).AsObject();
        root["methods"].AsArray().Add(closureCapture);
        var opaqueResults = JsonNode.Parse("""
          {"fileClass":"OpaqueResults","methods":[
            {"name":"nativeResult","params":[],"ret":{"t":"fqn","name":"NativeView"},"body":[]},
            {"name":"opaqueResult","params":[],"ret":{"t":"fqn","name":"System.Object"},"body":[]},
            {"name":"probe","params":[],"ret":{"t":"fqn","name":"void"},"body":[
              {"k":"var","name":"nativeAsObject","binding":0,"type":{"t":"fqn","name":"System.Object"},"init":{"k":"callStatic","target":{"owner":{"t":"fqn","name":"OpaqueResults"}},
                "method":"nativeResult","sig":[],"args":[],"ret":{"t":"fqn","name":"System.Object"}}},
              {"k":"var","name":"opaqueAsNative","binding":1,"type":{"t":"fqn","name":"NativeView"},"init":{"k":"callStatic","target":{"owner":{"t":"fqn","name":"OpaqueResults"}},
                "method":"opaqueResult","sig":[],"args":[],"ret":{"t":"fqn","name":"NativeView"}}},
              {"k":"var","name":"propertyAsObject","binding":2,"type":{"t":"fqn","name":"System.Object"},"init":{"k":"clrPropGet","type":{"t":"fqn","name":"NativeOwner"},
                "name":"Value","static":false,"recv":{"k":"const","type":{"t":"fqn","name":"NativeOwner"},"value":null},
                "ret":{"t":"fqn","name":"System.Object"},"memberRef":{"kind":"propertyAccessor",
                  "declaringType":{"t":"fqn","name":"NativeOwner"},"name":"get_Value",
                  "returnType":{"t":"fqn","name":"NativeView"},"parameterTypes":[]}}}]}]}
          """).AsObject();
        opaqueResults["methods"].AsArray().Add(opaqueResults["methods"][0].DeepClone());
        opaqueResults["methods"][3]["ret"] = TypeJson.Fqn("System.String");
        ApplyFixtureForSelfTest(new JsonNode[] { opaqueResults }, () => throw new InvalidOperationException("Unexpected Unit conversion"), _ => false,
            bind: file => BindResults(file, 2, 0, 1));
        var opaqueEdges = opaqueResults["methods"][2]["body"].AsArray();
        foreach (var (edge, expected) in opaqueEdges.Select((edge, index) => (edge,
                     index == 1 ? "System.Object" : "NativeView")))
            if (Str(edge["init"]["k"]) != "cast"
                || TypeJson.Read(edge["init"]["e"]["ret"]) != new TypeNode.Fqn(expected))
                throw new InvalidOperationException("Opaque reference projection lost an exact local/native result contract");
        var genericResults = JsonNode.Parse("""
          {"fileClass":"GenericResults","methods":[
            {"name":"read","typeParams":[{"name":"T"}],"params":[],"ret":{"t":"tv","scope":"method","i":0},"body":[]},
            {"name":"probe","typeParams":[{"name":"T"}],"params":[],"ret":{"t":"fqn","name":"void"},"body":[
              {"k":"var","name":"value","binding":0,"type":{"t":"fqn","name":"object"},"init":
                {"k":"callStatic","target":{"owner":{"t":"fqn","name":"GenericResults"}},"method":"read",
                 "typeArgs":[{"t":"tv","scope":"method","i":0}],"sig":[],"args":[],"ret":{"t":"fqn","name":"object"}}}]}]}
          """).AsObject();
        ApplyFixtureForSelfTest(new JsonNode[] { genericResults }, () => throw new InvalidOperationException("Unexpected Unit conversion"), _ => false,
            bind: file => BindResults(file, 1, 0));
        var genericBox = genericResults["methods"][1]["body"][0]["init"];
        if (Str(genericBox["k"]) != "cast"
            || TypeJson.Read(genericBox["type"]) != new TypeNode.Fqn("object")
            || TypeJson.Read(genericBox["e"]["ret"]) != new TypeNode.Tv("method", 0))
            throw new InvalidOperationException("A generic physical return lost boxing at its opaque value boundary");
        var valueResults = JsonNode.Parse("""
          {"fileClass":"ValueResults","methods":[
            {"name":"read","params":[],"ret":{"t":"fqn","name":"object"},"body":[]},
            {"name":"probe","params":[],"ret":{"t":"fqn","name":"void"},"body":[]}]}
          """).AsObject();
        var valueBody = valueResults["methods"][1]["body"].AsArray();
        JsonObject ReadAs(TypeNode type) => new() {
            ["k"] = "callStatic", ["target"] = new JsonObject { ["owner"] = TypeJson.Fqn("ValueResults") }, ["method"] = "read",
            ["sig"] = new JsonArray(), ["args"] = new JsonArray(), ["dynRet"] = TypeJson.Write(type),
        };
        var integer = new TypeNode.Fqn("System.Int32");
        var nullableInteger = new TypeNode.Nullable(integer);
        foreach (var type in new TypeNode[] { integer, nullableInteger, new TypeNode.Fqn("object") })
            valueBody.Add(new JsonObject { ["k"] = "var", ["name"] = "value" + valueBody.Count, ["binding"] = valueBody.Count,
                ["type"] = TypeJson.Write(type), ["init"] = ReadAs(type) });
        valueBody.Add(new JsonObject { ["k"] = "exprStmt", ["expr"] = ReadAs(integer) });
        ApplyFixtureForSelfTest(new JsonNode[] { valueResults }, () => throw new InvalidOperationException("Unexpected Unit conversion"),
            type => type.Name == "System.Int32", bind: file => BindResults(file, 1, 0, 0, 0, 0));
        valueBody = valueResults["methods"][1]["body"].AsArray();
        foreach (var position in new[] { 0, 1 })
            if (Str(valueBody[position]["init"]["k"]) != "cast"
                || TypeJson.Read(valueBody[position]["init"]["type"]) != (position == 0 ? integer : nullableInteger)
                || TypeJson.Read(valueBody[position]["init"]["e"]["dynRet"]) != new TypeNode.Fqn("object"))
                throw new InvalidOperationException("Consumed erased invocation lost its concrete value projection");
        if (Str(valueBody[2]["init"]["k"]) != "callStatic" || Str(valueBody[3]["expr"]["k"]) != "callStatic"
            || TypeJson.Read(valueBody[3]["expr"]["dynRet"]) != new TypeNode.Fqn("object"))
            throw new InvalidOperationException("Object storage or discarded invocation acquired a premature extraction");
        ApplyFixtureForSelfTest(new JsonNode[] { root }, () => throw new InvalidOperationException("Unexpected Unit conversion"), _ => false,
            isReferenceOwner: owner => owner is { Name: "PlainOwner", Assembly: "ClassProvider" },
            isExistentialOwner: owner => owner.Name is "Carrier" or "DerivedCarrier",
            isNativeReference: owner => owner.Name == "System.Collections.Generic.IReadOnlyList",
            referencedCarrier: (target, source) => target.Name == "ReferencedOwner" && source.Name == "Carrier",
            localCarriers: new Dictionary<string, string> { ["GenericOwner"] = "Carrier" },
            bind: file => BindResults(file, 1, 0));
        JsonObject Method(string name) => root["methods"].AsArray().OfType<JsonObject>().Single(method => Str(method["name"]) == name);
        carrierView = Method("carrierView");
        exactLocalView = Method("exactLocalView");
        interfaceView = Method("interfaceView");
        blockLocalView = Method("blockLocalView");
        unrelatedView = Method("unrelatedView");
        referencedView = Method("referencedView");
        localReceiver = Method("localReceiver");
        closureCapture = Method("closureCapture");
        var result = root["methods"][1]["body"][0]["value"];
        if (Str(result["k"]) != "cast" || TypeJson.Read(result["type"]) != new TypeNode.Tv("method", 1)
            || TypeJson.Read(result["e"]["ret"]) != new TypeNode.Tv("method", 0))
            throw new InvalidOperationException("Local generic value conversion lost the exact inner result slot");
        var view = root["methods"][2]["body"][0]["value"];
        if (Str(view["k"]) != "cast" || TypeJson.Read(view["type"]) != TypeJson.Read(root["methods"][2]["ret"]))
            throw new InvalidOperationException("Object storage did not convert to the declared reference value slot");
        if (Str(carrierView["body"][0]["value"]["k"]) != "cast")
            throw new InvalidOperationException("A declared carrier value lost its checked native interface view");
        if (Str(exactLocalView["body"][0]["value"]["k"]) != "cast"
            || Str(Method("localBaseView")["body"][0]["value"]["k"]) != "cast"
            || TypeJson.Read(exactLocalView["body"][0]["value"]["type"]) != TypeJson.Read(exactLocalView["ret"])
            || Str(unrelatedView["body"][0]["value"]["k"]) != "local")
            throw new InvalidOperationException("Local carrier conversion guessed a class or discarded the exact declaration closure");
        if (Str(referencedView["body"][0]["value"]["k"]) != "cast"
            || TypeJson.Read(referencedView["body"][0]["value"]["type"]) != TypeJson.Read(referencedView["ret"]))
            throw new InvalidOperationException("A referenced carrier lost its recorded target declaration");
        if (Str(interfaceView["body"][0]["value"]["k"]) != "cast"
            || TypeJson.Read(interfaceView["body"][0]["value"]["type"]) != TypeJson.Read(interfaceView["ret"]))
            throw new InvalidOperationException("A derived carrier lost its declared generic interface value slot");
        if (Str(blockLocalView["body"][0]["value"]["result"]["k"]) != "cast"
            || TypeJson.Read(blockLocalView["body"][0]["value"]["result"]["type"])
                != TypeJson.Read(blockLocalView["ret"]))
            throw new InvalidOperationException("A value block concealed its physical result from the declared value slot");
        var referenceCall = localReceiver["body"][0]["value"];
        if (TypeJson.Read(referenceCall["recvType"]) != new TypeNode.Fqn("PlainOwner")
            || Str(referenceCall["recv"]["k"]) != "cast"
            || TypeJson.Read(referenceCall["recv"]["type"]) != new TypeNode.Fqn("PlainOwner"))
            throw new InvalidOperationException("A local non-generic declaring class lost its explicit reference receiver");
        var externalReceiver = Method("externalReceiver")["body"][0]["value"];
        var scopedClass = new TypeNode.Fqn("PlainOwner") { Assembly = "ClassProvider" };
        var interfaceReceiver = Method("namesakeInterfaceReceiver")["body"][0]["value"];
        if (TypeJson.Read(externalReceiver["recvType"]) != scopedClass
            || TypeJson.Read(externalReceiver["recv"]["type"]) != scopedClass
            || TypeJson.Read(interfaceReceiver["recvType"]) != new TypeNode.Tv("method", 0)
            || Str(interfaceReceiver["recv"]["k"]) != "local")
            throw new InvalidOperationException("Constrained dispatch classified the unscoped head instead of its MemberRef's selected TypeDef");
        var captures = closureCapture["body"][0]["expr"]["captures"];
        if (Str(captures[0]["k"]) != "cast"
            || TypeJson.Read(captures[0]["type"]) != new TypeNode.Tv("method", 0)
            || Str(closureCapture["body"][1]["expr"]["captures"][0]["k"]) != "local")
            throw new InvalidOperationException("Closure captures did not use the exact allocated constructor frame");
        var owningParameters = Enumerable.Range(0, 2).Select(_ => new BirParameter {
            Name = "<unused var>", Type = new TypeNode.Fqn("object"),
        }).ToArray();
        var unchanged = owningParameters.Select(parameter => parameter.DeepClone()).ToArray();
        var owningBody = new List<IBirStatement>();
        TypedPhysicalValueCoercion.AllocateNativeLocals(Array.Empty<BirGraphValue>(), owningParameters, owningBody);
        if (owningBody.Count != 0 || !owningParameters.Zip(unchanged).All(pair => pair.First.StructurallyEquals(pair.Second)))
            throw new InvalidOperationException("Owning unused anonymous parameters acquired addressable storage");
        Console.WriteLine("[physical value edges] self-test OK (local generic result, erased result, native carrier view)");
    }

    // Existing authored fixtures enter/leave the owning pass only inside tests.
    // No final DOM rewrite is retained as an alternative production algorithm.
    internal static void ApplyFixtureForSelfTest(IReadOnlyList<JsonNode> roots, Func<JsonObject> unitValue,
        ValueTypeOracle isValue, bool referenceBuild = false, Func<TypeNode.Fqn, bool> isReferenceOwner = null,
        Func<TypeNode.Fqn, bool> isExistentialOwner = null, Func<TypeNode.Fqn, bool> isNativeReference = null,
        Func<TypeNode.Fqn, TypeNode.Fqn, bool> referencedCarrier = null, ReferenceMetadataIndex references = null,
        IReadOnlyDictionary<string, string> localCarriers = null, Action<BirFileDeclaration> bind = null)
    {
        var owning = roots.Select(BirGraphDom.ReadBirFileDeclaration).ToArray();
        if (bind != null) foreach (var file in owning) bind(file);
        TypedPhysicalValueCoercion.ApplyAll(null, new PhysicalDelegateDeclarations(), localCarriers, owning, () => BirGraphDom.ReadBirExpression(unitValue()),
            isValue, referenceBuild, isReferenceOwner, isExistentialOwner, isNativeReference, referencedCarrier, references);
        for (var index = 0; index < roots.Count; index++)
        {
            var result = owning[index].ToDom();
            var fixture = roots[index].AsObject();
            fixture.Clear();
            foreach (var field in result) fixture[field.Key] = field.Value?.DeepClone();
        }
    }

    static (BirFileDeclaration Root, BirExpressionStatement Statement) NumericFixtureForSelfTest(
        IBirExpression expression, IReadOnlyDictionary<BirLocalBinding, TypeNode> locals)
    {
        var statement = new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(expression) };
        var root = new BirFileDeclaration { FileClass = "NumericValueEdges", Methods = new[] { new BirFunctionDeclaration {
            Name = "probe", Params = locals.Select(local => new BirParameter { Binding = local.Key, Type = local.Value }).ToArray(),
            Ret = new TypeNode.Fqn("void"), Body = new IBirStatement[] { statement },
        } } };
        return (root, statement);
    }

    static void NormalizeNumericForSelfTest(BirFileDeclaration root, bool referenceBuild) =>
        TypedPhysicalValueCoercion.ApplyAll(null, new PhysicalDelegateDeclarations(), null, new[] { root }, () => throw new InvalidOperationException("Unexpected Unit conversion"),
            _ => false, referenceBuild);

    static string Str(JsonNode node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    static void NumericOperandsSelfTest()
    {
        foreach (var referenceBuild in new[] { false, true })
        foreach (var (left, right, target) in new[] {
            ("long", "int", "System.Int64"), ("int", "double", "System.Double"),
            ("uint", "ulong", "System.UInt64"), ("short", "sbyte", "System.Int32"),
            ("char", "ushort", "System.Int32"), ("kotlin.Long", "kotlin.Int", "System.Int64"),
            ("uint", "int", "System.UInt32"), ("int", "uint", "System.Int32"),
        })
        {
            var leftBinding = new BirLocalBinding();
            var rightBinding = new BirLocalBinding();
            var locals = new Dictionary<BirLocalBinding, TypeNode> {
                [leftBinding] = new TypeNode.Fqn(left), [rightBinding] = new TypeNode.Fqn(right),
            };
            var operation = new BirBinaryOperation {
                Op = "+", Lhs = new BirLocal { Binding = leftBinding }, Rhs = new BirLocal { Binding = rightBinding },
            };
            var fixture = NumericFixtureForSelfTest(operation, locals);
            NormalizeNumericForSelfTest(fixture.Root, referenceBuild);
            var physicalResult = TypedPhysicalValueCoercion.ResultTypeOracle(new[] { fixture.Root });
            foreach (var side in new[] { operation.Lhs.Value, operation.Rhs.Value })
                if (BirTypeLowering.CanonicalExpressionResult(physicalResult((BirGraphValue)side, locals))
                    != new TypeNode.Fqn(target))
                    throw new InvalidOperationException($"Mixed arithmetic lost its physical width: {left}/{right}");
            var once = operation.DeepClone();
            NormalizeNumericForSelfTest(fixture.Root, referenceBuild);
            if (!once.StructurallyEquals((BirGraphValue)fixture.Statement.Expr.Value))
                throw new InvalidOperationException("Numeric operand coercion is not stable on its first result");
            foreach (var shift in new[] { "<<", ">>", ">>>" })
            {
                if (left != "long" || right != "int") continue;
                var shifted = new BirBinaryOperation {
                    Op = shift, Lhs = new BirLocal { Binding = leftBinding }, Rhs = new BirLocal { Binding = rightBinding },
                };
                var before = shifted.DeepClone();
                var shiftFixture = NumericFixtureForSelfTest(shifted, locals);
                NormalizeNumericForSelfTest(shiftFixture.Root, referenceBuild);
                if (!before.StructurallyEquals((BirGraphValue)shiftFixture.Statement.Expr.Value))
                    throw new InvalidOperationException("Numeric coercion rewrote a shift distance");
            }
        }
        foreach (var kind in new[] { "clrStatic", "clrInstance", "callStatic", "callInstance", "constrainedCall" })
        {
            var integer = new TypeNode.Fqn("System.Int32");
            var member = new BirMemberReference { ReturnType = new TypeNode.ByRef(integer) };
            IBirExpression call = kind switch {
                "clrStatic" => new BirNativeStatic { MemberRef = member },
                "clrInstance" => new BirNativeInstance { MemberRef = member },
                "callStatic" => new BirCallStatic { CalleeRet = integer },
                "callInstance" => new BirCallInstance { CalleeRet = integer },
                "constrainedCall" => new BirConstrainedCall { CalleeRet = integer },
                _ => throw new InvalidOperationException("Unaccounted numeric call fixture"),
            };
            var operation = new BirBinaryOperation { Op = "+", Lhs = OptionalField<IBirExpression>.Of(call),
                Rhs = new BirConstant { Type = new TypeNode.Fqn("System.Int64"), Value = new BirLiteral.IntegerLiteral(1) } };
            var fixture = NumericFixtureForSelfTest(operation, new Dictionary<BirLocalBinding, TypeNode>());
            NormalizeNumericForSelfTest(fixture.Root, referenceBuild: false);
            if (operation.Lhs.Value is not BirConvert { To.Value: TypeNode.Fqn { Name: "System.Int64" } } conversion
                || (kind is "clrStatic" or "clrInstance"
                    ? conversion.E.Value is not BirValueBlock { Result.Value: BirByRefLoad load }
                        || load.Elem.Value != integer || !ReferenceEquals(load.Ptr.Value, call)
                    : !ReferenceEquals(conversion.E.Value, call)))
                throw new InvalidOperationException($"Numeric coercion lost the exact copied result of {kind}");
        }
        Console.WriteLine("[numeric operands] self-test OK (widths, stack categories, signed ties, ref mode, shifts, call values)");
    }

}
