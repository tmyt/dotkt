using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;

if (args[0] == "consumer")
{
    var input = JsonNode.Parse(File.ReadAllText(args[1]))!;
    var targets = input["types"]!.AsArray().Single(type => type!["name"]!.GetValue<string>() == "OrderedMethods")!["methods"]!.AsArray();
    var calls = new JsonArray();
    for (var i = 0; i < targets.Count; i++)
    {
        var target = targets[i]!;
        var name = "CallOrdered" + i;
        var caller = input["methods"]!.AsArray().Single(method => method!["name"]!.GetValue<string>() == name)!.DeepClone();
        var expression = caller["body"]![0]!["value"]!.AsObject();
        expression.Remove("localMethodDefinitionSlot");
        var owner = new JsonObject { ["t"] = "fqn", ["name"] = "OrderedMethods`1", ["assembly"] = "SignatureEmission",
            ["args"] = new JsonArray(Named("System.Int32")) };
        expression["owner"] = owner.DeepClone();
        expression["calleeOwner"] = owner.DeepClone();
        expression["memberRef"] = new JsonObject {
            ["kind"] = "method", ["assembly"] = "SignatureEmission",
            ["declaringType"] = owner,
            ["name"] = target["name"]!.DeepClone(), ["genericArity"] = 1, ["callingConvention"] = "static",
            ["returnType"] = target["ret"]!.DeepClone(),
            ["parameterTypes"] = new JsonArray(target["params"]!.AsArray().Select(parameter => parameter!["type"]!.DeepClone()).ToArray()),
        };
        calls.Add(caller);
    }
    var types = input["types"]!.AsArray();
    var externalOverride = types.Single(type => type!["name"]!.GetValue<string>() == "ChooseSecond")!.DeepClone();
    var baseOwner = externalOverride["base"]!;
    baseOwner["name"] = "OverloadedBase`2";
    baseOwner["assembly"] = "SignatureEmission";
    var impl = externalOverride["methods"]![0]!["clrBaseImpls"]![0]!.AsObject();
    impl.Remove("localMethodDefinitionSlot");
    impl["owner"] = baseOwner.DeepClone();
    var baseSlot = types.Single(type => type!["name"]!.GetValue<string>() == "OverloadedBase")!["methods"]![1]!;
    impl["memberRef"] = new JsonObject {
        ["kind"] = "method", ["assembly"] = "SignatureEmission", ["declaringType"] = baseOwner.DeepClone(),
        ["name"] = "Choose", ["genericArity"] = 0, ["callingConvention"] = "instance",
        ["returnType"] = baseSlot["ret"]!.DeepClone(), ["parameterTypes"] = new JsonArray(baseSlot["params"]![0]!["type"]!.DeepClone()),
    };
    var attribute = input["assemblyAttrs"]![0]!.DeepClone().AsObject();
    attribute.Remove("localCtorIndex");
    attribute["attrExternal"] = true;
    attribute["attr"]!["assembly"] = "SignatureEmission";
    attribute["memberRef"] = new JsonObject {
        ["kind"] = "ctor", ["assembly"] = "SignatureEmission", ["declaringType"] = Named("SelectedAttribute"),
        ["name"] = ".ctor", ["genericArity"] = 0, ["callingConvention"] = "instance", ["returnType"] = Named("void"),
        ["parameterTypes"] = new JsonArray(types.Single(type => type!["name"]!.GetValue<string>() == "SelectedAttribute")!["ctors"]![1]!["params"]![0]!["type"]!.DeepClone()),
    };
    calls[0]!["attrs"] = new JsonArray(attribute.DeepClone());
    OrderedFieldSignatures.Add(calls, args[3]);
    File.WriteAllText(args[2], new JsonObject { ["fileClass"] = "OrderedConsumer", ["methods"] = calls,
        ["types"] = new JsonArray(externalOverride, new JsonObject { ["name"] = "System.Object", ["kind"] = "class", ["methods"] = new JsonArray() }),
        ["fields"] = new JsonArray(), ["wellKnownRefs"] = input["wellKnownRefs"]!.DeepClone(),
        ["assemblyAttrs"] = new JsonArray(attribute) }.ToJsonString());
    return;
}
if (args[0] == "verify-consumer")
{
    Assembly.LoadFrom(Path.GetFullPath(args[2]));
    var assembly = Assembly.LoadFrom(Path.GetFullPath(args[1]));
    var consumer = assembly.GetType("OrderedConsumer")!;
    OrderedFieldSignatures.Verify(consumer);
    for (var i = 0; i < 2; i++)
        if ((int)consumer.GetMethod("CallOrdered" + i)!.Invoke(null, null)! != i + 1)
            throw new Exception("A reference assembly signature lost its selected modifier order");
    var importedOverride = assembly.GetType("ChooseSecond")!;
    var receiver = Activator.CreateInstance(importedOverride)!;
    var baseMethods = importedOverride.BaseType!.GetMethods().Where(method => method.Name == "Choose").OrderBy(method => method.MetadataToken).ToArray();
    if (!baseMethods.Select(method => (int)method.Invoke(receiver, [0])!).SequenceEqual([1, 42]))
        throw new Exception("An external MethodImpl lost its selected modifier order");
    foreach (var attributes in new[] { assembly.GetCustomAttributesData(), consumer.GetMethod("CallOrdered0")!.GetCustomAttributesData() })
    {
        var attribute = attributes.Single(a => a.AttributeType.Name == "SelectedAttribute");
        if (attribute.Constructor.MetadataToken != attribute.AttributeType.GetConstructors().Max(c => c.MetadataToken))
            throw new Exception("An external attribute used the wrong modifier-selected constructor");
    }
    Console.WriteLine("PASS: exact calls and MethodImpl survive a reference-assembly boundary");
    return;
}

