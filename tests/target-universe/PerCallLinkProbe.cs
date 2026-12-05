using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;

// Two different open MethodDefs have the same closed argument type.
public static class PerCallProbeOverloads<T>
{
    public static int Pick(T value) => 11;
    public static int Pick(string value) => 22;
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
        var text = Call(stringType.DeepClone());
        var localOwner = Fqn("PerCallProbeOverloads");
        localOwner["args"] = new JsonArray(stringType.DeepClone());
        var local = Call(stringType.DeepClone());
        local.Remove("memberRef");
        local["owner"] = localOwner;
        local["sig"] = new JsonArray(stringType.DeepClone());
        var localDeclaration = Method("Pick", new JsonObject {
            ["k"] = "const", ["type"] = intType.DeepClone(),
            ["value"] = new JsonObject { ["a"] = "i32", ["value"] = 33 },
        });
        localDeclaration["params"] = new JsonArray(new JsonObject {
            ["name"] = "value", ["type"] = stringType.DeepClone(),
        });
        var root = new JsonObject {
            ["fileClass"] = "PerCallLink", ["fields"] = new JsonArray(),
            ["types"] = new JsonArray(new JsonObject {
                ["name"] = "PerCallProbeOverloads", ["kind"] = "class", ["vis"] = "public",
                ["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" }),
                ["base"] = Fqn("System.Object"), ["fields"] = new JsonArray(), ["interfaces"] = new JsonArray(),
                ["ctors"] = new JsonArray(), ["methods"] = new JsonArray(localDeclaration),
            }),
            ["methods"] = new JsonArray(Method("SelectedGeneric", generic), Method("SelectedString", text), Method("SelectedLocal", local)),
            ["wellKnownRefs"] = JsonNode.Parse(File.ReadAllText(template))!["wellKnownRefs"]!.DeepClone(),
        };

        var (pass, diagnostic) = Emit("Bound", root);
        if (pass != 0) throw new Exception($"Explicitly selected methods were not linked: {diagnostic}");
        var linked = Assembly.LoadFile(Path.GetFullPath(Path.Combine(output, "Bound", "Bound.dll"))).GetType("PerCallLink")!;
        if (!Equals(linked.GetMethod("SelectedGeneric")!.Invoke(null, null), 11)
            || !Equals(linked.GetMethod("SelectedString")!.Invoke(null, null), 22)
            || !Equals(linked.GetMethod("SelectedLocal")!.Invoke(null, null), 33))
            throw new Exception("The two external methods and the local namesake did not keep their selected signatures");

        text.Remove("memberRef");
        text["owner"] = owner.DeepClone();
        text["owner"]!["assembly"] = assembly.GetName().Name;
        text["sig"] = new JsonArray(stringType.DeepClone());
        var (reject, error) = Emit("Unbound", root);
        if (reject == 0 || !error.Contains("PerCallLink.SelectedString", StringComparison.Ordinal)
            || !error.Contains("requires its own resolved memberRef", StringComparison.Ordinal))
            throw new Exception($"A preceding MemberRef must not authorize this unbound call: {error}");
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
