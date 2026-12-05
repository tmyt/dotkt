using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;

static class ScopedMethodImplProbe
{
    public static void Run(string emitter, string framework, string template, string output)
    {
        const string face = "Scoped.ISlot", box = "Scoped.Box`1";
        Directory.CreateDirectory(output);
        using var target = new MetadataLoadContext(new PathAssemblyResolver(framework.Split(';')), "System.Runtime");
        var core = target.CoreAssembly!;
        var scopes = new[] { "MethodImplLeft", "MethodImplRight" };
        var paths = scopes.Select(WriteProvider).ToArray();
        var refs = string.Join(';', new[] { framework }.Concat(paths));
        var known = JsonNode.Parse(File.ReadAllText(template))!["wellKnownRefs"]!;
        var root = new JsonObject {
            ["fileClass"] = "ScopedMethodImplProbe", ["methods"] = new JsonArray(), ["fields"] = new JsonArray(),
            ["wellKnownRefs"] = known.DeepClone(), ["types"] = new JsonArray(
                Implements("Direct", "class", 10), Implements("Defaults", "interface", 20),
                new JsonObject { ["name"] = "FromDefaults", ["kind"] = "class", ["vis"] = "public",
                    ["base"] = Named("System.Object"), ["interfaces"] = new JsonArray(Named("Defaults")),
                    ["methods"] = new JsonArray(), ["ctors"] = new JsonArray(Constructor()) })
        };
        var valid = Emit(root, "ScopedMethodImpls");
        if (valid.ExitCode != 0) throw new Exception(valid.Diagnostic);
        var assemblyPath = Path.Combine(output, "ScopedMethodImpls.dll");
        using (var pe = new PEReader(File.OpenRead(assemblyPath)))
        {
            var md = pe.GetMetadataReader();
            foreach (var handle in md.TypeDefinitions.Where(handle => md.GetString(md.GetTypeDefinition(handle).Name) is "Direct" or "Defaults"))
            {
                var type = md.GetTypeDefinition(handle);
                var actual = type.GetMethodImplementations().Select(row => {
                    var reference = md.GetMemberReference((MemberReferenceHandle)md.GetMethodImplementation(row).MethodDeclaration);
                    var owner = md.GetTypeReference((TypeReferenceHandle)reference.Parent);
                    return md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)owner.ResolutionScope).Name);
                }).Order().ToArray();
                if (!actual.SequenceEqual(scopes)) throw new Exception($"{md.GetString(type.Name)} lost a scoped MethodImpl row");
            }
        }
        var providers = paths.Select(Assembly.LoadFrom).ToArray();
        var assembly = Assembly.LoadFrom(assemblyPath);
        foreach (var (type, start) in new[] { ("Direct", 10), ("FromDefaults", 20) })
        {
            var receiver = Activator.CreateInstance(assembly.GetType(type, true)!)!;
            for (int i = 0; i < providers.Length; i++)
            {
                var method = providers[i].GetType(face, true)!.GetMethod("Read")!.MakeGenericMethod(typeof(string));
                var value = Activator.CreateInstance(providers[i].GetType(box, true)!.MakeGenericType(typeof(string)));
                if (!Equals(method.Invoke(receiver, [value]), start + i))
                    throw new Exception($"{type} invoked a different assembly's interface implementation");
            }
        }

        var invalid = root.DeepClone().AsObject();
        invalid["types"]![0]!["methods"]![0]!["clrInterfaceImpls"]![0]!.AsObject().Remove("memberRef");
        var rejected = Emit(invalid, "MissingMethodImplTarget");
        if (rejected.ExitCode == 0 || !rejected.Diagnostic.Contains("has no selected reference", StringComparison.Ordinal))
            throw new Exception("An unresolved external MethodImpl did not fail closed: " + rejected.Diagnostic);
        var wrongBody = root.DeepClone().AsObject();
        wrongBody["types"]![0]!["methods"]![0]!["params"]![0]!["type"]!["assembly"] = scopes[1];
        rejected = Emit(wrongBody, "WrongMethodImplBody");
        if (rejected.ExitCode == 0 || !rejected.Diagnostic.Contains("does not match", StringComparison.Ordinal))
            throw new Exception("A body taking the other assembly's same-named type was accepted: " + rejected.Diagnostic);
        Console.WriteLine("PASS scoped interface MethodImpls: class and default bodies, generic member signatures, exact PE scopes");

        string WriteProvider(string name)
        {
            var provider = new PersistedAssemblyBuilder(new AssemblyName(name), core);
            var module = provider.DefineDynamicModule(name);
            var payload = module.DefineType(box, TypeAttributes.Public);
            payload.DefineGenericParameters("Value");
            payload.CreateType();
            var contract = module.DefineType(face, TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
            var method = contract.DefineMethod("Read", MethodAttributes.Public | MethodAttributes.Virtual
                | MethodAttributes.Abstract | MethodAttributes.NewSlot);
            var generic = method.DefineGenericParameters("T")[0];
            method.SetSignature(core.GetType("System.Int32", true), null, null, [payload.MakeGenericType(generic)], null, null);
            contract.CreateType();
            var path = Path.Combine(output, name + ".dll");
            provider.Save(path);
            return path;
        }

        JsonObject Constructor() => new() {
            ["vis"] = "public", ["params"] = new JsonArray(), ["body"] = new JsonArray(),
            ["baseCtorRef"] = known["Object.ctor"]!.DeepClone()
        };
        JsonObject Implements(string name, string kind, int start)
        {
            var type = new JsonObject { ["kind"] = kind, ["name"] = name, ["vis"] = "public",
                ["interfaces"] = new JsonArray(scopes.Select(scope => Named(face, scope)).ToArray()),
                ["methods"] = new JsonArray(scopes.Select((scope, index) => Body(scope, start + index)).ToArray()) };
            if (kind == "class") { type["base"] = Named("System.Object"); type["ctors"] = new JsonArray(Constructor()); }
            return type;
        }
        JsonObject Body(string scope, int value)
        {
            var parameter = Named(box, scope);
            parameter["args"] = new JsonArray(new JsonObject { ["t"] = "tv", ["scope"] = "method", ["i"] = 0 });
            var directive = new JsonObject {
                ["owner"] = Named(face, scope), ["member"] = "Read", ["arity"] = 1,
                ["params"] = new JsonArray(parameter.DeepClone()), ["ret"] = Named("System.Int32"),
                ["memberRef"] = new JsonObject { ["kind"] = "method", ["assembly"] = scope,
                    ["declaringType"] = Named(face), ["name"] = "Read", ["callingConvention"] = "instance",
                    ["genericArity"] = 1, ["parameterTypes"] = new JsonArray(parameter.DeepClone()), ["returnType"] = Named("System.Int32") }
            };
            return new JsonObject { ["name"] = "Body" + value, ["vis"] = "private", ["static"] = false,
                ["virtual"] = true, ["override"] = false, ["abstract"] = false, ["clrInterfaceSlotBridge"] = true,
                ["ret"] = Named("System.Int32"), ["params"] = new JsonArray(new JsonObject { ["name"] = "value", ["type"] = parameter }),
                ["typeParams"] = new JsonArray(new JsonObject { ["name"] = "V" }),
                ["clrInterfaceImpls"] = new JsonArray(directive, directive.DeepClone()),
                ["body"] = new JsonArray(new JsonObject { ["k"] = "return", ["value"] = new JsonObject {
                    ["k"] = "const", ["type"] = Named("System.Int32"), ["value"] = new JsonObject { ["a"] = "i32", ["value"] = value }
                } })
            };
        }
        (int ExitCode, string Diagnostic) Emit(JsonObject document, string name)
        {
            var input = Path.Combine(output, name + ".cir.json");
            File.WriteAllText(input, document.ToJsonString());
            var launch = new ProcessStartInfo("dotnet") { RedirectStandardError = true };
            foreach (var argument in new[] { emitter, output, name, "--compile-refs", refs, input }) launch.ArgumentList.Add(argument);
            using var process = Process.Start(launch)!;
            var diagnostic = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, diagnostic);
        }
    }

    static JsonObject Named(string name, string? scope = null)
    {
        var node = new JsonObject { ["t"] = "fqn", ["name"] = name };
        if (scope != null) node["assembly"] = scope;
        return node;
    }
}
