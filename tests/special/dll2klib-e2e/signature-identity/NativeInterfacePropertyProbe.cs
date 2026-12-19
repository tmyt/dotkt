using System.Collections;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Emit;

internal static class NativeInterfacePropertyProbe
{
    public static void Run(Assembly tool)
    {
        var root = Directory.CreateTempSubdirectory("dotkt-property-projection-");
        try { Verify(tool, root.FullName); }
        finally { root.Delete(recursive: true); }
    }

    private static void Verify(Assembly tool, string root)
    {
        var main = tool.GetType("Program", true)!.GetMethod("Main", BindingFlags.Static | BindingFlags.Public)!;
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("PropertyDeltaProjection"), typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("PropertyDeltaProjection");
        var contract = module.DefineType("Fixture.IView", TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        var slot = contract.DefineMethod("get_Value", MethodAttributes.Public | MethodAttributes.Virtual |
            MethodAttributes.Abstract | MethodAttributes.NewSlot | MethodAttributes.SpecialName, typeof(int), Type.EmptyTypes);
        contract.DefineProperty("Value", PropertyAttributes.None, typeof(int), Type.EmptyTypes).SetGetMethod(slot);
        contract.CreateType();
        var owner = module.DefineType("Fixture.NativeOnly", TypeAttributes.Public | TypeAttributes.Sealed);
        owner.AddInterfaceImplementation(contract);
        var getter = owner.DefineMethod("Read", MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.Final |
            MethodAttributes.NewSlot | MethodAttributes.SpecialName, typeof(int), Type.EmptyTypes);
        var il = getter.GetILGenerator();
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);
        owner.DefineProperty("Physical", PropertyAttributes.None, typeof(int), Type.EmptyTypes).SetGetMethod(getter);
        owner.DefineMethodOverride(getter, slot);
        owner.CreateType();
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
        if (!Properties("NativeOnly").Contains("Value"))
            throw new Exception("a differently named physical getter suppressed the native interface property");
        Console.WriteLine("Native interface property with a differently named explicit implementation: PASS");
    }
}
