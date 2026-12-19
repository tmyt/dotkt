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
        const string face = "Scoped.ISlot", box = "Scoped.Box`1", closedFace = "Scoped.IClosed`1", choice = "Scoped.Choice";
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
                Implements("Direct", "class", 10), Implements("Defaults", "interface", 20), ClosedSlots(),
                new JsonObject { ["name"] = face, ["kind"] = "interface", ["vis"] = "public", ["methods"] = new JsonArray() },
                new JsonObject { ["name"] = "FromDefaults", ["kind"] = "class", ["vis"] = "public",
                    ["base"] = Named("System.Object"), ["interfaces"] = new JsonArray(Named("Defaults")),
                    ["methods"] = new JsonArray(), ["ctors"] = new JsonArray(Constructor()) },
                new JsonObject { ["name"] = "ChoiceAttribute", ["kind"] = "class", ["vis"] = "public",
                    ["base"] = Named("System.Attribute", "System.Runtime"), ["ctors"] = new JsonArray(scopes.Select(ChoiceConstructor).ToArray()) },
                new JsonObject { ["name"] = "SelectedChoice", ["kind"] = "class", ["vis"] = "public",
                    ["base"] = Named("System.Object"), ["attrs"] = new JsonArray(new JsonObject {
                        ["attr"] = Named("ChoiceAttribute"), ["localCtorIndex"] = 1,
                        ["argTypes"] = new JsonArray(Named(choice, scopes[1])),
                        ["args"] = new JsonArray(new JsonObject { ["a"] = "i32", ["value"] = 7 })
                    }) })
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
            var closed = md.TypeDefinitions.Select(md.GetTypeDefinition).Single(t => md.GetString(t.Name) == "ClosedSlots");
            var constructed = closed.GetMethodImplementations().Select(row =>
                md.GetMemberReference((MemberReferenceHandle)md.GetMethodImplementation(row).MethodDeclaration)).ToArray();
            if (constructed.Length != 3 || constructed.Select(r => r.Parent).Distinct().Count() != 3
                || constructed.Any(r => r.Parent.Kind != HandleKind.TypeSpecification
                    || !md.GetBlobBytes(r.Signature).SequenceEqual(new byte[] { 0x20, 1, 0x08, 0x13, 0 })))
                throw new Exception("Constructed MethodImpls must keep three distinct TypeSpecs with the same open (!0) slot signature");
        }
        var providers = paths.Select(Assembly.LoadFrom).ToArray();
        var assembly = Assembly.LoadFrom(assemblyPath);
        var selectedAttribute = assembly.GetType("SelectedChoice", true)!.GetCustomAttributesData()
            .Single(attribute => attribute.AttributeType.Name == "ChoiceAttribute");
        var rightChoice = providers[1].GetType(choice, true)!;
        if (selectedAttribute.Constructor.GetParameters().Single().ParameterType != rightChoice
            || Convert.ToInt32(selectedAttribute.ConstructorArguments.Single().Value) != 7)
            throw new Exception("Local attribute selected another assembly's same-named enum constructor");
        var closedReceiver = Activator.CreateInstance(assembly.GetType("ClosedSlots", true)!)!;
        var closedDefinition = providers[0].GetType(closedFace, true)!;
        foreach (var (argument, expected) in providers.Select((provider, index) =>
                     (provider.GetType(box, true)!.MakeGenericType(typeof(string)), 30 + index)).Append((typeof(string), 32)))
        {
            var slot = closedDefinition.MakeGenericType(argument).GetMethod("Read")!;
            var value = argument == typeof(string) ? "closed" : Activator.CreateInstance(argument);
            if (!Equals(slot.Invoke(closedReceiver, [value]), expected)) throw new Exception("Wrong constructed interface slot");
        }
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

        foreach (var wrongScope in new[] { false, true })
        {
            var invalidAttribute = root.DeepClone().AsObject();
            var choiceUse = invalidAttribute["types"]!.AsArray().Last()!["attrs"]![0]!;
            if (wrongScope) choiceUse["attrAssembly"] = scopes[0];
            else choiceUse["attr"]!["args"] = new JsonArray(Named("System.Int32"));
            var result = Emit(invalidAttribute, wrongScope ? "WrongAttributeScope" : "WrongAttributeArity");
            if (result.ExitCode == 0 || !result.Diagnostic.Contains("no selected local constructor", StringComparison.Ordinal))
                throw new Exception("Local attribute application disagrees with its constructor: " + result.Diagnostic);
        }
        var invalid = root.DeepClone().AsObject();
        invalid["types"]![0]!["methods"]![0]!["clrInterfaceImpls"]![0]!.AsObject().Remove("memberRef");
        var rejected = Emit(invalid, "MissingMethodImplTarget");
        if (rejected.ExitCode == 0 || !rejected.Diagnostic.Contains("has no selected reference", StringComparison.Ordinal))
            throw new Exception("An unresolved external MethodImpl did not fail closed: " + rejected.Diagnostic);
        var constrained = root.DeepClone().AsObject();
        constrained["types"]![0]!["methods"]![0]!["typeParams"]![0]!["specialConstraints"] = new JsonArray("class");
        rejected = Emit(constrained, "StrongerMethodImplConstraint");
        if (rejected.ExitCode == 0 || !rejected.Diagnostic.Contains("stronger constraints", StringComparison.Ordinal))
            throw new Exception("An implementation restricted a generic slot to classes: " + rejected.Diagnostic);
        var wrongBody = root.DeepClone().AsObject();
        wrongBody["types"]![0]!["methods"]![0]!["params"]![0]!["type"]!["of"]!["assembly"] = scopes[1];
        rejected = Emit(wrongBody, "WrongMethodImplBody");
        if (rejected.ExitCode == 0 || !rejected.Diagnostic.Contains("does not match", StringComparison.Ordinal))
            throw new Exception("A body taking the other assembly's same-named type was accepted: " + rejected.Diagnostic);
        var wrongDescriptor = root.DeepClone().AsObject();
        wrongDescriptor["types"]![0]!["methods"]![0]!["clrInterfaceImpls"]![0]!["ret"] = Named("System.String");
        rejected = Emit(wrongDescriptor, "WrongMethodImplDescriptor");
        if (rejected.ExitCode == 0 || !rejected.Diagnostic.Contains("closed signature disagrees", StringComparison.Ordinal))
            throw new Exception("A contradictory closed descriptor was accepted: " + rejected.Diagnostic);
        var wrongModifier = root.DeepClone().AsObject();
        wrongModifier["types"]![0]!["methods"]![0]!["clrInterfaceImpls"]![0]!["params"]![0]!["m"]!["assembly"] = scopes[1];
        rejected = Emit(wrongModifier, "WrongMethodImplModifier");
        if (rejected.ExitCode == 0 || !rejected.Diagnostic.Contains("closed signature disagrees", StringComparison.Ordinal))
            throw new Exception("The other assembly's same-named generic modifier was accepted: " + rejected.Diagnostic);
        Console.WriteLine("PASS scoped MethodImpl and attribute metadata: exact PE scopes and runtime selection");

        string WriteProvider(string name)
        {
            var provider = new PersistedAssemblyBuilder(new AssemblyName(name), core);
            var module = provider.DefineDynamicModule(name);
            var enumDefinition = module.DefineType(choice, TypeAttributes.Public | TypeAttributes.Sealed,
                core.GetType("System.Enum", true)!);
            enumDefinition.DefineField("value__", core.GetType("System.Int32", true)!,
                FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName);
            enumDefinition.DefineField("Selected", enumDefinition,
                FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal).SetConstant(7);
            enumDefinition.CreateType();
            var payload = module.DefineType(box, TypeAttributes.Public);
            payload.DefineGenericParameters("Value");
            payload.CreateType();
            var contract = module.DefineType(face, TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
            var method = contract.DefineMethod("Read", MethodAttributes.Public | MethodAttributes.Virtual
                | MethodAttributes.Abstract | MethodAttributes.NewSlot);
            var generic = method.DefineGenericParameters("T")[0];
            var openParameter = payload.MakeGenericType(generic);
            method.SetSignature(core.GetType("System.Int32", true), null, null, [openParameter], null, [[openParameter]]);
            contract.CreateType();
            if (name == scopes[0])
            {
                var genericContract = module.DefineType(closedFace, TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
                var value = genericContract.DefineGenericParameters("Value")[0];
                genericContract.DefineMethod("Read", MethodAttributes.Public | MethodAttributes.Virtual
                    | MethodAttributes.Abstract | MethodAttributes.NewSlot, core.GetType("System.Int32", true), [value]);
                genericContract.CreateType();
            }
            var path = Path.Combine(output, name + ".dll");
            provider.Save(path);
            return path;
        }
        JsonObject ClosedSlots()
        {
            var interfaces = new JsonArray();
            var methods = new JsonArray();
            var arguments = scopes.Select(scope => Named(box, scope)).Append(Named("System.String")).ToArray();
            for (int i = 0; i < scopes.Length; i++) arguments[i]["args"] = new JsonArray(Named("System.String"));
            foreach (var (argument, index) in arguments.Select((argument, index) => (argument, index)))
            {
                var slot = Named(closedFace, scopes[0]);
                slot["args"] = new JsonArray(argument.DeepClone());
                interfaces.Add(slot);
                var body = Body(scopes[0], 30 + index);
                body.Remove("typeParams");
                body["params"]![0]!["type"] = argument.DeepClone();
                var target = slot.DeepClone().AsObject();
                target.Remove("assembly");
                var directive = new JsonObject {
                    ["owner"] = slot.DeepClone(), ["member"] = "Read", ["arity"] = 0,
                    ["params"] = new JsonArray(argument.DeepClone()), ["ret"] = Named("System.Int32"),
                    ["memberRef"] = new JsonObject { ["kind"] = "method", ["assembly"] = scopes[0],
                        ["declaringType"] = target, ["name"] = "Read", ["callingConvention"] = "instance", ["genericArity"] = 0,
                        ["parameterTypes"] = new JsonArray(new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 0 }),
                        ["returnType"] = Named("System.Int32") }
                };
                var implemented = new JsonArray(directive);
                if (index == 2)
                {
                    var duplicate = directive.DeepClone();
                    duplicate["owner"]!["args"]![0] = Named("string");
                    duplicate["memberRef"]!["declaringType"]!["args"]![0] = Named("string");
                    implemented.Add(duplicate);
                }
                body["clrInterfaceImpls"] = implemented;
                methods.Add(body);
            }
            return new JsonObject { ["kind"] = "class", ["name"] = "ClosedSlots", ["vis"] = "public",
                ["base"] = Named("System.Object"), ["ctors"] = new JsonArray(Constructor()),
                ["interfaces"] = interfaces, ["methods"] = methods };
        }

        JsonObject Constructor() => new() {
            ["vis"] = "public", ["params"] = new JsonArray(), ["body"] = new JsonArray(),
            ["baseCtorRef"] = known["Object.ctor"]!.DeepClone()
        };
        JsonObject ChoiceConstructor(string scope) => new() {
            ["vis"] = "public", ["params"] = new JsonArray(new JsonObject {
                ["name"] = "choice", ["type"] = Named(choice, scope),
            }), ["body"] = new JsonArray(), ["baseCtorRef"] = new JsonObject {
                ["kind"] = "ctor", ["assembly"] = "System.Runtime", ["declaringType"] = Named("System.Attribute"),
                ["name"] = ".ctor", ["callingConvention"] = "instance", ["genericArity"] = 0,
                ["parameterTypes"] = new JsonArray(), ["returnType"] = Named("void"),
            },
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
            var openParameter = Named(box, scope);
            openParameter["args"] = new JsonArray(new JsonObject { ["t"] = "tv", ["scope"] = "method", ["i"] = 0 });
            var parameter = new JsonObject { ["t"] = "mod", ["req"] = false, ["m"] = openParameter.DeepClone(), ["of"] = openParameter };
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
