using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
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
        var box = helperModule.DefineType("LinkBox`1", TypeAttributes.Public);
        var boxParameter = box.DefineGenericParameters("T")[0];
        box.DefineField("Value", boxParameter, FieldAttributes.Public);
        var boxIL = box.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [boxParameter]).GetILGenerator();
        boxIL.Emit(OpCodes.Ldarg_0);
        boxIL.Emit(OpCodes.Call, core.GetType("System.Object", true)!.GetConstructor(Type.EmptyTypes)!);
        boxIL.Emit(OpCodes.Ret);
        box.CreateType();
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
        var referenceImage = Path.Combine(output, "SelectedDefinitions.ref.dll");
        var process = new ProcessStartInfo("dotnet");
        foreach (var arg in new[] { emitter, output, "SelectedDefinitions", "--compile-refs", refs,
            "--reference-assembly", referenceImage, partA, partB })
            process.ArgumentList.Add(arg);
        using (var emitted = Process.Start(process)!)
        {
            emitted.WaitForExit();
            if (emitted.ExitCode != 0) throw new Exception("Selected MethodDef CIR did not emit");
        }
        VerifyLinks(Path.Combine(output, "SelectedDefinitions.dll"));
        VerifyLinks(referenceImage);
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
                    new object[] { "value" }, null]), expected))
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
            var document = new JsonObject { ["fileClass"] = "SelectedDefinitions",
                ["fields"] = new JsonArray(), ["types"] = new JsonArray(), ["methods"] = new JsonArray(methods),
                ["wellKnownRefs"] = JsonNode.Parse(File.ReadAllText(template))!["wellKnownRefs"]!.DeepClone(),
            };
            var byteArray = new JsonObject { ["t"] = "array", ["elem"] = Fqn("System.Byte") };
            JsonObject Ctor(string assembly, string type, params JsonNode[] parameters)
            {
                var node = Reference(assembly, type, ".ctor", 0, Fqn("void"), parameters);
                node["kind"] = "ctor";
                node["callingConvention"] = "instance";
                return node;
            }
            JsonObject BoxOwner() => new() { ["t"] = "fqn", ["name"] = "LinkBox`1", ["args"] = new JsonArray(Variable("type")) };
            JsonObject Link(string key, JsonObject reference) => new() { ["definitionKey"] = key, ["memberRef"] = reference };
            if (part == "A")
            {
                document["types"] = new JsonArray(new JsonObject {
                    ["name"] = "DefinitionLinksAttribute", ["kind"] = "class", ["vis"] = "public",
                    ["base"] = Fqn("System.Attribute", "System.Runtime"), ["ctors"] = new JsonArray(new JsonObject {
                        ["vis"] = "public", ["body"] = new JsonArray(), ["baseArgs"] = new JsonArray(),
                        ["baseCtorRef"] = Ctor("System.Runtime", "System.Attribute"),
                        ["params"] = new JsonArray(new JsonObject { ["name"] = "value", ["type"] = byteArray.DeepClone() }),
                    }),
                });
                document["assemblyAttrs"] = new JsonArray(new JsonObject {
                    ["attr"] = Fqn("DefinitionLinksAttribute"), ["localCtorIndex"] = 0,
                    ["argTypes"] = new JsonArray(byteArray), ["args"] = new JsonArray(new JsonObject {
                        ["a"] = "bytes", ["bytes"] = Convert.ToBase64String(new byte[12]),
                        ["tokenOffsets"] = new JsonArray(0, 4, 8), ["tokenKeys"] = new JsonArray("method", "ctor", "field"),
                    }),
                });
                document["definitionReferences"] = new JsonArray(Link("method", Reference("ExternalMethods", "ExternalHelpers", "Visit", 1,
                    integer.DeepClone(), Variable("method"), Fqn(left.FullName!, left.Assembly.GetName().Name))));
            }
            else
            {
                var constructor = Ctor("ExternalMethods", "LinkBox`1", Variable("type"));
                constructor["declaringType"] = BoxOwner();
                document["definitionReferences"] = new JsonArray(Link("ctor", constructor), Link("field", new JsonObject {
                    ["kind"] = "field", ["assembly"] = "ExternalMethods", ["declaringType"] = BoxOwner(),
                    ["name"] = "Value", ["genericArity"] = 0, ["returnType"] = Variable("type"),
                }));
            }
            File.WriteAllText(path, document.ToJsonString());
            return path;
        }
    }

    static JsonObject Variable(string scope) => new() { ["t"] = "tv", ["scope"] = scope, ["i"] = 0 };

    static void VerifyLinks(string path)
    {
        using var pe = new PEReader(File.OpenRead(path));
        var md = pe.GetMetadataReader();
        string TypeRef(EntityHandle handle, string scope)
        {
            if (handle.Kind != HandleKind.TypeReference) throw new Exception("Linked definition does not name an open TypeRef");
            var type = md.GetTypeReference((TypeReferenceHandle)handle);
            if (type.ResolutionScope.Kind != HandleKind.AssemblyReference ||
                md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name) != scope)
                throw new Exception("Linked definition has the wrong assembly scope");
            return md.GetString(type.Name);
        }
        var attribute = md.GetAssemblyDefinition().GetCustomAttributes().Select(md.GetCustomAttribute).Single(a =>
            a.Constructor.Kind == HandleKind.MethodDefinition &&
            md.GetString(md.GetTypeDefinition(md.GetMethodDefinition((MethodDefinitionHandle)a.Constructor)
                .GetDeclaringType()).Name) == "DefinitionLinksAttribute");
        var blob = md.GetBlobReader(attribute.Value);
        if (blob.ReadUInt16() != 1 || blob.ReadInt32() != 12) throw new Exception("Invalid linked attribute blob");
        BlobReader Link(string owner, string name)
        {
            var handle = MetadataTokens.Handle(blob.ReadInt32());
            if (handle.Kind != HandleKind.MemberReference) throw new Exception("Linked token is not a MemberRef");
            var member = md.GetMemberReference((MemberReferenceHandle)handle);
            if (TypeRef(member.Parent, "ExternalMethods") != owner || md.GetString(member.Name) != name)
                throw new Exception("Linked token names the wrong definition");
            return md.GetBlobReader(member.Signature);
        }
        var method = Link("ExternalHelpers", "Visit");
        if (!method.ReadBytes(7).SequenceEqual(new byte[] { 0x10, 1, 2, 8, 0x1e, 0, 0x12 }) ||
            TypeRef(method.ReadTypeHandle(), "MethodScopeLeft") != "Payload" || method.RemainingBytes != 0)
            throw new Exception("Linked generic method lost its exact scoped signature");
        var ctor = Link("LinkBox`1", ".ctor");
        var field = Link("LinkBox`1", "Value");
        if (!ctor.ReadBytes(ctor.Length).SequenceEqual(new byte[] { 0x20, 1, 1, 0x13, 0 }) ||
            !field.ReadBytes(field.Length).SequenceEqual(new byte[] { 6, 0x13, 0 }))
            throw new Exception("Linked constructor or field lost its open owner binder");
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
