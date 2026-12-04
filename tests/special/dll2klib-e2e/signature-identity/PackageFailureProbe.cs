using System.Collections;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

internal static class PackageFailureProbe
{
    public static void Run(Assembly tool)
    {
        var root = Path.Combine(Path.GetTempPath(), "dotkt-package-failures-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "CurrentPayloadFailures.dll");
            Build(tool, path);
            var response = Path.Combine(root, "references.rsp");
            File.WriteAllLines(response, [path]);
            var main = tool.GetType("Program", true)!.GetMethod("Main", BindingFlags.Static | BindingFlags.Public)!;
            string Error(int jobs)
            {
                var output = Path.Combine(root, "out" + jobs);
                var previous = Console.Error;
                using var error = new StringWriter();
                Console.SetError(error);
                try
                {
                    var result = (Task<int>)main.Invoke(null,
                        [new[] { "--out", output, "--jobs", jobs.ToString(), "@" + response }])!;
                    if (result.GetAwaiter().GetResult() == 0) throw new Exception("invalid accessor metadata was accepted");
                    if (Directory.GetFiles(output, "*.klib").Length != 0)
                        throw new Exception("failed package scan published a KLIB");
                    return error.ToString();
                }
                finally { Console.SetError(previous); }
            }
            var serial = Error(1);
            var parallel = Error(4);
            if (serial != parallel || !serial.Contains("property accessor association has duplicate getters"))
                throw new Exception("serial/parallel package failure selection differs: " + serial + parallel);
            Console.WriteLine("Package failures retain sorted selection and do not publish outputs: PASS");
            VerifyInterfacePropertyProjection(tool, root, main);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void Build(Assembly tool, string path)
    {
        var (assembly, module, constructor) = Fixture("CurrentPayloadFailures");
        var version = Codec(tool);
        // Both records are valid at metadata admission. Their deliberately
        // invalid grouping fails in separate package workers. Insert B first
        // to check the reported failure is selected by package order.
        foreach (var name in new[] { "B", "A" })
        {
            var type = module.DefineType(name + ".Bad", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
            foreach (var spelling in name == "A" ? new[] { "Read", "AlsoRead" } : new[] { "Read" })
            {
                var method = type.DefineMethod(spelling, MethodAttributes.Public | MethodAttributes.Static, typeof(int), Type.EmptyTypes);
                method.SetCustomAttribute(Accessor(constructor, version,
                    new JsonObject { ["name"] = "value", ["kind"] = "get", ["association"] = "p0" }));
                var il = method.GetILGenerator();
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);
            }
            type.CreateType();
        }
        assembly.Save(path);
    }

    private static void VerifyInterfacePropertyProjection(Assembly tool, string root, MethodInfo main)
    {
        var (assembly, module, constructor) = Fixture("PropertyDeltaProjection");
        var version = Codec(tool);
        var contract = module.DefineType("Fixture.IView", TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        var slot = contract.DefineMethod("get_Value", MethodAttributes.Public | MethodAttributes.Virtual |
            MethodAttributes.Abstract | MethodAttributes.NewSlot | MethodAttributes.SpecialName, typeof(int), Type.EmptyTypes);
        contract.DefineProperty("Value", PropertyAttributes.None, typeof(int), Type.EmptyTypes).SetGetMethod(slot);
        contract.CreateType();
        foreach (var name in new[] { "NativeOnly", "NameOnly", "Selected" })
        {
            var owner = module.DefineType("Fixture." + name, TypeAttributes.Public | TypeAttributes.Sealed);
            owner.AddInterfaceImplementation(contract);
            var getter = owner.DefineMethod("Read", MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.Final |
                MethodAttributes.NewSlot | MethodAttributes.SpecialName, typeof(int), Type.EmptyTypes);
            var il = getter.GetILGenerator();
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);
            owner.DefineProperty("Physical", PropertyAttributes.None, typeof(int), Type.EmptyTypes).SetGetMethod(getter);
            owner.DefineMethodOverride(getter, slot);
            if (name != "NativeOnly")
            {
                var delta = new JsonObject { ["name"] = "local" };
                if (name == "Selected") delta["association"] = "selected";
                getter.SetCustomAttribute(Accessor(constructor, version, delta));
            }
            owner.CreateType();
        }
        var dll = Path.Combine(root, "PropertyDeltaProjection.dll");
        assembly.Save(dll);
        var output = Path.Combine(root, "property-projection");
        var response = Path.Combine(root, "properties.rsp");
        File.WriteAllLines(response, [dll]);
        var result = (Task<int>)main.Invoke(null, [new[] { "--out", output, "@" + response }])!;
        if (result.GetAwaiter().GetResult() != 0) throw new Exception("interface property fixture failed projection");
        using var library = ZipFile.OpenRead(Path.Combine(output, "PropertyDeltaProjection.klib"));
        using var bytes = library.GetEntry("default/linkdata/package_Fixture/0_Fixture.knm")!.Open();
        var parser = tool.GetType("DotKt.Klib.Metadata.PackageFragment", true)!.GetProperty("Parser")!.GetValue(null)!;
        var fragment = parser.GetType().GetMethod("ParseFrom", [typeof(Stream)])!.Invoke(parser, [bytes])!;
        static object Get(object value, string field) => value.GetType().GetProperty(field)!.GetValue(value)!;
        static object[] Items(object value, string field) => ((IEnumerable)Get(value, field)).Cast<object>().ToArray();
        var names = Items(Get(fragment, "Strings"), "String").Cast<string>().ToArray();
        var qualified = Items(Get(fragment, "QualifiedNames"), "QualifiedName");
        var classes = Items(fragment, "Class").ToDictionary(c => names[(int)Get(qualified[(int)Get(c, "FqName")], "ShortName")]);
        string[] Properties(string name) => Items(classes[name], "Property").Select(p => names[(int)Get(p, "Name")]).ToArray();
        if (!Properties("NativeOnly").Contains("Value") || !Properties("NameOnly").Contains("Value") ||
            Properties("Selected").Contains("Value"))
            throw new Exception("only a positive accessor association may suppress the separate native interface view");
        Console.WriteLine("An accessor spelling delta does not suppress a separate interface property: PASS");
    }

    private static (PersistedAssemblyBuilder Assembly, ModuleBuilder Module, ConstructorBuilder Carrier) Fixture(string name)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
        assembly.SetCustomAttribute(new CustomAttributeBuilder(
            typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!,
            ["DotKt.Compiler", "metadata-v1"]));
        var module = assembly.DefineDynamicModule(name);
        var carrier = module.DefineType("DotKt.Runtime.CompilerServices.KotlinMemberMetadataAttribute",
            TypeAttributes.NotPublic | TypeAttributes.Sealed, typeof(Attribute));
        carrier.SetCustomAttribute(new CustomAttributeBuilder(
            typeof(CompilerGeneratedAttribute).GetConstructor(Type.EmptyTypes)!, []));
        var constructor = carrier.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard,
            [typeof(string), typeof(byte[])]);
        var body = constructor.GetILGenerator();
        body.Emit(OpCodes.Ldarg_0);
        body.Emit(OpCodes.Call, typeof(Attribute).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
            null, Type.EmptyTypes, null)!);
        body.Emit(OpCodes.Ret);
        carrier.CreateType();
        return (assembly, module, constructor);
    }

    private static string Codec(Assembly tool) => (string)tool.GetType("DotKt.Bir.BirCarrier", true)!
        .GetField("MessagePackV1")!.GetRawConstantValue()!;

    private static CustomAttributeBuilder Accessor(ConstructorBuilder constructor, string codec, JsonObject accessor) =>
        new(constructor, [codec, new byte[] { 0x81, 0x05 }
            .Concat(MessagePack.MessagePackSerializer.ConvertFromJson(accessor.ToJsonString())).ToArray()]);
}
