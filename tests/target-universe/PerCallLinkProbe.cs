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

        const string conflict = "does not target the selected constructed type";
        var entries = root["methods"]!.AsArray();
        var variable = new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 0 };
        var nullable = Fqn("System.Nullable`1");
        nullable["args"] = new JsonArray(Fqn("System.Int64"));
        var wrap = new JsonObject {
            ["k"] = "nullableWrap", ["elem"] = intType.DeepClone(),
            ["e"] = localRead["body"]![0]!["value"]!.DeepClone(),
            ["ctorRef"] = new JsonObject {
                ["kind"] = "ctor", ["name"] = ".ctor", ["assembly"] = "System.Runtime",
                ["declaringType"] = nullable, ["genericArity"] = 0, ["callingConvention"] = "instance",
                ["returnType"] = Fqn("System.Void"), ["parameterTypes"] = new JsonArray(variable),
            },
        };
        entries.Add(Method("WrongWrap", wrap));
        RequireRejection("WrongWrap", "WrongWrap", conflict);
        wrap["k"] = "safeCastValue";
        RequireRejection("WrongCast", "WrongWrap", conflict);
        entries.RemoveAt(entries.Count - 1);

        var reader = Fqn(typeof(IPerCallReader<>).FullName!);
        reader["args"] = new JsonArray(stringType.DeepClone());
        var iface = reader.DeepClone();
        iface["assembly"] = assembly.GetName().Name;
        iface["args"]![0] = intType.DeepClone();
        entries.Add(Method("Dispatch", new JsonObject {
            ["k"] = "constrainedCall", ["iface"] = iface, ["method"] = "Read",
            ["recvType"] = intType.DeepClone(), ["recv"] = wrap["e"]!.DeepClone(), ["args"] = new JsonArray(),
            ["memberRef"] = new JsonObject {
                ["kind"] = "method", ["name"] = "Read", ["assembly"] = assembly.GetName().Name,
                ["declaringType"] = reader, ["genericArity"] = 0, ["callingConvention"] = "instance",
                ["returnType"] = intType.DeepClone(), ["parameterTypes"] = new JsonArray(),
            },
        }));
        RequireRejection("WrongInterface", "Dispatch", conflict);
        entries.RemoveAt(entries.Count - 1);

        // Local and imported TypeDefs deliberately share a name.
        var attr = Fqn(nameof(PerCallProbeOwner));
        var ctor = known["Object.ctor"]!.DeepClone();
        ctor["assembly"] = assembly.GetName().Name;
        ctor["declaringType"] = attr.DeepClone();
        root["types"]![0]!["attrs"] = new JsonArray(new JsonObject {
            ["attr"] = attr, ["args"] = new JsonArray(), ["argTypes"] = new JsonArray(),
            ["attrExternal"] = true, ["memberRef"] = ctor,
        });
        RequireRejection("WrongAttribute", null, conflict);
        root["types"]![0]!.AsObject().Remove("attrs");

        objectBody["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" });
        RequireRejection("GenericOverrideBody", null, "MethodImpl body PerCallProbeOwner.PlacedToString declares generic arity 1");
        objectBody.Remove("typeParams");
        objectBody.Remove("requiresClrOverride");
        RequireRejection("UnwiredOverride", null, "has a selected reference without requiresClrOverride");
        var objectSlot = objectBody["clrOverrideRef"]!.DeepClone();
        objectBody.Remove("clrOverrideRef");
        objectBody["clrBaseImpls"] = new JsonArray(new JsonObject {
            ["owner"] = Fqn("System.Object"), ["member"] = "ToString", ["arity"] = 1,
            ["params"] = new JsonArray(), ["ret"] = stringType.DeepClone(), ["memberRef"] = objectSlot.DeepClone(),
        });
        RequireRejection("WrongBaseImplArity", null, "base MethodImpl descriptor arity does not match its body");
        var descriptor = objectBody["clrBaseImpls"]![0]!;
        descriptor["arity"] = 0;
        descriptor["member"] = "Other";
        RequireRejection("WrongBaseSlot", null, "disagrees with its selected reference");
        descriptor["member"] = "ToString";
        objectBody["requiresClrOverride"] = true;
        objectBody["clrOverrideRef"] = objectSlot.DeepClone();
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
        var otherBody = objectBody.DeepClone().AsObject();
        otherBody.Remove("clrBaseImpls");
        otherBody["name"] = "OtherBody";
        var methods = root["types"]![1]!["methods"]!.AsArray();
        methods.Add(otherBody);
        RequireRejection("ConflictingSlot", null, "distinct bodies implement the same");
        methods.RemoveAt(methods.Count - 1);
        objectBody.Remove("clrBaseImpls");
        objectBody["clrOverrideRef"]!["declaringType"] = Fqn("System.Exception");
        RequireRejection("UnrelatedOverride", null, "not on the selected inheritance path");
        objectBody["clrOverrideRef"] = objectSlot;
        objectBody["ret"] = intType.DeepClone();
        RequireRejection("WrongOverrideBody", null, "does not match");
        objectBody["ret"] = stringType.DeepClone();

        var selectedEcho = echo["memberRef"]!;
        echo["k"] = "clrGenericStatic";
        echo.Remove("method");
        echo.Remove("ret");
        echo["memberRef"] = objectSlot.DeepClone();
        RequireRejection("InstanceAsGenericStatic", "SelectedEcho", "'clrGenericStatic' must carry exactly one selected declaration link");
        echo["memberRef"] = selectedEcho;
        echo["k"] = "callStatic";
        echo["method"] = "Echo";
        echo["ret"] = intType.DeepClone();

        delegateHead["args"]![0] = stringType.DeepClone();
        RequireRejection("WrongDelegateApplication", "BindLocal", "does not match the selected delegate constructor");
        var vector = new JsonObject { ["t"] = "array", ["elem"] = intType.DeepClone() };
        bound["funcType"]!["args"]![0] = vector;
        delegateHead["args"]![0] = vector.DeepClone();
        delegateHead["args"]![0]!["rank"] = 1;
        RequireRejection("WrongDelegateArrayShape", "BindLocal", "does not match the selected delegate constructor");
        bound["funcType"]!["args"]![0] = intType.DeepClone();
        delegateHead["args"]![0] = intType.DeepClone();

        var genericFactory = delegateFactory.DeepClone();
        genericFactory["typeParams"] = new JsonArray(new JsonObject { ["name"] = "U" });
        var genericCreation = genericFactory["body"]![0]!["value"]!;
        genericCreation["funcType"]!["args"]![0] = new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 0 };
        genericCreation["delegateCtorRef"]!["declaringType"]!["args"]![0] =
            new JsonObject { ["t"] = "tv", ["scope"] = "method", ["i"] = 0 };
        var genericMethods = root["types"]![0]!["methods"]!.AsArray();
        genericMethods.Add(genericFactory);
        RequireRejection("WrongDelegateFrame", null, "does not match the selected delegate constructor");
        genericMethods.Remove(genericFactory);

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
        bound["delegateCtorRef"] = text["memberRef"]!.DeepClone();
        RequireRejection("MethodAsDelegateCtor", "BindLocal", "'newBoundDelegate' must carry exactly one selected declaration link");
        bound.Remove("delegateCtorRef");
        bound["localDelegateCtorIndex"] = 0;
        var (localPass, localDiagnostic) = Emit("LocalDelegate", root);
        if (localPass != 0) throw new Exception($"Local delegate construction failed: {localDiagnostic}");
        var localFactory = Assembly.LoadFile(Path.GetFullPath(Path.Combine(output, "LocalDelegate", "LocalDelegate.dll")))
            .GetType("PerCallLink")!.GetMethod("BindLocal")!;
        if (!Equals(((Delegate)localFactory.Invoke(null, null)!).DynamicInvoke(), 34))
            throw new Exception("The selected local delegate did not call the bound instance method");
        var pointer = root["types"]![2]!["ctors"]![0]!["params"]![1]!;
        pointer["type"] = intType.DeepClone();
        RequireRejection("WrongDelegateSignature", null, "a delegate constructor must take (object, native int)");
        pointer["type"] = Fqn("System.UIntPtr");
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

        bound["funcType"]!["assembly"] = "UnclosedLocalDelegate";
        bound["funcType"]!.AsObject().Remove("args");
        RequireRejection("UnclosedLocalDelegate", "BindLocal", "local delegate 'SelectedDelegate' carries 0 type argument(s)");
        bound["funcType"] = localDelegate.DeepClone();

        bound["calleeOwner"]!["assembly"] = assembly.GetName().Name;
        RequireRejection("ConflictingDelegate", "BindLocal", "mismatches required calleeOwner");
        bound["calleeOwner"] = instanceOwner.DeepClone();

        var selectedOwner = root["types"]![1]!.AsObject();
        selectedOwner["properties"] = new JsonArray(new JsonObject {
            ["name"] = "WrongType", ["type"] = stringType.DeepClone(), ["getSlot"] = 1,
        });
        RequireRejection("WrongAccessor", null, "inconsistent accessor signatures");
        selectedOwner.Remove("properties");

        text["k"] = "callInstance";
        text["ownerType"] = owner.DeepClone();
        text["recv"] = text["args"]![0]!.DeepClone();
        RequireRejection("StaticAsInstance", "SelectedString", "'callInstance' must carry exactly one selected declaration link");
        text.Remove("recv");
        text.Remove("ownerType");
        text["k"] = "callStatic";
        text.Remove("memberRef");
        text["owner"] = owner.DeepClone();
        text["owner"]!["assembly"] = assembly.GetName().Name;
        text["sig"] = new JsonArray(stringType.DeepClone());
        RequireRejection("Unbound", "SelectedString", "'callStatic' must carry exactly one selected declaration link");
        Console.WriteLine("PASS  explicit per-call link authority for closed generic overloads");

        void RequireRejection(string name, string? site, string reason)
        {
            var (reject, error) = Emit(name, root);
            if (reject == 0 || (site != null && !error.Contains("PerCallLink." + site, StringComparison.Ordinal))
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
