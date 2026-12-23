using System.Collections;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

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

        // A setter's signature is independent of whether DefineParameter emits a Param row.
        void AddProperty(string name, Type parent, bool readable, bool explicitValue = false)
        {
            var type = module.DefineType("Fixture." + name, TypeAttributes.Public, parent);
            type.DefineDefaultConstructor(MethodAttributes.Public);
            var property = type.DefineProperty("Text", PropertyAttributes.None,
                CallingConventions.Standard | CallingConventions.HasThis, typeof(string), Type.EmptyTypes);
            const MethodAttributes flags = MethodAttributes.Public | MethodAttributes.SpecialName;
            var setter = type.DefineMethod("set_Text", flags, typeof(void), [typeof(string)]);
            setter.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(NullableContextAttribute).GetConstructor([typeof(byte)])!, [(byte)2]));
            if (explicitValue)
                setter.DefineParameter(1, ParameterAttributes.None, "value").SetCustomAttribute(
                    new CustomAttributeBuilder(typeof(NullableAttribute).GetConstructor([typeof(byte)])!, [(byte)1]));
            setter.GetILGenerator().Emit(OpCodes.Ret);
            property.SetSetMethod(setter);
            if (readable)
            {
                var reader = type.DefineMethod("get_Text", flags, typeof(string), Type.EmptyTypes);
                var body = reader.GetILGenerator();
                body.Emit(OpCodes.Ldnull);
                body.Emit(OpCodes.Ret);
                property.SetGetMethod(reader);
            }
            type.CreateType();
        }
        AddProperty("LabelAttribute", typeof(Attribute), readable: true);
        AddProperty("SetterOnly", typeof(object), readable: false);
        AddProperty("WithRow", typeof(object), readable: false, explicitValue: true);
        var dll = Path.Combine(root, "PropertyDeltaProjection.dll");
        assembly.Save(dll);
        var output = Path.Combine(root, "property-projection");
        var response = Path.Combine(root, "properties.rsp");
        File.WriteAllLines(response, [dll, typeof(object).Assembly.Location]);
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
        var argument = Items(classes["LabelAttribute"], "Constructor")
            .SelectMany(ctor => Items(ctor, "ValueParameter")).Single();
        var writeOnly = Items(classes["SetterOnly"], "Property").Single();
        var value = Get(writeOnly, "SetterValueParameter");
        var annotated = Get(Items(classes["WithRow"], "Property").Single(), "SetterValueParameter");
        bool IsString(object parameter, bool nullable)
        {
            var type = Get(parameter, "Type");
            var classifier = qualified[(int)Get(type, "ClassName")];
            return names[(int)Get(classifier, "ShortName")] == "String" &&
                (bool)Get(type, "Nullable") == nullable && Get(type, "FlexibleUpperBound") is null;
        }
        if (names[(int)Get(argument, "Name")] != "Text" || !IsString(argument, true) ||
            names[(int)Get(writeOnly, "Name")] != "Text" || !IsString(value, true) || !IsString(annotated, false))
            throw new Exception("missing setter Param row changed the projected property or named argument");
        Console.WriteLine("Setter value types without Param rows: PASS");
    }
}
