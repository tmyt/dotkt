using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;

public class FieldLinkProbeOwner
{
    public static int Value = 44;
}

static class FieldLinkProbe
{
    internal static void Run(string emitter, string frameworkReferences, string template, string output)
    {
        var reference = typeof(FieldLinkProbeOwner).Assembly;
        var scope = reference.GetName().Name!;
        var owner = nameof(FieldLinkProbeOwner);
        const string derived = "FieldLinkProbeDerived";
        var integer = Type("System.Int32");
        var wellKnown = JsonNode.Parse(File.ReadAllText(template))!["wellKnownRefs"]!.DeepClone();
        var referenceField = new JsonObject {
            ["kind"] = "field", ["assembly"] = scope, ["declaringType"] = Type(owner), ["name"] = "Value",
            ["genericArity"] = 0, ["returnType"] = integer.DeepClone(), ["parameterTypes"] = new JsonArray(),
            ["callingConvention"] = "static",
        };

        JsonObject Read(JsonObject type, bool selected = false)
        {
            var node = new JsonObject { ["k"] = "staticField", ["ownerType"] = type, ["name"] = "Value" };
            if (selected) node["fieldRef"] = referenceField.DeepClone();
            return node;
        }

        JsonObject Ret(JsonObject expression) => new() { ["k"] = "return", ["value"] = expression };
        JsonObject Method(string name, JsonObject statement, JsonObject? result = null) => new() {
            ["name"] = name, ["static"] = true, ["vis"] = "public", ["override"] = false, ["virtual"] = false,
            ["params"] = new JsonArray(), ["ret"] = result ?? integer.DeepClone(), ["body"] = new JsonArray(statement),
        };
        JsonObject Declaration(string name, JsonObject parent, params JsonNode[] fields) => new() {
            ["name"] = name, ["kind"] = "class", ["vis"] = "public", ["base"] = parent,
            ["fields"] = new JsonArray(fields), ["interfaces"] = new JsonArray(),
            ["ctors"] = new JsonArray(), ["methods"] = new JsonArray(),
        };
        var methods = new JsonArray(Method("FromReference", Ret(Read(Type(owner, scope), selected: true))),
            Method("FromLocal", Ret(Read(Type(owner)))),
            Method("FromOutputScope", Ret(Read(Type(owner, "FieldLinks")))),
            Method("ThroughReferencedBase", Ret(Read(Type(derived), selected: true))),
            Method("ThroughEmittedBase", Ret(Read(Type("LocalFieldDerived")))));
        var genericBase = Declaration("LocalFieldBase", Type("System.Object"), new JsonObject {
            ["name"] = "Value", ["static"] = true, ["vis"] = "public",
            ["type"] = new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 0 },
        });
        genericBase["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" });
        var baseApplication = Type("LocalFieldBase`1", "FieldLinks");
        baseApplication["args"] = new JsonArray(integer.DeepClone());
        var root = new JsonObject {
            ["fileClass"] = "FieldLinks", ["fields"] = new JsonArray(), ["wellKnownRefs"] = wellKnown,
            ["types"] = new JsonArray(Declaration(owner, Type("System.Object"), new JsonObject {
                ["name"] = "Value", ["static"] = true, ["vis"] = "public", ["type"] = integer.DeepClone(),
            }), Declaration(derived, Type(owner, scope)), genericBase, Declaration("LocalFieldDerived", baseApplication)),
            ["methods"] = methods,
        };
        var (status, log) = Emit("FieldLinks");
        if (status != 0) throw new Exception($"Selected field operands did not emit: {log}");
        var directory = Path.Combine(output, "FieldLinks");
        File.Copy(reference.Location, Path.Combine(directory, Path.GetFileName(reference.Location)), overwrite: true);
        var linked = Assembly.LoadFile(Path.GetFullPath(Path.Combine(directory, "FieldLinks.dll"))).GetType("FieldLinks")!;
        var baseField = linked.Assembly.GetType("LocalFieldBase`1")!.MakeGenericType(typeof(int)).GetField("Value")!;
        baseField.SetValue(null, 53);
        foreach (var (name, value) in new[] { ("FromReference", 44), ("FromLocal", 0), ("FromOutputScope", 0),
                     ("ThroughReferencedBase", 44), ("ThroughEmittedBase", 53) })
            if (!Equals(linked.GetMethod(name)!.Invoke(null, null), value))
                throw new Exception($"{name} linked to the wrong field");

        Reject(Method("UnboundRead", Ret(Read(Type(owner, scope)))));
        Reject(Method("UnboundBase", Ret(Read(Type(derived)))));
        Reject(Method("UnboundWrite", new JsonObject {
            ["k"] = "exprStmt", ["expr"] = new JsonObject {
                ["k"] = "staticFieldSet", ["ownerType"] = Type(owner, scope), ["name"] = "Value",
                ["value"] = new JsonObject { ["k"] = "const", ["type"] = integer.DeepClone(),
                    ["value"] = new JsonObject { ["a"] = "i32", ["value"] = 17 } },
            },
        }, Type("System.Void")));
        Reject(Method("UnboundAddress", Ret(new JsonObject { ["k"] = "byrefOf", ["inner"] = Read(Type(owner, scope)) }),
            new JsonObject { ["t"] = "byRef", ["of"] = integer.DeepClone() }));
        Console.WriteLine("PASS  field operands keep the selected owner and assembly");

        void Reject(JsonObject method)
        {
            var site = method["name"]!.GetValue<string>();
            methods.Add(method);
            // Keep the successful output-scoped control valid in these separate invocations.
            methods[2]!["body"]![0]!["value"]!["ownerType"]!["assembly"] = site;
            baseApplication["assembly"] = site;
            var (code, error) = Emit(site);
            methods.RemoveAt(methods.Count - 1);
            if (code == 0 || !error.Contains("FieldLinks." + site, StringComparison.Ordinal)
                || !error.Contains("requires its own resolved field reference", StringComparison.Ordinal))
                throw new Exception($"{site}: the emitter did not reject the unbound operand: {error}");
        }

        (int Status, string Diagnostic) Emit(string name)
        {
            Directory.CreateDirectory(output);
            var cir = Path.Combine(output, name + ".cir.json");
            File.WriteAllText(cir, root.ToJsonString());
            var process = new ProcessStartInfo("dotnet") { RedirectStandardError = true, UseShellExecute = false };
            foreach (var argument in new[] { emitter, Path.Combine(output, name), name,
                         "--compile-refs", $"{frameworkReferences};{reference.Location}", cir })
                process.ArgumentList.Add(argument);
            using var child = Process.Start(process)!;
            var log = child.StandardError.ReadToEnd();
            child.WaitForExit();
            return (child.ExitCode, log);
        }
    }

    static JsonObject Type(string name, string? scope = null)
    {
        var type = new JsonObject { ["t"] = "fqn", ["name"] = name };
        if (scope != null) type["assembly"] = scope;
        return type;
    }
}