// Isolate physical signature emission from Kotlin representation decisions.
if (args[0] == "generate")
{
    var source = JsonNode.Parse(File.ReadAllText(args[1]))!;
    var root = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "methods.cir.json")))!;
    root["wellKnownRefs"] = source["wellKnownRefs"]!.DeepClone();
    JsonObject ActionType(params JsonNode[] parameters) => new() {
        ["t"] = "fqn", ["name"] = "System.Action`" + parameters.Length, ["assembly"] = "System.Runtime",
        ["args"] = new JsonArray(parameters)
    };
    var delegateShapes = new[] {
        ActionType(ActionType(Named("System.Int32")), Named("System.String")),
        ActionType(ActionType(Named("System.Int32"), Named("System.String"))),
    };
    for (var i = 0; i < delegateShapes.Length; i++)
        root["methods"]!.AsArray().Add(new JsonObject {
            ["name"] = "DelegateShape", ["static"] = true, ["vis"] = "public", ["ret"] = Named("System.Int32"),
            ["override"] = false, ["virtual"] = false,
            ["params"] = new JsonArray(new JsonObject { ["name"] = "callback", ["type"] = delegateShapes[i] }),
            ["body"] = new JsonArray(new JsonObject { ["k"] = "return", ["value"] = new JsonObject {
                ["k"] = "const", ["type"] = Named("System.Int32"), ["value"] = new JsonObject { ["a"] = "i32", ["value"] = i + 1 }
            } })
        });
    var overloads = root["methods"]!.AsArray().Where(m => m!["name"]!.GetValue<string>() == "Select").ToArray();
    var constructorRows = new JsonArray();
    var ownerGenericMethods = new JsonArray();
    var nextMethodSlot = overloads.Length;
    JsonObject Marker(string name, string? message = null)
    {
        var type = Named(name);
        var parameters = message == null ? new JsonArray() : new JsonArray(Named("System.String"));
        return new JsonObject {
            ["attr"] = type.DeepClone(), ["attrExternal"] = true, ["argTypes"] = parameters.DeepClone(),
            ["args"] = message == null ? new JsonArray() : new JsonArray(new JsonObject { ["a"] = "text", ["value"] = message }),
            ["memberRef"] = new JsonObject {
                ["kind"] = "ctor", ["assembly"] = "System.Runtime", ["declaringType"] = type,
                ["name"] = ".ctor", ["genericArity"] = 0, ["returnType"] = Named("void"),
                ["callingConvention"] = "instance", ["parameterTypes"] = parameters,
            },
        };
    }
    for (var i = 0; i < overloads.Length; i++)
    {
        var original = overloads[i]!;
        constructorRows.Add(new JsonObject {
            ["vis"] = "public", ["params"] = original["params"]!.DeepClone(), ["body"] = new JsonArray(),
            ["baseCtorRef"] = source["wellKnownRefs"]!["Object.ctor"]!.DeepClone()
        });
        var generic = original.DeepClone();
        generic["name"] = "GenericSelect";
        generic["localMethodDefinitionSlot"] = nextMethodSlot++;
        generic["typeParams"] = TypeParameters("T");
        var variable = new JsonObject { ["t"] = "tv", ["scope"] = "method", ["i"] = 0 };
        generic["params"]![0]!["type"]!["m"] = new JsonObject {
            ["t"] = "fqn", ["name"] = i == 0 ? "System.Action`1" : "System.Func`2", ["assembly"] = "System.Runtime",
            ["args"] = i == 0 ? new JsonArray(variable.DeepClone()) : new JsonArray(variable.DeepClone(), variable.DeepClone())
        };
        root["methods"]!.AsArray().Add(generic);
        root["methods"]!.AsArray().Add(Call("CallGeneric" + i, Named("ModifiedMethods"), generic,
            new JsonArray(Named("System.Int32"))));
        var ownerGeneric = generic.DeepClone();
        ownerGeneric["localMethodDefinitionSlot"] = nextMethodSlot++;
        ownerGeneric.AsObject().Remove("typeParams");
        foreach (var parameter in ownerGeneric["params"]![0]!["type"]!["m"]!["args"]!.AsArray())
            parameter!["scope"] = "type";
        ownerGenericMethods.Add(ownerGeneric);
        var constructedOwner = Named("GenericMethods");
        constructedOwner["args"] = new JsonArray(Named("System.Int32"));
        root["methods"]!.AsArray().Add(Call("CallOwner" + i, constructedOwner, ownerGeneric));
        var returnOverload = NewDefinition(original);
        returnOverload["name"] = "ReturnSelect";
        var getterSlot = nextMethodSlot++;
        returnOverload["localMethodDefinitionSlot"] = getterSlot;
        returnOverload["params"] = new JsonArray();
        returnOverload["ret"] = new JsonObject {
            ["t"] = "mod", ["req"] = false, ["m"] = original["params"]![0]!["type"]!["m"]!.DeepClone(),
            ["of"] = original["ret"]!.DeepClone()
        };
        returnOverload["attrs"] = new JsonArray(Marker("System.ObsoleteAttribute", "return overload " + (i + 1)));
        if (i == 0)
            returnOverload["retAttrs"] = new JsonArray(Marker("System.Diagnostics.CodeAnalysis.MaybeNullAttribute"));
        root["methods"]!.AsArray().Add(returnOverload);
        root["properties"]!.AsArray().Add(new JsonObject {
            ["name"] = "Selected", ["type"] = returnOverload["ret"]!.DeepClone(),
            ["getSlot"] = getterSlot,
        });
    }
    var indexedSetterSlot = nextMethodSlot++;
    root["methods"]!.AsArray().Add(new JsonObject {
        ["name"] = "Write", ["static"] = true, ["vis"] = "public", ["ret"] = Named("void"),
        ["override"] = false, ["virtual"] = false,
        ["params"] = new JsonArray(overloads[0]!["params"]![0]!.DeepClone(),
            new JsonObject { ["name"] = "value", ["type"] = Named("System.Int32") }),
        ["body"] = new JsonArray(), ["localMethodDefinitionSlot"] = indexedSetterSlot,
    });
    root["properties"]!.AsArray().Add(new JsonObject {
        ["name"] = "WriteOnly", ["type"] = Named("System.Int32"), ["setSlot"] = indexedSetterSlot,
    });
    foreach (var isVolatile in new[] { false, true })
        root["fields"]!.AsArray().Add(new JsonObject {
            ["name"] = isVolatile ? "VolatileMarked" : "Marked", ["vis"] = "public", ["volatile"] = isVolatile,
            ["type"] = overloads[0]!["params"]![0]!["type"]!.DeepClone()
        });
    var combined = ownerGenericMethods[0]!.DeepClone();
    combined["name"] = "Echo";
    combined["localMethodDefinitionSlot"] = nextMethodSlot++;
    combined["typeParams"] = TypeParameters("U");
    var methodVariable = new JsonObject { ["t"] = "tv", ["scope"] = "method", ["i"] = 0 };
    combined["params"]![0]!["type"]!["m"]!["args"]![0] = methodVariable.DeepClone();
    var combinedParameters = combined["params"]!.AsArray();
    var valueIndex = combinedParameters.Count;
    combinedParameters.Add(new JsonObject { ["name"] = "value", ["type"] = methodVariable.DeepClone() });
    combined["ret"] = methodVariable.DeepClone();
    combined["body"] = new JsonArray(new JsonObject { ["k"] = "return", ["value"] = new JsonObject {
        ["k"] = "local", ["operand"] = new JsonObject { ["kind"] = "argument", ["index"] = valueIndex },
    } });
    ownerGenericMethods.Add(combined);
    var combinedOwner = Named("GenericMethods");
    combinedOwner["args"] = new JsonArray(Named("System.String"));
    var combinedCall = Call("CallCombined", combinedOwner, combined, new JsonArray(Named("System.Int32")));
    combinedCall["ret"] = Named("System.Int32");
    var combinedExpression = combinedCall["body"]![0]!["value"]!;
    combinedExpression["ret"] = Named("System.Int32");
    combinedExpression["args"]!.AsArray().Add(new JsonObject { ["k"] = "const", ["type"] = Named("System.Int32"), ["value"] = new JsonObject { ["a"] = "i32", ["value"] = 42 } });
    root["methods"]!.AsArray().Add(combinedCall);
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "ModifiedConstructors", ["kind"] = "class", ["vis"] = "public",
        ["base"] = new JsonObject { ["t"] = "fqn", ["name"] = "System.Object" },
        ["ctors"] = constructorRows, ["fields"] = new JsonArray(), ["methods"] = new JsonArray(), ["interfaces"] = new JsonArray()
    });
    var attributeConstructors = new JsonArray();
    for (var i = 0; i < 2; i++)
    {
        var marker = overloads[0]!["params"]![0]!["type"]!["m"]!.DeepClone();
        attributeConstructors.Add(new JsonObject {
            ["vis"] = "public", ["params"] = new JsonArray(new JsonObject {
                ["name"] = "value", ["type"] = MixedSlot(i == 0, Named("System.Int32"), marker)
            }),
            ["body"] = new JsonArray(), ["baseCtorRef"] = new JsonObject {
                ["kind"] = "ctor", ["assembly"] = "System.Runtime", ["declaringType"] = Named("System.Attribute"),
                ["name"] = ".ctor", ["genericArity"] = 0, ["returnType"] = Named("void"),
                ["callingConvention"] = "instance", ["parameterTypes"] = new JsonArray(),
            }
        });
    }
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "SelectedAttribute", ["kind"] = "class", ["vis"] = "public",
        ["base"] = Named("System.Attribute"), ["ctors"] = attributeConstructors,
    });
    root["assemblyAttrs"] = new JsonArray(new JsonObject {
        ["attr"] = Named("SelectedAttribute"), ["localCtorIndex"] = 1,
        ["argTypes"] = new JsonArray(Named("System.Int32")),
        ["args"] = new JsonArray(new JsonObject { ["a"] = "i32", ["value"] = 42 }),
    });
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "GenericMethods", ["kind"] = "class", ["vis"] = "public", ["typeParams"] = TypeParameters("T"),
        ["base"] = Named("System.Object"), ["ctors"] = new JsonArray(), ["fields"] = new JsonArray(),
        ["methods"] = ownerGenericMethods, ["interfaces"] = new JsonArray()
    });
    var genericConstructors = new JsonArray();
    var constructorInfo = Named("System.Reflection.ConstructorInfo");
    constructorInfo["assembly"] = "System.Runtime";
    const int tagFieldSlot = 0;
    for (var i = 0; i < 2; i++)
    {
        var constructor = constructorRows[i]!.DeepClone();
        constructor["params"] = ownerGenericMethods[i]!["params"]!.DeepClone();
        var modifierSlot = ownerGenericMethods[0]!["params"]![0]!["type"]!;
        var argumentType = modifierSlot["of"]!;
        constructor["params"]![0]!["type"] = MixedSlot(i == 0, argumentType.DeepClone(), modifierSlot["m"]!.DeepClone());
        var openOwner = Named("GenericConstructors");
        openOwner["args"] = new JsonArray(new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 0 });
        constructor["body"] = new JsonArray(new JsonObject {
            ["k"] = "setField", ["ownerType"] = openOwner, ["recv"] = new JsonObject { ["k"] = "this" },
            ["name"] = "Tag", ["localFieldDefinitionSlot"] = tagFieldSlot,
            ["value"] = new JsonObject { ["k"] = "const", ["type"] = Named("System.Int32"), ["value"] = new JsonObject { ["a"] = "i32", ["value"] = i + 1 } }
        });
        genericConstructors.Add(constructor);
        var closedOwner = Named("GenericConstructors");
        closedOwner["args"] = new JsonArray(Named("System.Int32"));
        root["methods"]!.AsArray().Add(new JsonObject {
            ["name"] = "CallConstructor" + i, ["static"] = true, ["vis"] = "public", ["override"] = false, ["virtual"] = false,
            ["params"] = new JsonArray(), ["ret"] = Named("System.Object"),
            ["body"] = new JsonArray(new JsonObject { ["k"] = "return", ["value"] = new JsonObject {
                ["k"] = "new", ["type"] = closedOwner, ["localCtorIndex"] = i,
                ["argTypes"] = new JsonArray(argumentType.DeepClone()),
                ["args"] = new JsonArray(new JsonObject { ["k"] = "const", ["type"] = Named("System.Object"), ["value"] = new JsonObject { ["a"] = "null" } })
            } })
        });
        root["methods"]!.AsArray().Add(new JsonObject {
            ["name"] = "ReadConstructorDefinition" + i, ["static"] = true, ["vis"] = "public",
            ["override"] = false, ["virtual"] = false, ["params"] = new JsonArray(),
            ["ret"] = constructorInfo.DeepClone(),
            ["body"] = new JsonArray(new JsonObject { ["k"] = "return", ["value"] = new JsonObject {
                ["k"] = "constructorDefinition", ["owner"] = Named("GenericConstructors"), ["localCtorIndex"] = i,
                ["ret"] = constructorInfo.DeepClone(),
                ["fromHandleRef"] = new JsonObject {
                    ["kind"] = "method", ["assembly"] = "System.Runtime",
                    ["declaringType"] = Named("System.Reflection.MethodBase"), ["name"] = "GetMethodFromHandle",
                    ["genericArity"] = 0, ["returnType"] = Named("System.Reflection.MethodBase"),
                    ["callingConvention"] = "static",
                    ["parameterTypes"] = new JsonArray(Named("System.RuntimeMethodHandle"), Named("System.RuntimeTypeHandle"))
                }
            } })
        });
    }
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "GenericConstructors", ["kind"] = "class", ["vis"] = "public", ["typeParams"] = TypeParameters("T"),
        ["base"] = Named("System.Object"), ["ctors"] = genericConstructors, ["methods"] = new JsonArray(), ["interfaces"] = new JsonArray(),
        ["fields"] = new JsonArray(new JsonObject { ["name"] = "Tag", ["vis"] = "public", ["type"] = Named("System.Int32"),
            ["localFieldDefinitionSlot"] = tagFieldSlot })
    });
    var contractMethods = new JsonArray();
    var implementationMethods = new JsonArray();
    var contractEdge = Named("ModifierContract");
    contractEdge["args"] = new JsonArray(new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 1 });
    foreach (var original in ownerGenericMethods.Where(m => m!["name"]!.GetValue<string>() == "GenericSelect"))
    {
        var contractMethod = NewDefinition(original!);
        contractMethod["static"] = false;
        contractMethod["virtual"] = true;
        contractMethod["abstract"] = true;
        var contractSlot = nextMethodSlot++;
        contractMethod["localMethodDefinitionSlot"] = contractSlot;
        contractMethod["body"] = new JsonArray();
        contractMethods.Add(contractMethod);
        var implementation = NewDefinition(original!);
        implementation["static"] = false;
        implementation["virtual"] = true;
        implementation["name"] = "Body" + implementationMethods.Count;
        foreach (var parameter in implementation["params"]![0]!["type"]!["m"]!["args"]!.AsArray())
            parameter!["i"] = 1;
        implementation["clrInterfaceImpls"] = new JsonArray(new JsonObject {
            ["owner"] = contractEdge.DeepClone(), ["member"] = "GenericSelect", ["arity"] = 0, ["typeParams"] = new JsonArray(),
            ["localMethodDefinitionSlot"] = contractSlot,
            ["params"] = new JsonArray(implementation["params"]![0]!["type"]!.DeepClone()),
            ["ret"] = Named("System.Int32")
        });
        implementationMethods.Add(implementation);
    }
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "ModifierContract", ["kind"] = "interface", ["vis"] = "public", ["typeParams"] = TypeParameters("T"),
        ["ctors"] = new JsonArray(), ["fields"] = new JsonArray(), ["methods"] = contractMethods, ["interfaces"] = new JsonArray()
    });
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "ModifiedImplementation", ["kind"] = "class", ["vis"] = "public", ["typeParams"] = TypeParameters("Ignored", "T"),
        ["base"] = Named("System.Object"), ["fields"] = new JsonArray(), ["methods"] = implementationMethods,
        ["interfaces"] = new JsonArray(contractEdge.DeepClone()),
        ["ctors"] = new JsonArray(new JsonObject {
            ["vis"] = "public", ["params"] = new JsonArray(), ["body"] = new JsonArray(),
            ["baseCtorRef"] = source["wellKnownRefs"]!["Object.ctor"]!.DeepClone()
        })
    });
    FunctionPointerSignatures.Add(root.AsObject(), nextMethodSlot++, tagFieldSlot + 1);
    // Distinct same-owner interface declarations must retain distinct MethodImpl rows before tokens are assigned.
    var slots = new JsonArray();
    var slotBodies = new JsonArray();
    for (var i = 0; i < 2; i++)
    {
        var slot = new JsonObject {
            ["name"] = "Slot" + i, ["static"] = false, ["override"] = false, ["virtual"] = true,
            ["abstract"] = true, ["params"] = new JsonArray(), ["ret"] = Named("System.Int32"), ["body"] = new JsonArray()
        };
        slots.Add(slot);
        var body = slot.DeepClone();
        var declarationSlot = nextMethodSlot++;
        slot["localMethodDefinitionSlot"] = declarationSlot;
        body["name"] = "Body" + i;
        body["abstract"] = false;
        body["vis"] = "private";
        body["clrInterfaceSlotBridge"] = true;
        body["clrInterfaceImpls"] = new JsonArray(new JsonObject {
            ["owner"] = Named("DeclarationSlots"), ["member"] = "Slot" + i, ["arity"] = 0,
            ["localMethodDefinitionSlot"] = declarationSlot,
            ["params"] = new JsonArray(), ["ret"] = Named("System.Int32"), ["typeParams"] = new JsonArray()
        });
        body["body"] = new JsonArray(new JsonObject { ["k"] = "return", ["value"] = new JsonObject {
            ["k"] = "const", ["type"] = Named("System.Int32"), ["value"] = new JsonObject { ["a"] = "i32", ["value"] = i + 11 }
        } });
        slotBodies.Add(body);
    }
    slots.Add(new JsonObject {
        ["name"] = "PrivateBody", ["vis"] = "private", ["static"] = false, ["override"] = false, ["virtual"] = false, ["abstract"] = false,
        ["params"] = new JsonArray(), ["ret"] = Named("System.Int32"), ["body"] = slotBodies[0]!["body"]!.DeepClone()
    });
    var staticBody = slots[^1]!.DeepClone();
    staticBody["name"] = "InternalStaticBody";
    staticBody["static"] = true;
    staticBody["vis"] = "internal";
    slots.Add(staticBody);
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "DeclarationSlots", ["kind"] = "interface", ["methods"] = slots
    });
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "FilledSlots", ["kind"] = "interface", ["methods"] = slotBodies,
        ["interfaces"] = new JsonArray(Named("DeclarationSlots"))
    });
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "SlotConsumer", ["kind"] = "class", ["base"] = Named("System.Object"),
        ["interfaces"] = new JsonArray(Named("FilledSlots")),
        ["ctors"] = new JsonArray(new JsonObject { ["params"] = new JsonArray(), ["body"] = new JsonArray(),
            ["baseCtorRef"] = source["wellKnownRefs"]!["Object.ctor"]!.DeepClone() })
    });
    JsonObject VirtualBody(string name, JsonNode parameter, int value) => new() {
        ["name"] = name, ["vis"] = "public", ["static"] = false, ["override"] = false, ["virtual"] = true,
        ["params"] = new JsonArray(new JsonObject { ["name"] = "value", ["type"] = parameter }),
        ["ret"] = Named("System.Int32"), ["body"] = new JsonArray(new JsonObject {
            ["k"] = "return", ["value"] = new JsonObject {
                ["k"] = "const", ["type"] = Named("System.Int32"), ["value"] = new JsonObject { ["a"] = "i32", ["value"] = value }
            }
        }),
    };
    JsonObject Modifier(bool required, JsonNode modifier, JsonNode type) => new() {
        ["t"] = "mod", ["req"] = required, ["m"] = modifier, ["of"] = type,
    };
    JsonObject MixedSlot(bool requiredFirst, JsonNode type, JsonNode optional)
    {
        var required = Named("System.Runtime.CompilerServices.IsReadOnlyAttribute");
        return requiredFirst ? Modifier(true, required, Modifier(false, optional, type))
            : Modifier(false, optional, Modifier(true, required, type));
    }
    var baseFirst = VirtualBody("Choose", MixedSlot(true, new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 0 },
        Named("System.ObsoleteAttribute")), 1);
    var baseSecond = VirtualBody("Choose", MixedSlot(false, new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 1 },
        Named("System.ObsoleteAttribute")), 2);
    var baseSlot = nextMethodSlot++;
    baseSecond["localMethodDefinitionSlot"] = baseSlot;
    var plainSlot = nextMethodSlot++;
    var basePlain = VirtualBody("Plain", new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 0 }, 3);
    basePlain["localMethodDefinitionSlot"] = plainSlot;
    JsonObject ModifiedArray(JsonNode element) => new() {
        ["t"] = "array", ["elem"] = Modifier(false, Named("System.ObsoleteAttribute"), element),
    };
    var nestedSlot = nextMethodSlot++;
    var baseNested = VirtualBody("Nested", ModifiedArray(new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 0 }), 4);
    baseNested["localMethodDefinitionSlot"] = nestedSlot;
    var baseType = Named("OverloadedBase");
    baseType["args"] = new JsonArray(Named("System.Int32"), Named("System.Int32"));
    var bridgeParameter = MixedSlot(false, Named("System.Int32"), Named("System.ObsoleteAttribute"));
    var bridge = VirtualBody("ChooseOverride", bridgeParameter, 42);
    bridge["clrBaseImpls"] = new JsonArray(new JsonObject {
        ["owner"] = baseType.DeepClone(), ["member"] = "Choose", ["arity"] = 0,
        ["params"] = new JsonArray(bridgeParameter.DeepClone()), ["ret"] = Named("System.Int32"),
        ["localMethodDefinitionSlot"] = baseSlot,
    });
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "OverloadedBase", ["kind"] = "class", ["base"] = Named("System.Object"),
        ["typeParams"] = TypeParameters("A", "B"), ["methods"] = new JsonArray(baseFirst, baseSecond, basePlain, baseNested)
    });
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "ChooseSecond", ["kind"] = "class", ["base"] = baseType, ["methods"] = new JsonArray(bridge)
    });
    // Emit the colliding overloads in the opposite order to their call-site
    // MethodDef slots. Neither declaration order nor the name selects a body.
    var methods = root["methods"]!.AsArray();
    methods[0] = overloads[1]!.DeepClone();
    methods[1] = overloads[0]!.DeepClone();
    var plainBridge = VirtualBody("PlainOverride", Named("System.Int32"), 43);
    plainBridge["clrBaseImpls"] = new JsonArray(new JsonObject {
        ["owner"] = baseType.DeepClone(), ["member"] = "Plain", ["arity"] = 0,
        ["params"] = new JsonArray(Named("System.Int32")), ["ret"] = Named("System.Int32"),
        ["localMethodDefinitionSlot"] = plainSlot,
    });
    var nestedParameter = ModifiedArray(Named("System.Int32"));
    var nestedBridge = VirtualBody("NestedOverride", nestedParameter, 44);
    nestedBridge["clrBaseImpls"] = new JsonArray(new JsonObject {
        ["owner"] = baseType.DeepClone(), ["member"] = "Nested", ["arity"] = 0,
        ["params"] = new JsonArray(nestedParameter.DeepClone()), ["ret"] = Named("System.Int32"),
        ["localMethodDefinitionSlot"] = nestedSlot,
    });
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "ChoosePlain", ["kind"] = "class", ["base"] = baseType.DeepClone(), ["methods"] = new JsonArray(plainBridge, nestedBridge)
    });
    JsonObject ImportedMethod(string name, bool requiredFirst, string visibility, int value)
    {
        var method = VirtualBody(name, MixedSlot(requiredFirst, Named("System.Int32"), Named("System.ObsoleteAttribute")), value);
        method["vis"] = visibility;
        method["static"] = true;
        method["virtual"] = false;
        return method;
    }
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "OrderedImports", ["kind"] = "class", ["methods"] = new JsonArray(
            ImportedMethod("Select", true, "public", 45), ImportedMethod("Select", false, "private", -1),
            ImportedMethod("SelectReversed", false, "public", 46)),
    });
    // Two genuinely distinct native signatures on one open owner. The
    // optional modifier itself carries an open generic parameter.
    var orderedMethods = new JsonArray();
    var orderedOwner = Named("OrderedMethods");
    orderedOwner["args"] = new JsonArray(Named("System.Int32"));
    for (var i = 0; i < 2; i++)
    {
        var optional = Named("System.Action`1");
        optional["args"] = new JsonArray(new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 0 });
        var parameter = MixedSlot(i == 0, Named("System.Object"), optional);
        var target = VirtualBody("OrderedSelect", parameter, i + 1);
        target["static"] = true;
        target["virtual"] = false;
        target["typeParams"] = TypeParameters("M");
        target["localMethodDefinitionSlot"] = nextMethodSlot++;
        orderedMethods.Add(target);
        root["methods"]!.AsArray().Add(Call("CallOrdered" + i, orderedOwner, target, new JsonArray(Named("System.String"))));
    }
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "OrderedMethods", ["kind"] = "class", ["typeParams"] = TypeParameters("T"), ["methods"] = orderedMethods,
    });
    var invoke = VirtualBody("Invoke", MixedSlot(false, Named("System.Object"), Named("System.ObsoleteAttribute")), 0);
    invoke["body"] = new JsonArray(); // implemented by the CLR
    var delegateCtor = new JsonObject { ["vis"] = "public", ["body"] = new JsonArray(), ["params"] = new JsonArray(
        new JsonObject { ["type"] = Named("System.Object") }, new JsonObject { ["type"] = Named("System.IntPtr") }) };
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "OrderedDelegate", ["kind"] = "delegate", ["methods"] = new JsonArray(invoke),
        ["ctors"] = new JsonArray(delegateCtor),
    });
    var localDelegate = Named("LocalResult`1");
    localDelegate["args"] = new JsonArray(Named("System.Object"));
    var localInvoke = invoke.DeepClone();
    var invokeSlot = nextMethodSlot++;
    localInvoke["localMethodDefinitionSlot"] = invokeSlot;
    localInvoke["params"] = new JsonArray();
    localInvoke["ret"] = new JsonObject { ["t"] = "tv", ["scope"] = "type", ["i"] = 0 };
    root["types"]!.AsArray().Add(new JsonObject {
        ["name"] = "LocalResult`1", ["kind"] = "delegate", ["typeParams"] = TypeParameters("T"),
        ["methods"] = new JsonArray(localInvoke), ["ctors"] = new JsonArray(delegateCtor.DeepClone()),
    });
    root["methods"]!.AsArray().Add(new JsonObject {
        ["name"] = "CallLocalDelegate", ["static"] = true, ["vis"] = "public", ["ret"] = Named("System.Int32"),
        ["virtual"] = false, ["override"] = false,
        ["params"] = new JsonArray(new JsonObject { ["name"] = "callback", ["type"] = localDelegate }),
        ["body"] = new JsonArray(new JsonObject { ["k"] = "return", ["value"] = new JsonObject {
            ["k"] = "cast", ["type"] = Named("System.Int32"), ["e"] = new JsonObject {
                ["k"] = "delegateInvoke", ["funcType"] = localDelegate.DeepClone(),
                ["recv"] = new JsonObject { ["k"] = "local", ["operand"] = new JsonObject { ["kind"] = "argument", ["index"] = 0 } }, ["args"] = new JsonArray(),
                ["localDelegateInvokeSlot"] = invokeSlot,
            },
        } }),
    });
    File.WriteAllText(args[2], root.ToJsonString());
    return;
}
var emitted = Assembly.LoadFrom(Path.GetFullPath(args[1])).GetType("ModifiedMethods")!;
if ((int)emitted.GetMethod("DelegateShape", [typeof(Action<Action<int>, string>)])!.Invoke(null, [null])! != 1
    || (int)emitted.GetMethod("DelegateShape", [typeof(Action<Action<int, string>>)])!.Invoke(null, [null])! != 2)
    throw new Exception("Nested delegate parameter vectors lost their distinct CLR MethodDefs");
