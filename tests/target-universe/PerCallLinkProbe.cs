using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;

// Two different open MethodDefs have the same closed argument type.
public static class PerCallProbeOverloads<T>
{
    public static int Pick(T value) => 11;
    public static int Pick(string value) => 22;
}

public interface IPerCallReader<T> { int Read(); }

public sealed class PerCallProbeOwner : Attribute
{
    public int Read() => 44;
}

public static class PerCallProbeGeneric
{
    public static int Echo<U>(U value) => 55;
}

static class PerCallLinkProbe
{
    internal static void Run(string emitter, string frameworkReferences, string template, string output)
    {
        var assembly = typeof(PerCallProbeOverloads<>).Assembly;
        var stringType = Fqn("System.String");
        var intType = Fqn("System.Int32");
        var owner = Fqn(typeof(PerCallProbeOverloads<>).FullName!);
        owner["args"] = new JsonArray(stringType.DeepClone());

        JsonObject Call(JsonNode parameter) => new() {
            ["k"] = "callStatic", ["method"] = "Pick", ["ret"] = intType.DeepClone(),
            ["args"] = new JsonArray(new JsonObject {
                ["k"] = "const", ["type"] = stringType.DeepClone(), ["value"] = new JsonObject { ["a"] = "null" },
            }),
            ["memberRef"] = new JsonObject {
                ["kind"] = "method", ["name"] = "Pick", ["assembly"] = assembly.GetName().Name,
                ["declaringType"] = owner.DeepClone(), ["genericArity"] = 0, ["callingConvention"] = "static",
                ["returnType"] = intType.DeepClone(), ["parameterTypes"] = new JsonArray(parameter),
            },
        };
        JsonObject Method(string name, JsonObject value) => new() {
            ["name"] = name, ["static"] = true, ["override"] = false, ["virtual"] = false,
            ["vis"] = "public", ["params"] = new JsonArray(), ["ret"] = intType.DeepClone(),
            ["body"] = new JsonArray(new JsonObject { ["k"] = "return", ["value"] = value }),
        };
        var generic = Call(new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 0 });
        // A generic method definition takes exactly its own method type arguments from the operand.
        var echo = new JsonObject {
            ["k"] = "callStatic", ["method"] = "Echo", ["ret"] = intType.DeepClone(),
            ["typeArgs"] = new JsonArray(stringType.DeepClone()),
            ["args"] = new JsonArray(new JsonObject {
                ["k"] = "const", ["type"] = stringType.DeepClone(), ["value"] = new JsonObject { ["a"] = "null" },
            }),
            ["memberRef"] = new JsonObject {
                ["kind"] = "method", ["name"] = "Echo", ["assembly"] = assembly.GetName().Name,
                ["declaringType"] = Fqn(typeof(PerCallProbeGeneric).FullName!), ["genericArity"] = 1,
                ["callingConvention"] = "static", ["returnType"] = intType.DeepClone(),
                ["parameterTypes"] = new JsonArray(new JsonObject { ["t"] = "tv", ["scope"] = "method", ["i"] = 0 }),
            },
        };
        var text = Call(stringType.DeepClone());
        var localOwner = Fqn("PerCallProbeOverloads");
        localOwner["args"] = new JsonArray(stringType.DeepClone());
        var local = Call(stringType.DeepClone());
        local.Remove("memberRef");
        local["owner"] = localOwner;
        local["sig"] = new JsonArray(stringType.DeepClone());
        local["localMethodDefinitionSlot"] = 0;
        var localDeclaration = Method("Pick", new JsonObject {
            ["k"] = "const", ["type"] = intType.DeepClone(),
            ["value"] = new JsonObject { ["a"] = "i32", ["value"] = 33 },
        });
        localDeclaration["params"] = new JsonArray(new JsonObject {
            ["name"] = "value", ["type"] = stringType.DeepClone(),
        });
        localDeclaration["localMethodDefinitionSlot"] = 0;
        var known = JsonNode.Parse(File.ReadAllText(template))!["wellKnownRefs"]!.DeepClone();
        var instanceOwner = Fqn(nameof(PerCallProbeOwner));
        // A type operand carries its defining assembly; a memberRef's declaringType is scoped by the sibling assembly.
        var delegateType = Fqn("System.Func`1");
        delegateType["args"] = new JsonArray(intType.DeepClone());
        var delegateHead = delegateType.DeepClone();
        delegateType["assembly"] = "System.Runtime";
        var bound = new JsonObject {
            ["k"] = "newBoundDelegate", ["funcType"] = delegateType.DeepClone(),
            ["ownerType"] = instanceOwner.DeepClone(), ["calleeOwner"] = instanceOwner.DeepClone(),
            ["method"] = "Read", ["sig"] = new JsonArray(), ["recv"] = new JsonObject {
                ["k"] = "new", ["type"] = instanceOwner.DeepClone(), ["localCtorIndex"] = 0,
                ["args"] = new JsonArray(), ["argTypes"] = new JsonArray(),
            },
            ["localMethodDefinitionSlot"] = 1,
            ["delegateCtorRef"] = new JsonObject {
                ["kind"] = "ctor", ["name"] = ".ctor", ["assembly"] = "System.Runtime",
                ["declaringType"] = delegateHead, ["genericArity"] = 0, ["callingConvention"] = "instance",
                ["returnType"] = Fqn("System.Void"),
                ["parameterTypes"] = new JsonArray(Fqn("System.Object"), Fqn("System.IntPtr")),
            },
        };
        var delegateFactory = Method("BindLocal", bound);
        delegateFactory["ret"] = delegateType;
        var localRead = Method("Read", new JsonObject {
            ["k"] = "const", ["type"] = intType.DeepClone(), ["value"] = new JsonObject { ["a"] = "i32", ["value"] = 34 },
        });
        localRead["static"] = false;
        localRead["localMethodDefinitionSlot"] = 1;
        var objectBody = Method("PlacedToString", new JsonObject {
            ["k"] = "const", ["type"] = stringType.DeepClone(),
            ["value"] = new JsonObject { ["a"] = "text", ["value"] = "selected slot" },
        });
        objectBody["ret"] = stringType.DeepClone();
        objectBody["static"] = false;
        objectBody["virtual"] = true;
        objectBody["requiresClrOverride"] = true;
        objectBody["clrOverrideRef"] = known["Object.ToString"]!.DeepClone();
        var root = new JsonObject {
            ["fileClass"] = "PerCallLink", ["fields"] = new JsonArray(),
            ["types"] = new JsonArray(new JsonObject {
                ["name"] = "PerCallProbeOverloads", ["kind"] = "class", ["vis"] = "public",
                ["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" }),
                ["base"] = Fqn("System.Object"), ["fields"] = new JsonArray(), ["interfaces"] = new JsonArray(),
                ["ctors"] = new JsonArray(), ["methods"] = new JsonArray(localDeclaration),
            }, new JsonObject {
                ["name"] = nameof(PerCallProbeOwner), ["kind"] = "class", ["vis"] = "public",
                ["base"] = Fqn("System.Object"), ["fields"] = new JsonArray(), ["interfaces"] = new JsonArray(),
                ["ctors"] = new JsonArray(new JsonObject {
                    ["vis"] = "public", ["params"] = new JsonArray(), ["body"] = new JsonArray(),
                    ["baseCtorRef"] = known["Object.ctor"]!.DeepClone(),
                }),
                ["methods"] = new JsonArray(localRead, objectBody),
            }),
            ["methods"] = new JsonArray(Method("SelectedGeneric", generic), Method("SelectedString", text), Method("SelectedLocal", local),
                Method("SelectedEcho", echo), delegateFactory),
            ["wellKnownRefs"] = known,
        };

        var (pass, diagnostic) = Emit("Bound", root);
        if (pass != 0) throw new Exception($"Explicitly selected methods were not linked: {diagnostic}");
        File.Copy(assembly.Location, Path.Combine(output, "Bound", Path.GetFileName(assembly.Location)), overwrite: true);
        var linked = Assembly.LoadFile(Path.GetFullPath(Path.Combine(output, "Bound", "Bound.dll"))).GetType("PerCallLink")!;
        if (!Equals(linked.GetMethod("SelectedGeneric")!.Invoke(null, null), 11)
            || !Equals(linked.GetMethod("SelectedString")!.Invoke(null, null), 22)
            || !Equals(linked.GetMethod("SelectedLocal")!.Invoke(null, null), 33)
            || !Equals(linked.GetMethod("SelectedEcho")!.Invoke(null, null), 55)
            || ((Func<int>)linked.GetMethod("BindLocal")!.Invoke(null, null)!)() != 34
            || Activator.CreateInstance(linked.Assembly.GetType(nameof(PerCallProbeOwner))!)!.ToString() != "selected slot")
            throw new Exception("The external overloads and local namesakes did not keep their selected definitions");

        // An override and an explicit base implementation can name the same slot.
        objectBody["clrBaseImpls"] = new JsonArray(new JsonObject {
            ["owner"] = Fqn("System.Object"), ["member"] = "ToString", ["arity"] = 0,
            ["params"] = new JsonArray(), ["ret"] = stringType.DeepClone(),
            ["memberRef"] = objectBody["clrOverrideRef"]!.DeepClone(),
        });
        var repeated = Emit("RepeatedSlot", root);
        if (repeated.Status != 0) throw new Exception("Same body and slot rejected: " + repeated.Diagnostic);
        var repeatedPath = Path.GetFullPath(Path.Combine(output, "RepeatedSlot", "RepeatedSlot.dll"));
        using (var pe = new PEReader(File.OpenRead(repeatedPath)))
        {
            var metadata = pe.GetMetadataReader();
            var type = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
                .Single(t => metadata.GetString(t.Name) == nameof(PerCallProbeOwner));
            if (type.GetMethodImplementations().Count != 1) throw new Exception("Repeated slot produced duplicate rows");
        }
        var repeatedType = Assembly.LoadFile(repeatedPath).GetType(nameof(PerCallProbeOwner))!;
        if (Activator.CreateInstance(repeatedType)!.ToString() != "selected slot")
            throw new Exception("The repeated override did not retain its selected body");
        var localDelegate = Fqn("SelectedDelegate");
        localDelegate["args"] = new JsonArray(intType.DeepClone());
        root["types"]!.AsArray().Add(new JsonObject {
            ["name"] = "SelectedDelegate", ["kind"] = "delegate", ["vis"] = "public",
            ["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" }),
            ["base"] = Fqn("System.MulticastDelegate"), ["fields"] = new JsonArray(), ["interfaces"] = new JsonArray(),
            ["ctors"] = new JsonArray(new JsonObject {
                ["vis"] = "public", ["body"] = new JsonArray(),
                ["params"] = new JsonArray(new JsonObject { ["name"] = "target", ["type"] = Fqn("System.Object") },
                    new JsonObject { ["name"] = "method", ["type"] = Fqn("System.UIntPtr") }),
            }),
            ["methods"] = new JsonArray(new JsonObject {
                ["name"] = "Invoke", ["vis"] = "public", ["static"] = false, ["override"] = false, ["virtual"] = true,
                ["params"] = new JsonArray(), ["ret"] = intType.DeepClone(), ["body"] = new JsonArray(),
            }),
        });
        delegateFactory["ret"] = localDelegate;
        bound["funcType"] = localDelegate.DeepClone();
        bound.Remove("delegateCtorRef");
        bound["localDelegateCtorIndex"] = 0;
        var (localPass, localDiagnostic) = Emit("LocalDelegate", root);
        if (localPass != 0) throw new Exception($"Local delegate construction failed: {localDiagnostic}");
        var localFactory = Assembly.LoadFile(Path.GetFullPath(Path.Combine(output, "LocalDelegate", "LocalDelegate.dll")))
            .GetType("PerCallLink")!.GetMethod("BindLocal")!;
        if (!Equals(((Delegate)localFactory.Invoke(null, null)!).DynamicInvoke(), 34))
            throw new Exception("The selected local delegate did not call the bound instance method");
        Console.WriteLine("PASS  explicit per-call link authority for closed generic overloads");

        (int Status, string Diagnostic) Emit(string name, JsonObject document)
        {
            Directory.CreateDirectory(output);
            var cirPath = Path.Combine(output, name + ".cir.json");
            File.WriteAllText(cirPath, document.ToJsonString());
            var process = new ProcessStartInfo("dotnet") { RedirectStandardError = true, UseShellExecute = false };
            foreach (var arg in new[] { emitter, Path.Combine(output, name), name,
                         "--compile-refs", $"{frameworkReferences};{assembly.Location}", cirPath })
                process.ArgumentList.Add(arg);
            using var child = Process.Start(process)!;
            var log = child.StandardError.ReadToEnd();
            child.WaitForExit();
            return (child.ExitCode, log);
        }
    }

    static JsonObject Fqn(string name) => new() { ["t"] = "fqn", ["name"] = name };
}
