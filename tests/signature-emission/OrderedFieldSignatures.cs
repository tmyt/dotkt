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
    const string Field = "Selected";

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

        for (var i = 0; i != 2; i++)
        {
            var blob = new BlobBuilder();
            var type = new BlobEncoder(blob).FieldSignature();
            var modifiers = type.CustomModifiers();
            if (i == 0) modifiers.AddModifier(first, isOptional: false).AddModifier(second, isOptional: true);
            else modifiers.AddModifier(second, isOptional: true).AddModifier(first, isOptional: false);
            type.Int32();
            metadata.AddFieldDefinition(FieldAttributes.Public | FieldAttributes.Static, name(Field), metadata.GetOrAddBlob(blob));
            JsonObject Nominal(string value, string? scope = null) =>
                scope == null ? new() { ["t"] = "fqn", ["name"] = value }
                    : new() { ["t"] = "fqn", ["name"] = value, ["assembly"] = scope };
            JsonObject Modifier(bool required, string marker, JsonNode inner) =>
                new() { ["t"] = "mod", ["req"] = required, ["m"] = Nominal(marker, AssemblyName), ["of"] = inner };
            var integer = Nominal("System.Int32");
            var signature = i == 0 ? Modifier(true, "First", Modifier(false, "Second", integer.DeepClone()))
                : Modifier(false, "Second", Modifier(true, "First", integer.DeepClone()));
            var read = new JsonObject { ["k"] = "staticField", ["ownerType"] = Nominal(Owner, AssemblyName), ["name"] = Field,
                ["fieldRef"] = new JsonObject { ["kind"] = "field", ["assembly"] = AssemblyName,
                    ["declaringType"] = Nominal(Owner), ["name"] = Field, ["genericArity"] = 0, ["returnType"] = signature } };
            var write = read.DeepClone();
            write["k"] = "staticFieldSet";
            write["value"] = new JsonObject { ["k"] = "local", ["name"] = "value" };
            calls.Add(Method("WriteField" + i, Nominal("void"),
                new JsonArray(new JsonObject { ["name"] = "value", ["type"] = integer.DeepClone() }),
                new JsonObject { ["k"] = "exprStmt", ["expr"] = write }));
            calls.Add(Method("ReadField" + i, integer, new JsonArray(), new JsonObject { ["k"] = "return", ["value"] = read }));
        }
        var image = new BlobBuilder();
        new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll),
            new MetadataRootBuilder(metadata), new BlobBuilder()).Serialize(image);
        using var file = File.Create(producer);
        image.WriteContentTo(file);
    }

    internal static void Verify(Type consumer)
    {
        Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(consumer.Assembly.Location)!, AssemblyName + ".dll"));
        consumer.GetMethod("WriteField0")!.Invoke(null, [7]);
        consumer.GetMethod("WriteField1")!.Invoke(null, [31]);
        if (!Equals(consumer.GetMethod("ReadField0")!.Invoke(null, null), 7)
            || !Equals(consumer.GetMethod("ReadField1")!.Invoke(null, null), 31))
            throw new Exception("The two selected FieldDefs did not keep their separate signatures");
    }
}
