#nullable enable
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DotKt.Bir;

/// <summary>
/// Round-trip self-test of the shared TypeNode contract. Proves Read(Write(node)) == node for every
/// variant and that both directions agree with the C# fixtures and schema property coverage. Called by
/// a throwaway harness during verification; NOT a Main (the shared file must not own an entry point).
/// </summary>
public static class TypeNodeSelfTest
{
    public static void Run()
    {
        // Canonical C# fixtures (required fields first, optional fields last). Kotlin tests independently
        // cover its semantic vocabulary; both encoders must cover their schema-owned properties.
        var cases = new (TypeNode node, string json)[]
        {
            (new TypeNode.Fqn("kotlin.Int"),
                "{\"t\":\"fqn\",\"name\":\"kotlin.Int\"}"),
            (new TypeNode.Tv("method", 3) { DefinitelyNotNull = true },
                """{"t":"tv","scope":"method","i":3,"definitelyNotNull":true}"""),
            (new TypeNode.Fqn("example.Imported") { KotlinAssembly = "Library" },
                """{"t":"fqn","name":"example.Imported","kotlinAssembly":"Library"}"""),
            (new TypeNode.Fqn("example.ProducerOwned") { ProducerRelative = true },
                """{"t":"fqn","name":"example.ProducerOwned","producerRelative":true}"""),
            (new TypeNode.Fqn("System.String") { LocalDefinition = true },
                """{"t":"fqn","name":"System.String","localDefinition":true}"""),
            (new TypeNode.Fqn("example.Outer.Nested") {
                    Classifier = new TypeNode.SourceClassifier("example", ["Outer"], "Nested") },
                "{\"t\":\"fqn\",\"name\":\"example.Outer.Nested\",\"classifier\":{\"packageName\":\"example\",\"ownerPath\":[\"Outer\"],\"name\":\"Nested\"}}"),
            (new TypeNode.Fqn("kotlin.collections.List", new TypeNode[] { new TypeNode.Fqn("kotlin.Int") }),
                "{\"t\":\"fqn\",\"name\":\"kotlin.collections.List\",\"args\":[{\"t\":\"fqn\",\"name\":\"kotlin.Int\"}]}"),
            (new TypeNode.Fqn("Bounded", new TypeNode[] { new TypeNode.Star() }),
                "{\"t\":\"fqn\",\"name\":\"Bounded\",\"args\":[{\"t\":\"star\"}]}"),
            (new TypeNode.Fqn("Producer", new TypeNode[] {
                    new TypeNode.Projection("out", new TypeNode.Fqn("kotlin.String")) }),
                "{\"t\":\"fqn\",\"name\":\"Producer\",\"args\":[{\"t\":\"projection\",\"variance\":\"out\",\"of\":{\"t\":\"fqn\",\"name\":\"kotlin.String\"}}]}"),
            (new TypeNode.Fn(false, new TypeNode.Fqn("kotlin.String"), new TypeNode[] { new TypeNode.Fqn("kotlin.Int") }),
                "{\"t\":\"fn\",\"suspend\":false,\"ret\":{\"t\":\"fqn\",\"name\":\"kotlin.String\"},\"params\":[{\"t\":\"fqn\",\"name\":\"kotlin.Int\"}]}"),
            (new TypeNode.Fn(false, new TypeNode.Star(), []) { Reflective = true },
                """{"t":"fn","suspend":false,"ret":{"t":"star"},"params":[],"reflective":true}"""),
            // suspend Foo<T>.()->T?
            (new TypeNode.Fn(true,
                    new TypeNode.Nullable(new TypeNode.Tv("type", 0)),
                    System.Array.Empty<TypeNode>(),
                    new TypeNode.Fqn("Foo", new TypeNode[] { new TypeNode.Tv("type", 0) })),
                "{\"t\":\"fn\",\"suspend\":true,\"ret\":{\"t\":\"nullable\",\"of\":{\"t\":\"tv\",\"scope\":\"type\",\"i\":0}},\"params\":[],\"recv\":{\"t\":\"fqn\",\"name\":\"Foo\",\"args\":[{\"t\":\"tv\",\"scope\":\"type\",\"i\":0}]}}"),
            // array + byref (cover the remaining variants)
            (new TypeNode.Array(new TypeNode.ByRef(new TypeNode.Fqn("kotlin.Long"))),
                "{\"t\":\"array\",\"elem\":{\"t\":\"byRef\",\"of\":{\"t\":\"fqn\",\"name\":\"kotlin.Long\"}}}"),
        };

        // CIR-ONLY signature carriers (#370). kotc never emits these, so they are deliberately NOT part of the
        // cross-language fixture above: only bir2cir authors them and only ilemit reads them.
        var cirOnly = new (TypeNode node, string json)[]
        {
            (new TypeNode.Fqn("Example.E") { Assembly = "Lib" },
                """{"t":"fqn","name":"Example.E","assembly":"Lib"}"""),
            (new TypeNode.FnPtr(0, 0, 1, new TypeNode.Tv("method", 0), [new TypeNode.Tv("type", 0)]),
                """{"t":"fnPtr","cc":0,"genericArity":0,"requiredParams":1,"ret":{"t":"tv","scope":"method","i":0},"params":[{"t":"tv","scope":"type","i":0}]}"""),
            (new TypeNode.Ptr(new TypeNode.Fqn("System.Int32")),
                "{\"t\":\"ptr\",\"of\":{\"t\":\"fqn\",\"name\":\"System.Int32\"}}"),
            // int[,] — a DIFFERENT member signature from int[]; rank is absent for an SZ array.
            (TypeNode.Array.General(new TypeNode.Fqn("System.Int32"), 2),
                "{\"t\":\"array\",\"elem\":{\"t\":\"fqn\",\"name\":\"System.Int32\"},\"rank\":2}"),
            (TypeNode.Array.General(new TypeNode.Fqn("System.Int32"), 2) with { Sizes = [4], LowerBounds = [-1, 0] },
                """{"t":"array","elem":{"t":"fqn","name":"System.Int32"},"rank":2,"sizes":[4],"lowerBounds":[-1,0]}"""),
            // int[*] — the single-dimensional NON-vector. ECMA keeps it distinct from int[], and a stated
            // rank of 1 is the only thing that says so.
            (TypeNode.Array.General(new TypeNode.Fqn("System.Int32"), 1),
                "{\"t\":\"array\",\"elem\":{\"t\":\"fqn\",\"name\":\"System.Int32\"},\"rank\":1}"),
            // `in DateTime` = modreq(InAttribute) ref DateTime — the modifier sits at the position it modifies.
            (new TypeNode.Mod(true, new TypeNode.Fqn("System.Runtime.InteropServices.InAttribute"),
                    new TypeNode.ByRef(new TypeNode.Fqn("System.DateTime"))),
                "{\"t\":\"mod\",\"req\":true,\"m\":{\"t\":\"fqn\",\"name\":\"System.Runtime.InteropServices.InAttribute\"},\"of\":{\"t\":\"byRef\",\"of\":{\"t\":\"fqn\",\"name\":\"System.DateTime\"}}}"),
            (new TypeNode.Mod(false, new TypeNode.Fqn("System.Runtime.CompilerServices.IsConst"),
                    new TypeNode.Fqn("System.Int32")),
                "{\"t\":\"mod\",\"req\":false,\"m\":{\"t\":\"fqn\",\"name\":\"System.Runtime.CompilerServices.IsConst\"},\"of\":{\"t\":\"fqn\",\"name\":\"System.Int32\"}}"),
            (new TypeNode.Oblivious(new TypeNode.Fqn("System.String")),
                """{"t":"oblivious","of":{"t":"fqn","name":"System.String"}}"""),
            (new TypeNode.Fn(true,
                    new TypeNode.Oblivious(new TypeNode.Fqn("R") {
                        Classifier = new TypeNode.SourceClassifier("", [], "R") }),
                    [new TypeNode.Projection("in", new TypeNode.Star())],
                    new TypeNode.Nullable(new TypeNode.Tv("method", 1)), "System.Func",
                    [TypeNode.Array.General(new TypeNode.Ptr(new TypeNode.Fqn("C")), TypeNode.MaxArrayRank)]),
                """{"t":"fn","suspend":true,"ret":{"t":"oblivious","of":{"t":"fqn","name":"R","classifier":{"packageName":"","ownerPath":[],"name":"R"}}},"params":[{"t":"projection","variance":"in","of":{"t":"star"}}],"recv":{"t":"nullable","of":{"t":"tv","scope":"method","i":1}},"clr":"System.Func","ctx":[{"t":"array","elem":{"t":"ptr","of":{"t":"fqn","name":"C"}},"rank":32}]}"""),
        };

        int n = 0;
        var all = new List<(TypeNode node, string json)>(cases);
        all.AddRange(cirOnly);
        foreach (var (node, json) in all)
        {
            // Write must equal the canonical fixture string byte-for-byte.
            string got = TypeNode.ToJson(node);
            if (got != json)
                throw new Exception($"[C# TypeNode] Write mismatch:\n  expected {json}\n  got      {got}");
            // Read(fixture) must reconstruct the node.
            var parsed = TypeNode.Parse(json);
            if (parsed != node || TypeNode.ToJson(parsed) != json)
                throw new Exception($"[C# TypeNode] Read mismatch for {json}: got {parsed}");
            // Read(Write(node)) == node (the core round-trip property).
            if (TypeNode.Parse(TypeNode.ToJson(node)) != node)
                throw new Exception($"[C# TypeNode] round-trip mismatch for {json}");
            CheckReaders(TypeNode.Write(node), node);
            CheckReaders(JsonNode.Parse(json), node);
            n++;
        }
        CheckSchemaProperties(all.Select(sample => TypeNode.Write(sample.node)));
        CheckSchemaProperties(all.Select(sample => JsonNode.Parse(TypeNode.ToJson(sample.node))!));

        // Required enum values must satisfy the current schema when encoded.
        foreach (TypeNode malformed in new TypeNode[] {
            new TypeNode.Projection(null!, new TypeNode.Star()), new TypeNode.Tv(null!, 0),
        })
        {
            try { TypeNode.ToJson(malformed); }
            catch (ArgumentException) { continue; }
            throw new Exception("[C# TypeNode] writer emitted a null required enum");
        }

        // Object order is not part of type identity, including nested values and classifier metadata.
        var reordered = TypeNode.Parse("""
            {"args":[{"i":2,"scope":"method","t":"tv"}],
             "classifier":{"name":"Inner","ownerPath":["Outer"],"packageName":"demo"},
             "name":"demo.Outer.Inner","t":"fqn"}
            """);
        var ordered = new TypeNode.Fqn("demo.Outer.Inner", [new TypeNode.Tv("method", 2)]) {
            Classifier = new TypeNode.SourceClassifier("demo", ["Outer"], "Inner") };
        if (TypeNode.ToJson(reordered) != TypeNode.ToJson(ordered))
            throw new Exception("[C# TypeNode] streaming read depends on object property order");
        var escaped = new TypeNode.Fqn("Q\"\\\n\r\t\b\f\u0001κ😀");
        if (TypeNode.ToJson(escaped) != TypeNode.Write(escaped).ToJsonString()
            || TypeNode.Parse(TypeNode.ToJson(escaped)) != escaped)
            throw new Exception("[C# TypeNode] streaming string escaping mismatch");

        // A vector and a rank-1 general array are DIFFERENT types, and the document distinguishes them by
        // whether a rank is stated at all — so neither may be read as the other.
        if (TypeNode.Parse("{\"t\":\"array\",\"elem\":{\"t\":\"fqn\",\"name\":\"System.Int32\"},\"rank\":1}")
            == TypeNode.Parse("{\"t\":\"array\",\"elem\":{\"t\":\"fqn\",\"name\":\"System.Int32\"}}"))
            throw new Exception("[C# TypeNode] `T[*]` and `T[]` must not compare equal");
        try
        {
            TypeNode.Parse("{\"t\":\"array\",\"elem\":{\"t\":\"fqn\",\"name\":\"System.Int32\"},\"rank\":0}");
            throw new Exception("[C# TypeNode] expected a FormatException for array rank 0");
        }
        catch (FormatException) { /* expected */ }
        try
        {
            TypeNode.Parse("{\"t\":\"array\",\"elem\":{\"t\":\"fqn\",\"name\":\"System.Int32\"},\"rank\":99999}");
            throw new Exception("[C# TypeNode] expected a FormatException for an array rank beyond the CLR limit");
        }
        catch (FormatException) { /* expected */ }
        CheckNodeReading();
        // An SZ array must NOT acquire a rank key on the way out, or every existing array node changes bytes.
        if (TypeNode.ToJson(new TypeNode.Array(new TypeNode.Fqn("System.Int32")))
            != "{\"t\":\"array\",\"elem\":{\"t\":\"fqn\",\"name\":\"System.Int32\"}}")
            throw new Exception("[C# TypeNode] SZ array must serialize without a rank key");

        // Carrier round-trip (bir-json/1: UTF8 <-> JSON).
        var body = TypeNode.Write(cases[1].node);
        byte[] enc = BirCarrier.EncodeBody(BirCarrier.JsonV1, body);
        var dec = BirCarrier.DecodeBody(BirCarrier.JsonV1, enc);
        if (TypeNode.Read(JsonDocument.Parse(dec.ToJsonString()).RootElement) != cases[1].node)
            throw new Exception("[C# TypeNode] carrier round-trip mismatch");

        Console.WriteLine($"[C# TypeNode] self-test OK ({n} fixture cases incl. {cirOnly.Length} CIR-only + carrier)");
    }

