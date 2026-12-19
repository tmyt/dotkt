using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;

public class FieldLinkProbeOwner
{
    public static int Value = 44;
    public int InstanceValue = 42;
}

public class FieldLinkProbeExternal<T>
{
    public static int Shared;
    public T Value = default!;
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
            ["genericArity"] = 0, ["returnType"] = integer.DeepClone(),
        };

        JsonObject Read(JsonObject type, bool selected = false, int? localSlot = null)
        {
            var node = new JsonObject { ["k"] = "staticField", ["ownerType"] = type, ["name"] = "Value" };
            if (selected) node["fieldRef"] = referenceField.DeepClone();
            if (localSlot.HasValue) node["localFieldDefinitionSlot"] = localSlot.Value;
            return node;
        }

        JsonObject Literal(int value) => new() {
            ["k"] = "const", ["type"] = integer.DeepClone(), ["value"] = new JsonObject { ["a"] = "i32", ["value"] = value },
        };
        JsonObject Discard(JsonObject expression) => new() { ["k"] = "exprStmt", ["expr"] = expression };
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
        const int localSlot = 11, baseSlot = 19, derivedSlot = 23, instanceSlot = 25;
        var baseUse = Type("LocalFieldBase");
        baseUse["args"] = new JsonArray(integer.DeepClone());
        var methods = new JsonArray(Method("FromReference", Ret(Read(Type(owner, scope), selected: true))),
            Method("FromLocal", Ret(Read(Type(owner), localSlot: localSlot))),
            Method("FromOutputScope", Ret(Read(Type(owner, "FieldLinks"), localSlot: localSlot))),
            Method("ThroughReferencedBase", Ret(Read(Type(derived), selected: true))),
            Method("ThroughEmittedBase", Ret(Read((JsonObject)baseUse.DeepClone(), localSlot: baseSlot))),
            Method("FromDerived", Ret(Read(Type("LocalFieldDerived"), localSlot: derivedSlot))));
        methods.Add(Method("WriteBase", Discard(new JsonObject {
            ["k"] = "staticFieldSet", ["ownerType"] = baseUse.DeepClone(), ["name"] = "Value",
            ["localFieldDefinitionSlot"] = baseSlot, ["value"] = Literal(61),
        }), Type("System.Void")));
        methods.Add(Method("WriteBaseByRef", Discard(new JsonObject {
            ["k"] = "byrefStore", ["elem"] = integer.DeepClone(), ["value"] = Literal(72),
            ["ptr"] = new JsonObject { ["k"] = "byrefOf", ["inner"] = Read((JsonObject)baseUse.DeepClone(), localSlot: baseSlot) },
        }), Type("System.Void")));
        var openField = typeof(FieldLinkProbeExternal<>).GetField("Value")!;
        var declaring = Type(openField.DeclaringType!.FullName!);
        var slot = new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 0 };
        declaring["args"] = new JsonArray(slot.DeepClone());
        var openFieldToken = new JsonObject {
            ["k"] = "fieldInfo",
            ["memberRef"] = new JsonObject {
                ["kind"] = "field", ["assembly"] = scope, ["declaringType"] = declaring,
                ["name"] = openField.Name, ["genericArity"] = 0, ["returnType"] = slot,
            },
            ["fromHandleRef"] = new JsonObject {
                ["kind"] = "method", ["assembly"] = "System.Runtime",
                ["declaringType"] = Type("System.Reflection.FieldInfo"), ["name"] = "GetFieldFromHandle",
                ["genericArity"] = 0, ["callingConvention"] = "static", ["returnType"] = Type("System.Reflection.FieldInfo", "System.Runtime"),
                ["parameterTypes"] = new JsonArray(Type("System.RuntimeFieldHandle", "System.Runtime"),
                    Type("System.RuntimeTypeHandle", "System.Runtime")),
            },
        };
        const string readOpenField = "ReadOpenField", readOpenFieldGeneric = "ReadOpenFieldGeneric";
        methods.Add(Method(readOpenField, Ret((JsonObject)openFieldToken.DeepClone()), Type("System.Reflection.FieldInfo", "System.Runtime")));
        var genericCaller = Method(readOpenFieldGeneric, Ret(openFieldToken), Type("System.Reflection.FieldInfo", "System.Runtime"));
        genericCaller["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" });
        methods.Add(genericCaller);
        methods.Add(Method("ReadClosedField", Ret(new JsonObject {
            ["k"] = "fieldInfo", ["owner"] = baseUse.DeepClone(), ["localFieldDefinitionSlot"] = baseSlot,
            ["fieldType"] = integer.DeepClone(), ["fromHandleRef"] = openFieldToken["fromHandleRef"]!.DeepClone(),
        }), Type("System.Reflection.FieldInfo", "System.Runtime")));
        var genericBase = Declaration("LocalFieldBase", Type("System.Object"), new JsonObject {
            ["name"] = "Value", ["static"] = true, ["vis"] = "public",
            ["type"] = new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 0 },
            ["localFieldDefinitionSlot"] = baseSlot,
        });
        genericBase["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" });
        var baseApplication = Type("LocalFieldBase`1", "FieldLinks");
        baseApplication["args"] = new JsonArray(integer.DeepClone());
        var root = new JsonObject {
            ["fileClass"] = "FieldLinks", ["fields"] = new JsonArray(), ["wellKnownRefs"] = wellKnown,
            ["types"] = new JsonArray(Declaration(owner, Type("System.Object"), new JsonObject {
                ["name"] = "Value", ["static"] = true, ["vis"] = "public", ["type"] = integer.DeepClone(),
                ["localFieldDefinitionSlot"] = localSlot,
            }), Declaration(derived, Type(owner, scope)), genericBase,
            Declaration("LocalFieldDerived", baseApplication, new JsonObject {
                ["name"] = "Value", ["static"] = true, ["vis"] = "public", ["type"] = integer.DeepClone(),
                ["localFieldDefinitionSlot"] = derivedSlot,
            }, new JsonObject {
                ["name"] = "Instance", ["static"] = false, ["vis"] = "public", ["type"] = integer.DeepClone(),
                ["localFieldDefinitionSlot"] = instanceSlot,
            })),
            ["methods"] = methods,
        };
        var (status, log) = Emit("FieldLinks");
        if (status != 0) throw new Exception($"Selected field operands did not emit: {log}");
        var directory = Path.Combine(output, "FieldLinks");
        File.Copy(reference.Location, Path.Combine(directory, Path.GetFileName(reference.Location)), overwrite: true);
        var artifact = Path.GetFullPath(Path.Combine(directory, "FieldLinks.dll"));
        var linked = Assembly.LoadFile(artifact).GetType("FieldLinks")!;
        var baseField = linked.Assembly.GetType("LocalFieldBase`1")!.MakeGenericType(typeof(int)).GetField("Value")!;
        var derivedField = linked.Assembly.GetType("LocalFieldDerived")!.GetField("Value", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)!;
        baseField.SetValue(null, 53);
        derivedField.SetValue(null, 81);
        foreach (var (name, value) in new[] { ("FromReference", 44), ("FromLocal", 0), ("FromOutputScope", 0),
                     ("ThroughReferencedBase", 44), ("ThroughEmittedBase", 53), ("FromDerived", 81) })
            if (!Equals(linked.GetMethod(name)!.Invoke(null, null), value))
                throw new Exception($"{name} linked to the wrong field");
        foreach (var (method, expected) in new[] { ("WriteBase", 61), ("WriteBaseByRef", 72) })
        {
            linked.GetMethod(method)!.Invoke(null, null);
            if (!Equals(baseField.GetValue(null), expected) || !Equals(derivedField.GetValue(null), 81))
                throw new Exception($"{method} did not update only the selected base storage");
        }
        if (linked.GetMethod("ReadClosedField")!.Invoke(null, null) is not FieldInfo closedField
            || closedField.DeclaringType != baseField.DeclaringType || !closedField.HasSameMetadataDefinitionAs(baseField))
            throw new Exception("The closed field token did not retain the selected FieldDef and declaring application");
        foreach (var caller in new[] { linked.GetMethod(readOpenField)!, linked.GetMethod(readOpenFieldGeneric)!.MakeGenericMethod(typeof(string)) })
            if (caller.Invoke(null, null) is not FieldInfo resolved
                || resolved.DeclaringType != openField.DeclaringType || !resolved.HasSameMetadataDefinitionAs(openField))
                throw new Exception($"{caller.Name} did not return the selected open field");
        RequireOpenFieldTokens(artifact, openField, scope, readOpenField, readOpenFieldGeneric);

        Reject(Method("UnboundRead", Ret(Read(Type(owner, scope)))));
        var applied = Type(typeof(FieldLinkProbeExternal<>).FullName!, scope);
        applied["args"] = new JsonArray(integer.DeepClone());
        var conflict = Read(applied, selected: true);
        var other = Type(typeof(FieldLinkProbeExternal<>).FullName!);
        other["args"] = new JsonArray(Type("System.String"));
        conflict["name"] = "Shared";
        conflict["fieldRef"]!["name"] = "Shared";
        conflict["fieldRef"]!["declaringType"] = other;
        Reject(Method("WrongExternalApplication", Ret(conflict)), "does not target the selected constructed type");
        var projected = new JsonObject {
            ["k"] = "clrPropGet", ["type"] = applied.DeepClone(), ["static"] = true, ["member"] = "field",
            ["memberRef"] = conflict["fieldRef"]!.DeepClone(),
        };
        Reject(Method("WrongProjectedApplication", Ret(projected)), "does not target the selected constructed type");
        Reject(Method("UnboundBase", Ret(Read(Type(derived)))));
        Reject(Method("UnboundLocal", Ret(Read(Type("LocalFieldDerived")))));
        Reject(Method("ConflictingSelection", Ret(Read(Type(owner), selected: true, localSlot: localSlot))));
        Reject(Method("WrongDeclaringApplication", Ret(Read(Type("LocalFieldDerived"), localSlot: baseSlot))), "declaring application");
        Reject(Method("OpenDeclaringApplication", Ret(Read(Type("LocalFieldBase"), localSlot: baseSlot))), "declaring application");
        Reject(Method("UnknownSlot", Ret(Read(Type(owner), localSlot: 9499))), "unknown local FieldDef slot");
        Reject(Method("WrongStaticness", Ret(Read(Type("LocalFieldDerived"), localSlot: instanceSlot))), "staticness");
        var instanceRef = referenceField.DeepClone();
        instanceRef["name"] = nameof(FieldLinkProbeOwner.InstanceValue);
        Reject(Method("WrongExternalStaticness", Ret(new JsonObject {
            ["k"] = "clrStaticField", ["fieldRef"] = instanceRef,
        })), "staticness");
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

        void Reject(JsonObject method, string expected = "must carry exactly one selected declaration link")
        {
            var site = method["name"]!.GetValue<string>();
            methods.Add(method);
            // Keep the successful output-scoped control valid in these separate invocations.
            methods[2]!["body"]![0]!["value"]!["ownerType"]!["assembly"] = site;
            baseApplication["assembly"] = site;
            var (code, error) = Emit(site);
            methods.RemoveAt(methods.Count - 1);
            if (code == 0 || !error.Contains("FieldLinks." + site, StringComparison.Ordinal)
                || !error.Contains(expected, StringComparison.Ordinal))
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

    static void RequireOpenFieldTokens(string path, FieldInfo field, string scope, params string[] callers)
    {
        using var image = new PEReader(File.OpenRead(path));
        var metadata = image.GetMetadataReader();
        foreach (var caller in callers)
        {
            var method = metadata.MethodDefinitions.Select(metadata.GetMethodDefinition)
                .Single(row => metadata.GetString(row.Name) == caller);
            var il = image.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
            var start = Array.FindIndex(il, opcode => opcode != OpCodes.Nop.Value);
            if (start < 0 || il[start] != OpCodes.Ldtoken.Value)
                throw new Exception($"{caller} does not load a field token");
            var token = MetadataTokens.EntityHandle(BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(start + 1)));
            if (token.Kind != HandleKind.MemberReference)
                throw new Exception($"{caller} does not reference an external field");
            var member = metadata.GetMemberReference((MemberReferenceHandle)token);
            if (member.Parent.Kind != HandleKind.TypeReference || metadata.GetString(member.Name) != field.Name
                || !metadata.GetBlobBytes(member.Signature).AsSpan().SequenceEqual(new byte[] { 0x06, 0x13, 0x00 }))
                throw new Exception($"{caller} must load the selected FieldDef on an open TypeRef, not a caller-relative TypeSpec");
            var owner = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
            if (metadata.GetString(owner.Name) != field.DeclaringType!.Name
                || owner.ResolutionScope.Kind != HandleKind.AssemblyReference
                || metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)owner.ResolutionScope).Name) != scope)
                throw new Exception($"{caller} lost the defining TypeRef's scope");
        }
    }

    static JsonObject Type(string name, string? scope = null)
    {
        var type = new JsonObject { ["t"] = "fqn", ["name"] = name };
        if (scope != null) type["assembly"] = scope;
        return type;
    }
}