Func<object> resultFactory = () => 42;
var localDelegateType = emitted.Assembly.GetType("LocalResult`1")!.MakeGenericType(typeof(object));
var localCallback = resultFactory.Method.CreateDelegate(localDelegateType, resultFactory.Target);
if (!Equals(emitted.GetMethod("CallLocalDelegate")!.Invoke(null, [localCallback]), 42))
    throw new Exception("A local delegate's selected Invoke lost the constructed result type");
FunctionPointerSignatures.Verify(emitted.Assembly);
var slotContract = emitted.Assembly.GetType("DeclarationSlots")!;
var privateBody = slotContract.GetMethod("PrivateBody", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
if (privateBody is not { IsPrivate: true, IsVirtual: false } || privateBody.Attributes.HasFlag(MethodAttributes.NewSlot))
    throw new Exception("Private interface implementation body changed access or became a slot");
if (slotContract.GetMethod("InternalStaticBody", BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
    is not { IsAssembly: true, IsStatic: true, IsVirtual: false })
    throw new Exception("Internal static interface implementation body changed access or became a slot");
var slotConsumer = Activator.CreateInstance(emitted.Assembly.GetType("SlotConsumer")!);
for (var i = 0; i < 2; i++)
    if ((int)slotContract.GetMethod("Slot" + i)!.Invoke(slotConsumer, null)! != i + 11)
        throw new Exception("Distinct interface declaration lost its MethodImpl before metadata token assignment");
var chooseSecond = emitted.Assembly.GetType("ChooseSecond")!;
var derived = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(chooseSecond);
var closedBase = chooseSecond.BaseType!;
var openChoices = closedBase.GetGenericTypeDefinition().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
    .Where(method => method.Name == "Choose");
foreach (var choice in openChoices)
{
    var closed = (MethodInfo)closedBase.GetMemberWithSameMetadataDefinitionAs(choice);
    var expected = choice.GetParameters()[0].ParameterType.GenericParameterPosition == 0 ? 1 : 42;
    if ((int)closed.Invoke(derived, [0])! != expected)
        throw new Exception("A constructed base MethodImpl was rebound to a same-signature sibling");
}
var plainImplementation = Activator.CreateInstance(emitted.Assembly.GetType("ChoosePlain")!);
if ((int)closedBase.GetMethod("Plain")!.Invoke(plainImplementation, [0])! != 43)
    throw new Exception("A plain MethodImpl must still dispatch in an assembly with ordered modifiers");
if ((int)closedBase.GetMethod("Nested")!.Invoke(plainImplementation, [new[] { 0 }])! != 44)
    throw new Exception("A constructed base MethodImpl lost its single nested modifier");
if ((int)emitted.GetMethod("CallInt")!.Invoke(null, null)! != 1
    || (int)emitted.GetMethod("CallText")!.Invoke(null, null)! != 2)
    throw new Exception("CIR modifier-selected call bound to the wrong overload body");
if ((int?)emitted.GetMethod("ReadNullable")!.Invoke(null, null) != 42)
    throw new Exception("The fixed nullable constructor was not applied to Nullable<int>");
for (var i = 0; i < 2; i++)
    foreach (var prefix in new[] { "CallGeneric", "CallOwner" })
        if ((int)emitted.GetMethod(prefix + i)!.Invoke(null, null)! != i + 1)
            throw new Exception("Constructed generic call lost its modifier-selected declaration");
if ((int)emitted.GetMethod("CallCombined")!.Invoke(null, null)! != 42)
    throw new Exception("Constructed owner and method generic argument frames were conflated");
for (var i = 0; i < 2; i++)
    if ((int)emitted.GetMethod("CallOrdered" + i)!.Invoke(null, null)! != i + 1)
        throw new Exception("A constructed method reference lost its selected modifier order");
using (var pe = new PEReader(File.OpenRead(emitted.Assembly.Location)))
{
    var reader = pe.GetMetadataReader();
    var ordered = reader.MethodDefinitions.Select(reader.GetMethodDefinition)
        .Where(method => reader.GetString(method.Name) == "OrderedSelect").ToArray();
    var references = reader.MemberReferences.Select(reader.GetMemberReference)
        .Where(member => reader.GetString(member.Name) == "OrderedSelect").ToArray();
    // Header, generic arity, parameter count, primitive return type, then modifier.
    var order = ordered.Select(method => reader.GetBlobBytes(method.Signature)[4]).Order().ToArray();
    if (!order.SequenceEqual(new byte[] { 0x1f, 0x20 })
        || !ordered.Select(method => Convert.ToHexString(reader.GetBlobBytes(method.Signature))).Order()
            .SequenceEqual(references.Select(member => Convert.ToHexString(reader.GetBlobBytes(member.Signature))).Order()))
        throw new Exception("MethodDefs and constructed MemberRefs must agree on exact custom modifier order");
    var delegateType = reader.TypeDefinitions.Select(reader.GetTypeDefinition)
        .Single(type => reader.GetString(type.Name) == "OrderedDelegate");
    var invoke = delegateType.GetMethods().Select(reader.GetMethodDefinition)
        .Single(method => reader.GetString(method.Name) == "Invoke");
    if (!reader.GetBlobBytes(invoke.Signature).AsSpan(0, 4).SequenceEqual(new byte[] { 0x20, 0x01, 0x08, 0x20 }))
        throw new Exception("A runtime delegate MethodDef lost its custom modifier order");
}
for (var i = 0; i < 2; i++)
{
    var constructed = emitted.GetMethod("CallConstructor" + i)!.Invoke(null, null)!;
    if (constructed.GetType().GetGenericArguments().Single() != typeof(int)
        || (int)constructed.GetType().GetField("Tag")!.GetValue(constructed)! != i + 1)
        throw new Exception("Generic constructor call lost its exact modifier-selected body");
    var closed = constructed.GetType();
    var selected = (ConstructorInfo)emitted.GetMethod("ReadConstructorDefinition" + i)!.Invoke(null, null)!;
    if (selected.DeclaringType != closed.GetGenericTypeDefinition())
        throw new Exception("Constructor token did not retain the open declaring type");
    var invoked = ((ConstructorInfo)closed.GetMemberWithSameMetadataDefinitionAs(selected)).Invoke([null]);
    if ((int)closed.GetField("Tag")!.GetValue(invoked)! != i + 1)
        throw new Exception("Constructor token lost its exact modifier-selected body");
}
var modifiers = emitted.GetMethods().Where(m => m.Name == "Select")
    .Select(m => m.GetParameters()[0].GetOptionalCustomModifiers().Single()).ToHashSet();
if (!modifiers.SetEquals(new[] { typeof(Action<int>), typeof(Action<string>) }))
    throw new Exception("MethodDef custom modifiers were not preserved");
var genericMethods = emitted.GetMethods().Where(m => m.Name == "GenericSelect").ToArray();
if (genericMethods.Length != 2 || genericMethods.Sum(m => (int)m.MakeGenericMethod(typeof(int)).Invoke(null, [null])!) != 3)
    throw new Exception("Generic modifier MethodDefs did not retain their separate bodies");
foreach (var method in genericMethods)
{
    var marker = method.GetParameters()[0].GetOptionalCustomModifiers().Single();
    if (marker.GetGenericArguments().Any(t => t != method.GetGenericArguments()[0]))
        throw new Exception("Method modifier lost its declared generic-parameter frame");
}
var returnMethods = emitted.GetMethods().Where(m => m.Name == "ReturnSelect").ToArray();
if (returnMethods.Length != 2 || returnMethods.Sum(m => (int)m.Invoke(null, null)!) != 3
    || !returnMethods.Select(m => m.ReturnParameter.GetOptionalCustomModifiers().Single()).ToHashSet().SetEquals(modifiers))
    throw new Exception("Return-position custom modifiers were not preserved");
foreach (var method in returnMethods)
{
    var result = (int)method.Invoke(null, null)!;
    if (method.GetCustomAttribute<ObsoleteAttribute>()?.Message != "return overload " + result
        || method.ReturnParameter.IsDefined(typeof(System.Diagnostics.CodeAnalysis.MaybeNullAttribute)) != (result == 1))
        throw new Exception("Method and return attributes landed on a different MethodDef than the body");
}
var constructors = emitted.Assembly.GetType("ModifiedConstructors")!.GetConstructors();
if (constructors.Length != 2
    || !constructors.Select(c => c.GetParameters()[0].GetOptionalCustomModifiers().Single()).ToHashSet().SetEquals(modifiers))
    throw new Exception("Constructor custom modifiers were not preserved");
foreach (var constructor in constructors) _ = constructor.Invoke([null]);
var applied = emitted.Assembly.GetCustomAttributesData().Single(a => a.AttributeType.Name == "SelectedAttribute");
var selectedAttributeConstructor = applied.AttributeType.GetConstructors().OrderBy(c => c.MetadataToken).Last();
if (applied.Constructor.MetadataToken != selectedAttributeConstructor.MetadataToken
    || (int)applied.ConstructorArguments.Single().Value! != 42)
    throw new Exception("Applied attribute lost the selected constructor among modifier-distinct declarations");
var properties = emitted.GetProperties().Where(p => p.Name == "Selected").ToArray();
if (properties.Length != 2 || properties.Sum(p => (int)p.GetValue(null)!) != 3
    || !properties.Select(p => p.GetOptionalCustomModifiers().Single()).ToHashSet().SetEquals(modifiers))
    throw new Exception("PropertyDef modifiers or accessor identities were not preserved");
var writeOnly = emitted.GetProperty("WriteOnly")!;
if (writeOnly.GetMethod != null || writeOnly.SetMethod != emitted.GetMethod("Write")
    || writeOnly.GetIndexParameters() is not [var index] || index.GetOptionalCustomModifiers().Single() != typeof(Action<int>))
    throw new Exception("A setter-only PropertyDef lost its exact accessor or index signature");
using (var reader = new PEReader(File.OpenRead(emitted.Assembly.Location)))
{
    var metadata = reader.GetMetadataReader();
    var property = metadata.GetPropertyDefinition((PropertyDefinitionHandle)MetadataTokens.Handle(writeOnly.MetadataToken));
    var signature = metadata.GetBlobReader(property.Signature);
    _ = signature.ReadSignatureHeader();
    if (signature.ReadCompressedInteger() != 1)
        throw new Exception("A setter-only PropertyDef included the setter value in its CLR index signature");
}
foreach (var name in new[] { "Marked", "VolatileMarked" })
{
    var field = emitted.GetField(name)!;
    if (field.GetOptionalCustomModifiers().Single() != typeof(Action<int>))
        throw new Exception("Field custom modifier was dropped");
    var required = field.GetRequiredCustomModifiers();
    if (name == "VolatileMarked" ? required.Single() != typeof(System.Runtime.CompilerServices.IsVolatile) : required.Length != 0)
        throw new Exception("Volatile field marker changed while preserving optional modifiers");
}
var contract = emitted.Assembly.GetType("ModifierContract`1")!.MakeGenericType(typeof(int));
var implementationType = emitted.Assembly.GetType("ModifiedImplementation`2")!.MakeGenericType(typeof(string), typeof(int));
var instance = Activator.CreateInstance(implementationType);
if (contract.GetMethods().Sum(method => (int)method.Invoke(instance, [null])!) != 3)
    throw new Exception("Generic explicit interface MethodImpl lost modifiers or the owner argument frame");
Console.WriteLine("PASS: method/constructor/property/field modifiers, generic frames, exact calls and independent bodies");

// CIR as bir2cir writes it: a primitive or this module's own type is unscoped; every other type names its assembly.
static JsonObject Named(string name)
{
    var node = new JsonObject { ["t"] = "fqn", ["name"] = name };
    if (name.StartsWith("System.", StringComparison.Ordinal) && !IsPrimitive(name)) node["assembly"] = "System.Runtime";
    return node;
}
static bool IsPrimitive(string name) => name is "System.Void" or "System.Boolean" or "System.Char" or "System.SByte"
    or "System.Byte" or "System.Int16" or "System.UInt16" or "System.Int32" or "System.UInt32" or "System.Int64"
    or "System.UInt64" or "System.Single" or "System.Double" or "System.String" or "System.Object" or "System.IntPtr"
    or "System.UIntPtr" or "System.TypedReference";
static JsonObject NewDefinition(JsonNode original)
{
    var clone = original.DeepClone().AsObject();
    clone.Remove("localMethodDefinitionSlot");
    return clone;
}
static JsonArray TypeParameters(params string[] names) => new(names.Select(name =>
    (JsonNode)new JsonObject { ["name"] = name }).ToArray());
static JsonObject Call(string name, JsonNode owner, JsonNode method, JsonArray? typeArguments = null)
{
    var call = new JsonObject {
        ["k"] = "callStatic", ["owner"] = owner.DeepClone(), ["calleeOwner"] = owner.DeepClone(),
        ["method"] = method["name"]!.DeepClone(), ["ret"] = method["ret"]!.DeepClone(),
        ["localMethodDefinitionSlot"] = method["localMethodDefinitionSlot"]!.DeepClone(),
        ["args"] = new JsonArray(new JsonObject { ["k"] = "const", ["type"] = Named("System.Object"), ["value"] = new JsonObject { ["a"] = "null" } })
    };
    if (typeArguments != null) call["typeArgs"] = typeArguments;
    return new JsonObject {
        ["name"] = name, ["static"] = true, ["vis"] = "public", ["override"] = false, ["virtual"] = false,
        ["params"] = new JsonArray(), ["ret"] = method["ret"]!.DeepClone(),
        ["body"] = new JsonArray(new JsonObject { ["k"] = "return", ["value"] = call })
    };
}
