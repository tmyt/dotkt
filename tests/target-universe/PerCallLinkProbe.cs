using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;

// Two different open MethodDefs have the same closed argument type.
public static class PerCallProbeOverloads<T>
{
    public static int Pick(T value) => 11;
    public static int Pick(string value) => 22;
}

public sealed class PerCallProbeOwner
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
        var delegateType = Fqn("System.Func`1");
        delegateType["args"] = new JsonArray(intType.DeepClone());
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
                ["declaringType"] = delegateType.DeepClone(), ["genericArity"] = 0, ["callingConvention"] = "instance",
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
                ["methods"] = new JsonArray(localRead),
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
            || ((Func<int>)linked.GetMethod("BindLocal")!.Invoke(null, null)!)() != 34)
            throw new Exception("The external overloads and local namesakes did not keep their selected definitions");

        // Type-argument counts equal the selected definition's generic arity, for the method and its declarer alike.
        echo.Remove("typeArgs");
        RequireRejection("GenericWithoutArguments", "SelectedEcho", "carries 0 method type argument(s)");
        echo["typeArgs"] = new JsonArray(stringType.DeepClone(), stringType.DeepClone());
        RequireRejection("GenericExtraArguments", "SelectedEcho", "carries 2 method type argument(s)");
        echo["typeArgs"] = new JsonArray(stringType.DeepClone());
        text["typeArgs"] = new JsonArray(stringType.DeepClone());
        RequireRejection("NonGenericWithArguments", "SelectedString", "carries 1 method type argument(s)");
        text.Remove("typeArgs");
        var declarer = generic["memberRef"]!["declaringType"]!.AsObject();
        declarer.Remove("args");
        RequireRejection("OpenDeclarer", "SelectedGeneric", "instantiates its declarer with 0 argument(s)");
        declarer["args"] = new JsonArray(stringType.DeepClone(), stringType.DeepClone());
        RequireRejection("OverAppliedDeclarer", "SelectedGeneric", "instantiates its declarer with 2 argument(s)");
        declarer["args"] = new JsonArray(stringType.DeepClone());
        var nonGenericDeclarer = echo["memberRef"]!["declaringType"]!.AsObject();
        nonGenericDeclarer["args"] = new JsonArray(stringType.DeepClone());
        RequireRejection("AppliedNonGenericDeclarer", "SelectedEcho", "instantiates its declarer with 1 argument(s)");
        nonGenericDeclarer.Remove("args");

        // An unscoped type that names both an emitted TypeDef and a referenced one is not a selection: the local
        // namesake must not win. Scoping it to the reference selects that reference exactly.
        var namesake = Method("Namesake", new JsonObject {
            ["k"] = "const", ["type"] = Fqn(nameof(PerCallProbeOwner)), ["value"] = new JsonObject { ["a"] = "null" },
        });
        namesake["ret"] = Fqn(nameof(PerCallProbeOwner));
        root["methods"]!.AsArray().Add(namesake);
        var (ambiguous, ambiguity) = Emit("UnscopedNamesake", root);
        if (ambiguous == 0 || !ambiguity.Contains($"unscoped CIR type '{nameof(PerCallProbeOwner)}'", StringComparison.Ordinal)
            || !ambiguity.Contains("names both a TypeDef emitted", StringComparison.Ordinal))
            throw new Exception($"UnscopedNamesake: the emitter did not reject an ambiguous unscoped type: {ambiguity}");
        namesake["ret"]!["assembly"] = assembly.GetName().Name;
        namesake["body"]![0]!["value"]!["type"]!["assembly"] = assembly.GetName().Name;
        var (scoped, scopedError) = Emit("ScopedNamesake", root);
        if (scoped != 0) throw new Exception($"ScopedNamesake: a scoped reference beside a local namesake was not linked: {scopedError}");
        var scopedReturn = Assembly.LoadFile(Path.GetFullPath(Path.Combine(output, "ScopedNamesake", "ScopedNamesake.dll")))
            .GetType("PerCallLink")!.GetMethod("Namesake")!.ReturnType;
        if (scopedReturn.Assembly.GetName().Name != assembly.GetName().Name)
            throw new Exception($"ScopedNamesake: the return type bound to {scopedReturn.AssemblyQualifiedName}");
        root["methods"]!.AsArray().Remove(namesake);

        bound["calleeOwner"]!["assembly"] = assembly.GetName().Name;
        RequireRejection("ConflictingDelegate", "BindLocal", "mismatches required calleeOwner");
        bound["calleeOwner"] = instanceOwner.DeepClone();

        text.Remove("memberRef");
        text["owner"] = owner.DeepClone();
        text["owner"]!["assembly"] = assembly.GetName().Name;
        text["sig"] = new JsonArray(stringType.DeepClone());
        RequireRejection("Unbound", "SelectedString", "the selected callStatic method has no resolved member reference");
        Console.WriteLine("PASS  explicit per-call link authority for closed generic overloads");

        void RequireRejection(string name, string site, string reason)
        {
            var (reject, error) = Emit(name, root);
            if (reject == 0 || !error.Contains("PerCallLink." + site, StringComparison.Ordinal)
                || !error.Contains(reason, StringComparison.Ordinal))
                throw new Exception($"{name}: the emitter did not reject the inconsistent operand: {error}");
        }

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
