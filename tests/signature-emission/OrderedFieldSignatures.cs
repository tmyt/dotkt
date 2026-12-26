using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;

// Independent PE producer: neither C# nor persisted reflection expresses this pair of FieldDef signatures.
internal static class OrderedFieldSignatures
{
    const string AssemblyName = "OrderedFieldRows";
    const string Owner = "OrderedFieldStorage";

    static JsonObject Method(string name, JsonNode returns, JsonArray parameters, JsonObject statement) =>
        new() { ["name"] = name, ["static"] = true, ["vis"] = "public", ["override"] = false, ["virtual"] = false,
            ["ret"] = returns, ["params"] = parameters, ["body"] = new JsonArray(statement) };

    internal static void Add(JsonArray calls, string producer)
    {
        var metadata = new MetadataBuilder();
        var name = new Func<string, StringHandle>(metadata.GetOrAddString);
        metadata.AddModule(0, name(AssemblyName + ".dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.AddAssembly(name(AssemblyName), new Version(1, 0, 0, 0), default, default, 0, AssemblyHashAlgorithm.None);
        var runtime = metadata.AddAssemblyReference(name("System.Runtime"), new Version(10, 0, 0, 0),
            default, metadata.GetOrAddBlob(Convert.FromHexString("B03F5F7F11D50A3A")), 0, default);
        var obj = metadata.AddTypeReference(runtime, name("System"), name("Object"));
        var noMethods = MetadataTokens.MethodDefinitionHandle(1);
        var firstField = MetadataTokens.FieldDefinitionHandle(1);
        metadata.AddTypeDefinition(0, default, name("<Module>"), default, firstField, noMethods);
        var first = metadata.AddTypeDefinition(TypeAttributes.Public, default, name("First"), obj, firstField, noMethods);
        var second = metadata.AddTypeDefinition(TypeAttributes.Public, default, name("Second"), obj, firstField, noMethods);
        metadata.AddTypeDefinition(TypeAttributes.Public, default, name(Owner), obj, firstField, noMethods);

        for (var i = 0; i != 5; i++)
        {
            var matrix = i >= 2;
            var field = matrix ? "Matrix" : "Selected";
            var reverse = i == 1;
            int[] sizes = i == 4 ? [2] : [];
            int[] bounds = i is 2 or 4 ? [0, 0] : [];
            var blob = new BlobBuilder();
            var type = new BlobEncoder(blob).FieldSignature();
            var modifiers = type.CustomModifiers();
            if (!reverse) modifiers.AddModifier(first, isOptional: false).AddModifier(second, isOptional: true);
            else modifiers.AddModifier(second, isOptional: true).AddModifier(first, isOptional: false);
            if (matrix) type.Array(element => element.Int32(), shape => shape.Shape(2, [.. sizes], [.. bounds]));
            else type.Int32();
            metadata.AddFieldDefinition(FieldAttributes.Public | FieldAttributes.Static, name(field), metadata.GetOrAddBlob(blob));
            JsonObject Nominal(string value, string? scope = null) =>
                scope == null ? new() { ["t"] = "fqn", ["name"] = value }
                    : new() { ["t"] = "fqn", ["name"] = value, ["assembly"] = scope };
            JsonObject Modifier(bool required, string marker, JsonNode inner) =>
                new() { ["t"] = "mod", ["req"] = required, ["m"] = Nominal(marker, AssemblyName), ["of"] = inner };
            var valueType = matrix ? new JsonObject { ["t"] = "array", ["elem"] = Nominal("System.Int32"), ["rank"] = 2 }
                : Nominal("System.Int32");
            var exact = valueType.DeepClone();
            if (matrix)
            {
                exact["sizes"] = new JsonArray(sizes.Select(size => (JsonNode?)JsonValue.Create(size)).ToArray());
                exact["lowerBounds"] = new JsonArray(bounds.Select(bound => (JsonNode?)JsonValue.Create(bound)).ToArray());
            }
            var signature = !reverse ? Modifier(true, "First", Modifier(false, "Second", exact))
                : Modifier(false, "Second", Modifier(true, "First", exact));
            var read = new JsonObject { ["k"] = "staticField", ["ownerType"] = Nominal(Owner, AssemblyName), ["name"] = field,
                ["fieldRef"] = new JsonObject { ["kind"] = "field", ["assembly"] = AssemblyName,
                    ["declaringType"] = Nominal(Owner), ["name"] = field, ["genericArity"] = 0, ["returnType"] = signature } };
            var write = read.DeepClone();
            write["k"] = "staticFieldSet";
            write["value"] = new JsonObject { ["k"] = "local", ["operand"] = new JsonObject { ["kind"] = "argument", ["index"] = 0 } };
            calls.Add(Method("WriteField" + i, Nominal("void"),
                new JsonArray(new JsonObject { ["name"] = "value", ["type"] = valueType.DeepClone() }),
                new JsonObject { ["k"] = "exprStmt", ["expr"] = write }));
            calls.Add(Method("ReadField" + i, valueType, new JsonArray(), new JsonObject { ["k"] = "return", ["value"] = read }));
        }
        var image = new BlobBuilder();
        new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
            new MetadataRootBuilder(metadata), new BlobBuilder()).Serialize(image);
        using var file = File.Create(producer);
        image.WriteContentTo(file);
    }

    internal static void Verify(Type consumer)
    {
        var producer = Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(consumer.Assembly.Location)!, AssemblyName + ".dll"));
        object[] values = [7, 31, new int[2, 3], new int[3, 2], new int[2, 2]];
        for (var i = 0; i < values.Length; i++)
            consumer.GetMethod("WriteField" + i)!.Invoke(null, [values[i]]);
        var fields = producer.GetType(Owner)!.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .OrderBy(field => field.MetadataToken).Select(field => field.GetValue(null)).ToArray();
        if (!fields.SequenceEqual(values) || values.Where((value, i) =>
                !Equals(consumer.GetMethod("ReadField" + i)!.Invoke(null, null), value)).Any())
            throw new Exception("The selected FieldDefs did not keep their separate signatures");
    }
}