    private static void CheckSchemaProperties(IEnumerable<JsonNode> samples)
    {
        var seen = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void Remember(string tag, JsonObject obj)
        {
            if (!seen.TryGetValue(tag, out var names)) seen[tag] = names = new(StringComparer.Ordinal);
            names.UnionWith(obj.Select(pair => pair.Key));
        }
        void Walk(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                if (obj["t"] is JsonValue tag) Remember(tag.GetValue<string>(), obj);
                if (obj["classifier"] is JsonObject classifier) Remember("SourceClassifier", classifier);
                foreach (var pair in obj) Walk(pair.Value);
            }
            else if (node is JsonArray array) foreach (var child in array) Walk(child);
        }
        foreach (var sample in samples) Walk(sample);
        foreach (var (tag, expected) in TypeNodeWireContract.Properties)
            if (!seen.TryGetValue(tag, out var actual) || !actual.SetEquals(expected))
                throw new Exception($"[C# TypeNode] encoded schema properties are not covered for {tag}");
    }

    private static void CheckReaders(JsonNode? node, TypeNode? expected = null)
    {
        string json = node?.ToJsonString() ?? "null";
        var elementRead = TypeNode.Parse(json);
        var nodeRead = TypeNode.Read(node);
        // Fqn equality deliberately excludes classifier metadata; compare its serialized form too,
        // including classifiers nested inside arguments, wrappers and function slots.
        if (elementRead != nodeRead || TypeNode.ToJson(elementRead) != TypeNode.ToJson(nodeRead)
            || expected is not null && (nodeRead != expected || TypeNode.ToJson(nodeRead) != TypeNode.ToJson(expected)))
            throw new Exception($"[C# TypeNode] JsonNode/JsonElement mismatch for {json}");
    }

    private static void CheckNodeReading()
    {
        foreach (string json in new[] {
            """{"t":"fqn","name":"G","args":[],"classifier":{"packageName":"p","ownerPath":["Outer","Inner"],"name":"G"}}""",
            """{"t":"fn","suspend":false,"ret":{"t":"star"},"params":[],"clr":null,"ctx":[]}""",
        }) CheckReaders(JsonNode.Parse(json));

        // JsonValue<T> keeps T, whereas parsed JsonValues use JsonElement. JSON's int32 contract
        // depends on the serialized number, not whether its in-memory CLR type happens to be int.
        foreach (JsonNode? number in new JsonNode?[] {
            JsonValue.Create((byte)2), JsonValue.Create((short)2), JsonValue.Create(2L),
            JsonValue.Create(2U), JsonValue.Create(2UL), JsonValue.Create(2f), JsonValue.Create(2d),
            JsonValue.Create(2m), JsonValue.Create(JsonDocument.Parse("2").RootElement.Clone()),
        })
        {
            CheckReaders(new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = number?.DeepClone() });
            CheckReaders(new JsonObject { ["t"] = "array", ["elem"] = TypeNode.Write(new TypeNode.Star()),
                ["rank"] = number?.DeepClone() });
        }
        CheckReaders(new JsonObject { ["t"] = "fqn", ["name"] = JsonValue.Create('T') });
        foreach (string name in new[] { "\uD800", "\uDC00", "a\uD800b", "\uD83D\uDE00" })
            CheckReaders(new JsonObject { ["t"] = "fqn", ["name"] = name });

        // Customized values retain their serializer's contract, not just their underlying CLR value.
        var numberOptions = new JsonSerializerOptions {
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.WriteAsString,
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
        };
        var numberTypeInfo = (System.Text.Json.Serialization.Metadata.JsonTypeInfo<int>)numberOptions.GetTypeInfo(typeof(int));
        var stringRank = new JsonObject { ["t"] = "array", ["elem"] = TypeNode.Write(new TypeNode.Star()),
            ["rank"] = JsonValue.Create(2, numberTypeInfo) };
        Refuse(() => TypeNode.Parse(stringRank.ToJsonString()));
        Refuse(() => TypeNode.Read(stringRank));
        CheckReaders(JsonValue.Create<object>(new { t = "star" }));
        CheckReaders(new JsonObject { ["t"] = "nullable", ["of"] = JsonValue.Create<object>(new { t = "star" }) });
        CheckReaders(new JsonObject { ["t"] = "fqn", ["name"] = "G",
            ["args"] = JsonValue.Create<object>(new[] { new { t = "star" } }),
            ["classifier"] = JsonValue.Create<object>(new { packageName = "p", ownerPath = new[] { "O" }, name = "G" }) });
        var classifierOwners = TypeNode.Write(new TypeNode.Fqn("G") {
            Classifier = new TypeNode.SourceClassifier("p", [], "G") });
        classifierOwners["classifier"]!["ownerPath"] = JsonValue.Create<object>(new[] { "O" });
        CheckReaders(classifierOwners);

        var insensitiveOptions = new JsonNodeOptions { PropertyNameCaseInsensitive = true };
        CheckReaders(new JsonObject(insensitiveOptions) { ["t"] = "array",
            ["elem"] = TypeNode.Write(new TypeNode.Star()), ["RANK"] = 2 });
        CheckReaders(new JsonObject(insensitiveOptions) { ["t"] = "fqn", ["name"] = "G", ["ARGS"] = 1 });
        var wrongCase = new JsonObject(insensitiveOptions) { ["t"] = "fqn", ["Name"] = "G" };
        Refuse(() => TypeNode.Parse(wrongCase.ToJsonString()));
        Refuse(() => TypeNode.Read(wrongCase));

        foreach (bool parsed in new[] { false, true })
        {
            var original = new TypeNode.Fqn("Before", [new TypeNode.Tv("method", 0)]) {
                Classifier = new TypeNode.SourceClassifier("p", ["Outer"], "Before") };
            var mutable = parsed ? JsonNode.Parse(TypeNode.ToJson(original)) ?? throw new Exception("null type")
                : TypeNode.Write(original);
            var before = TypeNode.Read(mutable);
            mutable["name"] = "After";
            mutable["args"]![0]!["i"] = 3L;
            mutable["classifier"]!["name"] = "After";
            mutable["classifier"]!["ownerPath"]![0] = "Changed";
            CheckReaders(mutable, new TypeNode.Fqn("After", [new TypeNode.Tv("method", 3)]) {
                Classifier = new TypeNode.SourceClassifier("p", ["Changed"], "After") });
            if (TypeNode.ToJson(before) != TypeNode.ToJson(original))
                throw new Exception("[C# TypeNode] mutation changed an already-decoded type");
        }

        // Current structured vocabulary only: absent required properties, wrong JSON kinds, invalid
        // projection variance and unrepresentable ranks. Do not freeze rejection of legacy formats.
        var invalid = new List<JsonNode?>();
        foreach (TypeNode sample in new TypeNode[] {
            new TypeNode.Fqn("T"), new TypeNode.Tv("type", 0), new TypeNode.Star(),
            new TypeNode.Projection("out", new TypeNode.Star()),
            new TypeNode.Fn(false, new TypeNode.Star(), []), new TypeNode.Nullable(new TypeNode.Star()),
            new TypeNode.Oblivious(new TypeNode.Star()), new TypeNode.Array(new TypeNode.Star()),
            new TypeNode.ByRef(new TypeNode.Star()), new TypeNode.Ptr(new TypeNode.Star()),
            new TypeNode.Mod(true, new TypeNode.Star(), new TypeNode.Star()),
        })
        {
            var written = (JsonObject)TypeNode.Write(sample);
            foreach (var property in written)
            {
                var missing = (JsonObject)written.DeepClone();
                missing.Remove(property.Key);
                invalid.Add(missing);
                var wrongKind = (JsonObject)written.DeepClone();
                wrongKind[property.Key] = new JsonObject();
                invalid.Add(wrongKind);
                var nullValue = (JsonObject)written.DeepClone();
                nullValue[property.Key] = null;
                invalid.Add(nullValue);
            }
        }
        foreach (string json in new[] {
            """{"t":"projection","variance":"invalid","of":{"t":"star"}}""",
            """{"t":"fqn","name":"T","args":null}""",
            """{"t":"fqn","name":"T","args":[null]}""",
            """{"t":"fqn","name":"T","classifier":{}}""",
            """{"t":"fqn","name":"T","classifier":{"packageName":"p","ownerPath":[1],"name":"T"}}""",
            """{"t":"fn","suspend":false,"ret":{"t":"star"},"params":[],"recv":null}""",
            """{"t":"fn","suspend":false,"ret":{"t":"star"},"params":[],"ctx":null}""",
            """{"t":"fn","suspend":false,"ret":{"t":"star"},"params":[],"clr":1}""",
        }) invalid.Add(JsonNode.Parse(json));
        foreach (JsonNode? number in new JsonNode?[] {
            null, JsonValue.Create(0), JsonValue.Create(-1), JsonValue.Create(TypeNode.MaxArrayRank + 1),
            JsonValue.Create(long.MaxValue), JsonValue.Create(1.5), JsonValue.Create(2.0m), JsonValue.Create("2"),
        }) invalid.Add(new JsonObject { ["t"] = "array", ["elem"] = TypeNode.Write(new TypeNode.Star()), ["rank"] = number });
        foreach (var node in invalid)
        {
            Refuse(() => TypeNode.Parse(node?.ToJsonString() ?? "null"));
            Refuse(() => TypeNode.Read(node));
            Refuse(() => TypeNode.Read(JsonNode.Parse(node?.ToJsonString() ?? "null")));
        }
    }

    private static void Refuse(Action read)
    {
        try { read(); }
        catch (Exception e) when (e is FormatException or KeyNotFoundException or InvalidOperationException) { return; }
        throw new Exception("[C# TypeNode] accepted malformed current type");
    }
}
