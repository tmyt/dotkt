using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json.Nodes;

static class RuntimeMethodDefinitionProbe
{
    public static void Run(string output, string emitter, string framework, string stdlib, string template)
    {
        Directory.CreateDirectory(output);
        using var target = new MetadataLoadContext(new PathAssemblyResolver(framework.Split(';')), "System.Runtime");
        var core = target.CoreAssembly!;
        var left = Payload("MethodScopeLeft");
        var right = Payload("MethodScopeRight");
        var helpers = Image("ExternalMethods", core, out var helperModule);
        var owner = helperModule.DefineType("ExternalHelpers", TypeAttributes.Public);
        AddHelper(left, 1);
        AddHelper(right, 2);
        owner.CreateType();
        helpers.Save(Path.Combine(output, "ExternalMethods.dll"));

        var methodInfo = Fqn("System.Reflection.MethodInfo", "System.Runtime");
        var integer = Fqn("System.Int32");
        var text = Fqn("System.String");
        var fromHandle = Reference("System.Runtime", "System.Reflection.MethodBase", "GetMethodFromHandle", 0,
            // Every non-primitive leaf carries its defining assembly, as bir2cir writes it into CIR.
            Fqn("System.Reflection.MethodBase", "System.Runtime"), Fqn("System.RuntimeMethodHandle", "System.Runtime"),
            Fqn("System.RuntimeTypeHandle", "System.Runtime"));
        JsonObject ReadDefinition(string name, int? slot = null, Type? parameter = null)
        {
            var operand = new JsonObject { ["k"] = "methodDefinition", ["fromHandleRef"] = fromHandle.DeepClone(), ["ret"] = methodInfo.DeepClone() };
            if (slot.HasValue) operand["localMethodDefinitionSlot"] = slot.Value;
            else operand["memberRef"] = Reference("ExternalMethods", "ExternalHelpers", "Visit", 1, integer.DeepClone(),
                new JsonObject { ["t"] = "tv", ["scope"] = "method", ["i"] = 0 },
                Fqn(parameter!.FullName!, parameter.Assembly.GetName().Name));
            return Method(name, methodInfo.DeepClone(), operand);
        }
        JsonObject Local(int slot, JsonNode parameter, int value)
        {
            var method = Method("Invoke", integer.DeepClone(),
                new JsonObject { ["k"] = "const", ["type"] = integer.DeepClone(),
                    ["value"] = new JsonObject { ["a"] = "i32", ["value"] = value } },
                new JsonObject { ["name"] = "value", ["type"] = parameter });
            method["vis"] = "private";
            method["localMethodDefinitionSlot"] = slot;
            return method;
        }
        var partA = Write("A", Local(1, Fqn("System.Object"), 41),
            ReadDefinition("Left", parameter: left), ReadDefinition("LocalString", 0));
        var partB = Write("B", ReadDefinition("Right", parameter: right), Local(0, text, 42),
            ReadDefinition("LocalObject", 1));
        var refs = string.Join(';', new[] { framework, left.Assembly.Location, right.Assembly.Location,
            Path.Combine(output, "ExternalMethods.dll") });
        var process = new ProcessStartInfo("dotnet");
        foreach (var arg in new[] { emitter, output, "SelectedDefinitions", "--compile-refs", refs, partA, partB })
            process.ArgumentList.Add(arg);
        using (var emitted = Process.Start(process)!)
        {
            emitted.WaitForExit();
            if (emitted.ExitCode != 0) throw new Exception("Selected MethodDef CIR did not emit");
        }
        var invalid = ReadDefinition("InvalidConversion", slot: 0);
        invalid["body"]![0]!["value"]!["fromHandleRef"] =
            Reference("System.Runtime", "System.GC", "Collect", 0, Fqn("System.Void"));
        var badPart = Write("Invalid", Local(0, Fqn("System.Object"), 43), invalid);
        var reject = new ProcessStartInfo("dotnet") { RedirectStandardError = true };
        foreach (var arg in new[] { emitter, output, "InvalidDefinitions", "--compile-refs", refs, badPart })
            reject.ArgumentList.Add(arg);
        using (var rejected = Process.Start(reject)!)
        {
            var diagnostic = rejected.StandardError.ReadToEnd();
            rejected.WaitForExit();
            if (rejected.ExitCode == 0 || !diagnostic.Contains("invalid method-definition handle conversion", StringComparison.Ordinal))
                throw new Exception("Invalid method-definition handle conversion was not diagnosed: " + diagnostic);
        }
        Assembly.LoadFrom(Path.Combine(output, "ExternalMethods.dll"));
        var selected = Assembly.LoadFrom(Path.Combine(output, "SelectedDefinitions.dll")).GetType("SelectedDefinitions", true)!;
        var runtime = Assembly.LoadFrom(stdlib).GetType("DotKt.Runtime.CompilerServices.StarProjectionRuntimeKt", true)!;
        const BindingFlags statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        MethodInfo Definition(string name) => (MethodInfo)selected.GetMethod(name)!.Invoke(null, null)!;
        var invoke = runtime.GetMethod("starProjectionInvokeStaticHelper", statics)!;
        foreach (var (method, payload, expected) in new[] { ("Left", left, 1), ("Right", right, 2) })
        {
            var definition = Definition(method);
            if (definition.GetParameters()[1].ParameterType != payload
                || !Equals(invoke.Invoke(null, [definition, new[] { typeof(object) }, 0,
                    new object[] { "value", Activator.CreateInstance(payload)! }]), expected))
                throw new Exception("Projected static helper reselected a same-named external parameter type");
        }
        var captured = runtime.GetMethod("starProjectionInvokeCapturedHelper", statics)!;
        foreach (var (method, expected) in new[] { ("LocalObject", 41), ("LocalString", 42) })
            if (!Equals(captured.Invoke(null, [Definition(method), Array.Empty<Type>(), null, null,
                    new object[] { "value" }]), expected))
                throw new Exception("Captured helper lost its local slot while merging file classes");
        Console.WriteLine("PASS exact runtime MethodDefs: scoped overloads and local definitions across merged CIR documents");

        Type Payload(string assembly)
        {
            var image = Image(assembly, core, out var module);
            module.DefineType("Shared.Payload", TypeAttributes.Public).CreateType();
            var path = Path.Combine(output, assembly + ".dll");
            image.Save(path);
            return Assembly.LoadFrom(path).GetType("Shared.Payload", true)!;
        }
        void AddHelper(Type payload, int value)
        {
            var method = owner.DefineMethod("Visit", MethodAttributes.Public | MethodAttributes.Static);
            var type = method.DefineGenericParameters("T")[0];
            method.SetSignature(core.GetType("System.Int32", true), null, null, [type, payload], null, null);
            var body = method.GetILGenerator();
            body.Emit(OpCodes.Ldc_I4, value);
            body.Emit(OpCodes.Ret);
        }
        string Write(string part, params JsonNode[] methods)
        {
            var path = Path.Combine(output, part + ".cir.json");
            File.WriteAllText(path, new JsonObject { ["fileClass"] = "SelectedDefinitions",
                ["fields"] = new JsonArray(), ["types"] = new JsonArray(), ["methods"] = new JsonArray(methods),
                ["wellKnownRefs"] = JsonNode.Parse(File.ReadAllText(template))!["wellKnownRefs"]!.DeepClone(),
            }.ToJsonString());
            return path;
        }
    }

    static PersistedAssemblyBuilder Image(string name, Assembly core, out ModuleBuilder module)
    {
        var image = new PersistedAssemblyBuilder(new AssemblyName(name), core);
        module = image.DefineDynamicModule(name);
        return image;
    }

    static JsonObject Fqn(string name, string? assembly = null)
    {
        var node = new JsonObject { ["t"] = "fqn", ["name"] = name };
        if (assembly != null) node["assembly"] = assembly;
        return node;
    }

    static JsonObject Reference(string assembly, string type, string name, int arity, JsonNode ret, params JsonNode[] args) =>
        new() { ["kind"] = "method", ["assembly"] = assembly, ["declaringType"] = Fqn(type),
            ["name"] = name, ["genericArity"] = arity, ["callingConvention"] = "static",
            ["returnType"] = ret, ["parameterTypes"] = new JsonArray(args) };

    static JsonObject Method(string name, JsonNode ret, JsonNode value, params JsonNode[] parameters) =>
        new() { ["name"] = name, ["static"] = true, ["override"] = false, ["virtual"] = false, ["vis"] = "public",
            ["params"] = new JsonArray(parameters), ["ret"] = ret,
            ["body"] = new JsonArray(new JsonObject { ["k"] = "return", ["value"] = value }) };
}
