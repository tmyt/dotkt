using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CirDeclarationProjection
{
    public static void SelfTestExecutable()
    {
        SelfTestTypedNullConstants();
        SelfTestEnumValueProjection();
        JsonObject Local(int binding) => new() { ["k"] = "local", ["binding"] = binding };
        const int receiverKey = 4, argumentKey = 7, conditionKey = 11, alternateKey = 16;
        var sourceLocal = Local(receiverKey);
        sourceLocal["sty"] = TypeJson.Fqn("Consumer");
        var source = new JsonObject {
            ["k"] = "var", ["name"] = "temporary", ["binding"] = argumentKey, ["type"] = TypeJson.Fqn("System.UInt64"),
            [CallEvalLowering.ValueTemporaryKey] = true, ["role"] = "argument",
            ["init"] = new JsonObject { ["k"] = "const", ["type"] = TypeJson.Fqn("System.UInt64"),
                ["value"] = -1L },
        };
        var variable = (CirVariable)ReadCirNode(source);
        if (variable.Init.Value is not CirConstant { Value: AttributeArgument.UInt64Value { Value: ulong.MaxValue } }
            || source[CallEvalLowering.ValueTemporaryKey]?.GetValue<bool>() != true
            || source["role"]?.GetValue<string>() != "argument")
            throw new InvalidOperationException("Physical executable projection changed scalar bits or its source tree");
        var encoded = JsonSerializer.Serialize<ICirStatement>(variable, AttributeJson.Options);
        var copy = JsonSerializer.Deserialize<ICirStatement>(encoded, AttributeJson.Options) as CirVariable;
        if (copy?.Init.Value is not CirConstant { Value: AttributeArgument.UInt64Value { Value: ulong.MaxValue } })
            throw new InvalidOperationException("Physical executable constant did not use the typed scalar codec");
        var call = new JsonObject {
            ["k"] = "callInstance", ["method"] = "Read", ["target"] = new JsonObject { ["ownerType"] = TypeJson.Fqn("Consumer") },
            ["recv"] = sourceLocal, ["args"] = new JsonArray(Local(argumentKey)),
            ["clrOwnerResolved"] = true, ["virtual"] = false,
            ["super"] = true, ["static"] = false, ["sty"] = TypeJson.Fqn("System.UInt64"), ["prop"] = "index-get",
            [GenericRepresentationPolicy.PhysicalDeclarationSignatureKey] = true,
            ["calleeParams"] = new JsonArray(TypeJson.Fqn("System.UInt64")),
            ["calleeRet"] = TypeJson.Fqn("System.UInt64"),
        };
        var projected = (CirCallInstance)ReadCirNode(call, receiverKey, argumentKey);
        if (projected.CalleeParams.Value.Single() != new TypeNode.Fqn("System.UInt64")
            || projected.CalleeRet.Value != new TypeNode.Fqn("System.UInt64")
            || projected.Recv is not CirLocal { Operand.Kind: CirStorageKind.Argument, Operand.Index: 0 }
            || projected.Args.Single() is not CirLocal { Operand.Kind: CirStorageKind.Argument, Operand.Index: 1 }
            || projected.Virtual.Value || call["clrOwnerResolved"]?.GetValue<bool>() != true)
            throw new InvalidOperationException("Executable projection changed exact call facts or evaluation edges");
        using var document = JsonDocument.Parse(JsonSerializer.Serialize<ICirExpression>(projected, AttributeJson.Options));
        if (document.RootElement.TryGetProperty("clrOwnerResolved", out _)
            || document.RootElement.TryGetProperty("static", out _)
            || document.RootElement.TryGetProperty(GenericRepresentationPolicy.PhysicalDeclarationSignatureKey, out _)
            || document.RootElement.TryGetProperty("sty", out _)
            || document.RootElement.TryGetProperty("prop", out _)
            || document.RootElement.TryGetProperty("super", out _)
            || document.RootElement.GetProperty("recv").TryGetProperty("sty", out _)
            || sourceLocal["sty"] is null)
            throw new InvalidOperationException("A consumed bir2cir binding marker reached physical CIR");
        var staticSource = new JsonObject {
            ["k"] = "callStatic", ["method"] = "Read", ["target"] = new JsonObject { ["owner"] = TypeJson.Fqn("Consumer") },
            ["sig"] = new JsonArray(TypeJson.Fqn("System.UInt64")),
            ["argTypes"] = new JsonArray(TypeJson.Fqn("System.UInt64")),
            ["dynRet"] = TypeJson.Fqn("System.UInt64"), ["virtual"] = false,
            ["args"] = new JsonArray(Local(argumentKey)),
        };
        var staticCall = (CirCallStatic)ReadCirNode(staticSource, argumentKey);
        var castSource = new JsonObject {
            ["k"] = "cast", ["type"] = TypeJson.Fqn("System.Object"),
            ["sty"] = TypeJson.Fqn("System.Object"), ["e"] = Local(argumentKey),
        };
        var objectSource = new JsonObject {
            ["k"] = "objMethod", ["method"] = "ToString", ["recv"] = Local(receiverKey), ["anySlot"] = true,
        };
        if (staticCall.Sig.Value.Single() != new TypeNode.Fqn("System.UInt64")
            || ReadCirNode(castSource, argumentKey) is not CirCast { Type: TypeNode.Fqn { Name: "System.Object" } }
            || ReadCirNode(objectSource, receiverKey) is not CirObjectMethod { Method: "ToString" })
            throw new InvalidOperationException("Consuming source typing facts changed an established physical operation");
        var constrainedSource = new JsonObject {
            ["k"] = "constrainedCall", ["method"] = "Read", ["localMethodDefinitionSlot"] = 0,
            ["target"] = new JsonObject { ["iface"] = TypeJson.Fqn("ISlot") },
            ["recvType"] = TypeJson.Write(new TypeNode.Tv("method", 0)), ["recv"] = Local(receiverKey),
            ["args"] = new JsonArray(), ["argTypes"] = new JsonArray(), ["calleeParams"] = new JsonArray(),
        };
        var linked = BirGraphDom.ReadBirConstrainedCall(constrainedSource);
        linked.LocalMethodDefinition = new MethodDefinitionIdentity();
        if (ProjectFixtureBody(Fixture(linked, new BirParameter { Binding = ((BirLocal)linked.Recv.Value).Binding,
                Type = new TypeNode.Tv("method", 0) }))
            is not CirConstrainedCall { Method: "Read", CalleeParams.Value.Length: 0, LocalMethodDefinitionSlot.Value: 0 })
            throw new InvalidOperationException("Consuming argument source types changed a constrained call's physical signature");
        foreach (var method in new[] { "ToString", "GetHashCode", "Equals" })
        {
            var enumCall = new JsonObject {
                ["k"] = "callInstance", ["method"] = method,
                ["target"] = new JsonObject { ["kind"] = "objectSlot", ["ownerType"] = TypeJson.Fqn("SampleEnum"), ["anySlot"] = true },
                ["recv"] = Local(receiverKey),
                ["args"] = method == "Equals" ? new JsonArray(Local(argumentKey)) : new JsonArray(),
                ["argTypes"] = method == "Equals" ? new JsonArray(TypeJson.Fqn("System.Object")) : new JsonArray(),
            };
            var statement = new BirExpressionStatement {
                Expr = OptionalField<IBirExpression>.Of(BirGraphDom.ReadBirExpression(enumCall)),
            };
            var enumFile = new BirFileDeclaration { Methods = new[] {
                new BirFunctionDeclaration { Name = "use", Body = new IBirStatement[] { statement } },
            } };
            EnumMemberBinding.Apply(enumFile, new HashSet<string> { "SampleEnum" }, (_, _, _, _, _) => false);
            // The selected Any-slot fact is retained for the later equality/Object-slot consumer.
            ((BirObjectMethod)statement.Expr.Value).AnySlot = default;
            var enumRead = (BirObjectMethod)statement.Expr.Value;
            var enumReceiver = new BirParameter { Binding = ((BirLocal)enumRead.Recv.Value).Binding, Type = new TypeNode.Fqn("SampleEnum") };
            var enumInputs = enumRead.Arg.OrDefault() is BirLocal other
                ? new[] { enumReceiver, new BirParameter { Binding = other.Binding, Type = new TypeNode.Fqn("System.Object") } }
                : new[] { enumReceiver };
            var enumSlot = (CirObjectMethod)ProjectFixtureBody(Fixture(enumRead, enumInputs));
            if (enumSlot.Method != method || enumSlot.Recv is not CirLocal { Operand.Kind: CirStorageKind.Argument, Operand.Index: 0 }
                || (method == "Equals" && enumSlot.Arg.Value is not CirLocal { Operand.Kind: CirStorageKind.Argument, Operand.Index: 1 }))
                throw new InvalidOperationException("Enum object-slot binding changed an operand or retained call-only facts");
        }
        var metadataOnly = new CirFileDeclaration {
            FileClass = "ReferenceLiteral", Types = [], Methods = [],
            Fields = new[] { new CirField {
                Name = "value", Type = new TypeNode.Fqn("kotlin.Double"),
                Init = new CirConstant { Type = new TypeNode.Fqn("kotlin.Double"), Value = new AttributeArgument.Float64Value(BitConverter.DoubleToInt64Bits(1.0)) },
            } },
        };
        var metadataPlaceholders = RefBodySquash.LowerLiteralPlaceholders(metadataOnly, new BirTypeLowering.PhysicalTypeContext(null, refBuild: true));
        if (metadataPlaceholders.Fields[0].Init.Value is not CirConstant {
            Type: TypeNode.Fqn { Name: "System.Object" }, Value: AttributeArgument.NullValue })
            throw new InvalidOperationException("A metadata-only facade literal became a native runtime value");
        var malformedOptional = new JsonObject {
            ["k"] = "callInstance", ["method"] = "Read", ["target"] = new JsonObject { ["ownerType"] = TypeJson.Fqn("Consumer") },
            ["recv"] = Local(receiverKey), ["args"] = new JsonArray(), ["virtual"] = null,
        };
        try
        {
            ReadCirNode(malformedOptional, receiverKey);
            throw new InvalidOperationException("An explicit null became a physical dispatch boolean");
        }
        catch (FormatException) { }
        var suspendType = JsonNode.Parse("""{"t":"fn","suspend":true,"params":[],"ret":{"t":"fqn","name":"kotlin.Int"}}""")!;
        foreach (var stashed in new[] { false, true })
        foreach (var expression in new JsonObject[] {
            new() { ["k"] = "cond", ["type"] = suspendType.DeepClone(), ["cond"] = Local(conditionKey),
                ["then"] = Local(argumentKey), ["else"] = Local(alternateKey) },
            new() { ["k"] = "callStatic", ["target"] = new JsonObject(), ["method"] = "keep", ["ret"] = suspendType.DeepClone(),
                ["args"] = new JsonArray(Local(argumentKey)) },
            new() { ["k"] = "callStatic", ["target"] = new JsonObject(), ["method"] = "fail", ["ret"] = TypeJson.Fqn("kotlin.Nothing"),
                ["args"] = new JsonArray() },
            new() { ["k"] = "var", ["name"] = "block", ["binding"] = 20, ["type"] = suspendType.DeepClone(), ["init"] = Local(argumentKey) },
            new() { ["k"] = "cast", ["type"] = suspendType.DeepClone(), ["e"] = Local(argumentKey) },
        })
        {
            if (stashed)
                expression[expression.ContainsKey("type") ? NullableGenericErasure.SuspendFnPre
                    : NullableGenericErasure.RetSuspendFnPre] = suspendType.ToJsonString();
            var owning = BirGraphDom.ReadNode(expression);
            var statement = owning is IBirStatement actualStatement ? actualStatement
                : (IBirStatement)new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of((IBirExpression)owning) };
            var sourceFile = new BirFileDeclaration { Methods = new[] {
                new BirFunctionDeclaration { Name = "probe", Body = new[] { statement } },
            } };
            BirTypeLowering.Apply(sourceFile, new BirTypeLowering.PhysicalTypeContext(null, aliases: new Dictionary<string, string> { ["kotlin.Nothing"] = "object" }));
            var fixture = sourceFile.Methods.Value.Single();
            fixture.Name = "probe";
            fixture.Ret = new TypeNode.Fqn("System.Void");
            var free = new HashSet<BirLocalBinding>();
            owning.Visit(child => {
                if (child is BirLocal input) free.Add(input.Binding.Value);
            });
            fixture.Params = free.Select(binding => new BirParameter {
                Binding = binding, Type = new TypeNode.Fqn("System.Object"),
            }).ToArray();
            var lowered = owning.ToDom();
            var node = ProjectFixtureBody(fixture);
            if (node.Tag != expression["k"]!.GetValue<string>()
                || lowered.AsObject().ContainsKey("suspendFnType")
                || lowered.AsObject().ContainsKey("retSuspendFnType")
                || lowered.AsObject().ContainsKey("retNothing"))
                throw new InvalidOperationException("Executable type lowering produced declaration-only positional metadata");
        }
        var interopReferences = ReferenceMetadataIndex.Build(new[] {
            typeof(object).Assembly.Location, typeof(System.Numerics.Vector3).Assembly.Location,
        }.Distinct().ToArray());
        using var eventPe = new PEReader(System.IO.File.OpenRead(typeof(AppDomain).Assembly.Location));
        var declaredEvent = typeof(AppDomain).GetEvent(nameof(AppDomain.ProcessExit));
        var eventOwner = new TypeNode.Fqn("System.AppDomain") { Assembly = typeof(AppDomain).Assembly.GetName().Name };
        foreach (var add in new[] { false, true })
        {
            var selected = add ? declaredEvent.GetAddMethod() : declaredEvent.GetRemoveMethod();
            var accessor = selected.Name;
            var key = DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKey(eventPe.GetMetadataReader(),
                MetadataTokens.MethodDefinitionHandle(selected.MetadataToken & 0xffffff));
            var receiverInput = new BirParameter { Name = "event", Type = eventOwner };
            var handlerInput = new BirParameter { Name = "event", Type = new TypeNode.Fqn("System.Object") };
            var receiver = new BirLocal { Binding = receiverInput.Binding };
            var handler = new BirLocal { Binding = handlerInput.Binding };
            BirGraphValue typedOperation = add ? new BirEventAdd {
                Type = eventOwner, Event = "DisplayOnly", Static = false, NativeDeclaringOwner = eventOwner, NativeMethodKey = key,
                Recv = OptionalField<IBirExpression>.Of(receiver), Handler = OptionalField<IBirExpression>.Of(handler), HandlerExact = true,
            } : new BirEventRemove {
                Type = eventOwner, Event = "DisplayOnly", Static = false, NativeDeclaringOwner = eventOwner, NativeMethodKey = key,
                Recv = OptionalField<IBirExpression>.Of(receiver), Handler = OptionalField<IBirExpression>.Of(handler), HandlerExact = true,
            };
            ClrMemberResolution.Apply(typedOperation, interopReferences, new HashSet<string>());
            ForeignNullableGenericCrossing.Check(typedOperation, "event-boundary");
            var projectedEvent = (ICirExpression)ProjectFixtureBody(Fixture((IBirExpression)typedOperation, receiverInput, handlerInput));
            using var physicalEvent = JsonDocument.Parse(JsonSerializer.Serialize(projectedEvent, AttributeJson.Options));
            var value = physicalEvent.RootElement;
            var member = value.GetProperty("memberRef");
            var parameter = member.GetProperty("parameterTypes").EnumerateArray().Single();
            var handlerView = value.GetProperty("handler");
            if (value.GetProperty("accessor").GetString() != accessor
                || value.GetProperty("dispatch").GetString() != "call"
                || value.GetProperty("handlerExact").GetBoolean() != true
                || member.GetProperty("kind").GetString() != "eventAccessor"
                || member.GetProperty("name").GetString() != accessor
                || parameter.GetProperty("name").GetString() != "System.EventHandler"
                || handlerView.GetProperty("k").GetString() != "cast"
                || handlerView.GetProperty("type").GetProperty("name").GetString() != "System.EventHandler"
                || handlerView.GetProperty("e").GetProperty("k").GetString() != "local"
                || handlerView.GetProperty("e").GetProperty("operand").GetProperty("kind").GetString() != "argument"
                || handlerView.GetProperty("e").GetProperty("operand").GetProperty("index").GetInt32() != 1)
                throw new InvalidOperationException("Event projection lost its exact physical accessor or handler");
            foreach (var fact in new[] { "event", "eventDeclarationId", "nativeDeclaringOwner", "nativeMethodKey",
                "delegateType", DeclarationIdentityBinding.Key, "memberVisibility" })
                if (value.TryGetProperty(fact, out _))
                    throw new InvalidOperationException("Event binding source facts reached physical CIR");
        }
        var vector = typeof(System.Numerics.Vector3);
        var component = vector.GetField(nameof(System.Numerics.Vector3.X))!;
        using var vectorPe = new PEReader(System.IO.File.OpenRead(vector.Assembly.Location));
        var componentKey = DotKt.Toolchain.RawSignatureTypeProvider<object>.FieldKey(vectorPe.GetMetadataReader(),
            (FieldDefinitionHandle)MetadataTokens.Handle(component.MetadataToken));
        var createInstance = typeof(Activator).GetMethods().Single(candidate => candidate.Name == "CreateInstance"
            && candidate.IsGenericMethodDefinition && candidate.GetParameters().Length == 0);
        using var activatorPe = new PEReader(System.IO.File.OpenRead(typeof(Activator).Assembly.Location));
        var createKey = DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKey(activatorPe.GetMetadataReader(),
            (MethodDefinitionHandle)MetadataTokens.Handle(createInstance.MetadataToken));
        foreach (var result in new[] { "System.Text.StringBuilder", "System.Single" })
        {
            var generic = result == "System.Text.StringBuilder";
            var vectorInput = new BirParameter { Type = ReferenceMetadataIndex.ClrDefinitionType(vector) };
            IBirExpression expression = generic ? new BirCallStatic {
                Target = BirStaticTarget.Native(createKey, ownerType: new TypeNode.Fqn("System.Activator")),
                Method = "CreateInstance",
                Ret = new TypeNode.Fqn(result), TypeArgs = new TypeNode[] { new TypeNode.Fqn(result) },
                Args = Array.Empty<IBirExpression>(),
            } : new BirFieldGet {
                OwnerType = ReferenceMetadataIndex.ClrDefinitionType(vector), Name = component.Name,
                NativeFieldKey = componentKey,
                Ret = new TypeNode.Fqn(result), Recv = new BirLocal { Binding = vectorInput.Binding },
            };
            var declaration = new BirFunctionDeclaration {
                Name = "nativeResult", Params = generic ? Array.Empty<BirParameter>() : new[] { vectorInput }, Body = new IBirStatement[] {
                    new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(expression) },
                },
            };
            NetInteropBinding.Apply(new BirFileDeclaration { Methods = new[] { declaration } }, interopReferences);
            var bound = (BirGraphNode)((BirExpressionStatement)declaration.Body.Value.Single()).Expr.Value;
            NetInteropBinding.BindProjectedField(bound, interopReferences, static owner => owner);
            if ((generic ? bound is not BirGenericStatic : bound is not BirFieldGet { MemberRef.HasValue: true })
                || TypedCallEvalLowering.StaticTypeOf(bound) != new TypeNode.Fqn(result))
                throw new InvalidOperationException("Interop reshaping lost the intermediate result fact before operand planning");
        }
        Console.WriteLine("[CIR executable boundary] self-test OK (scalar widths, source handoffs, exact calls, executable type lowering)");
    }

    static BirFunctionDeclaration Fixture(IBirExpression expression, params BirParameter[] inputs) => new() {
        Name = "probe", Ret = new TypeNode.Fqn("System.Void"), Static = true, Params = inputs,
        Body = new IBirStatement[] { new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(expression) } },
    };

    static void SelfTestEnumValueProjection()
    {
        var source = new JsonObject {
            ["k"] = "enumValue", ["type"] = TypeJson.Fqn("System.DayOfWeek"), ["ordinal"] = 0,
            ["physicalValue"] = "5", ["underlying"] = "System.Int32",
        };
        if (ReadCirNode(source) is not CirEnumValue { PhysicalValue.Value: "5", Underlying.Value: "System.Int32" })
            throw new InvalidOperationException("Executable enum projection lost its physical representation");
        foreach (var missing in new[] { "physicalValue", "underlying" })
        {
            var partial = (JsonObject)source.DeepClone();
            partial.Remove(missing);
            try { ReadCirNode(partial); }
            catch (InvalidOperationException error) when (error.Message.StartsWith("Executable enum value", StringComparison.Ordinal))
            { continue; }
            throw new InvalidOperationException("Executable enum projection accepted a partial physical representation");
        }
    }

    static void SelfTestTypedNullConstants()
    {
        static void Need(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Typed constant projection: " + message); }
        static void Reject(Action action)
        {
            try { action(); } catch (FormatException) { return; }
            throw new InvalidOperationException("Typed constant projection accepted a missing required value or type");
        }
        var objectType = new TypeNode.Fqn("System.Object");
        var booleanType = new TypeNode.Fqn("System.Boolean");
        var integerType = new TypeNode.Fqn("System.Int32");
        foreach (var referenceBuild in new[] { false, true })
        {
            var projection = new TypedCirProjection(new HashSet<string>(),
                new BirTypeLowering.PhysicalTypeContext(null, refBuild: referenceBuild));
            var literal = new BirLiteral.NullLiteral();
            var presentNull = new BirConstant { Type = objectType, Value = OptionalField<BirLiteral>.Null };
            var semanticNull = new BirConstant { Type = objectType, Value = literal };
            // Direct actual records: the old DOM test reader normalizes the
            // first form into the second and cannot exercise this distinction.
            foreach (var constant in new[] { presentNull, semanticNull })
            {
                var before = constant.Value;
                Need(projection.ProjectNode(constant) is CirConstant { Value: AttributeArgument.NullValue }
                    && constant.Value.Equals(before) && constant.Type.Value == objectType
                    && (before.IsNull ? constant.Value.IsPresent && constant.Value.IsNull
                        : ReferenceEquals(constant.Value.Value, literal)),
                    "valid null form was refused or its actual source presence/literal was rewritten");
            }
            var falseLiteral = new BirLiteral.BooleanLiteral(false);
            var zeroLiteral = new BirLiteral.IntegerLiteral(0);
            var falseConstant = new BirConstant { Type = booleanType, Value = falseLiteral };
            var zeroConstant = new BirConstant { Type = integerType, Value = zeroLiteral };
            Need(projection.ProjectNode(falseConstant) is CirConstant { Value: AttributeArgument.BooleanValue { Value: false } }
                && projection.ProjectNode(zeroConstant) is CirConstant { Value: AttributeArgument.Int32Value { Value: 0 } }
                && ReferenceEquals(falseConstant.Value.Value, falseLiteral) && ReferenceEquals(zeroConstant.Value.Value, zeroLiteral),
                "false/zero were treated as missing or their actual semantic literal changed");
            var nested = new BirValueBlock { Type = objectType, Stmts = Array.Empty<IBirStatement>(),
                Result = new BirCast { Type = objectType, E = new BirConditional {
                    Type = objectType, Cond = falseConstant, Then = presentNull, Else = semanticNull,
                } } };
            Need(projection.ProjectNode(nested) is CirValueBlock { Result: CirCast { E: CirConditional {
                Then: CirConstant { Value: AttributeArgument.NullValue },
                Else: CirConstant { Value: AttributeArgument.NullValue } } } }
                && presentNull.Value.IsNull && ReferenceEquals(semanticNull.Value.Value, literal),
                "nested value-block/cast/conditional lost null semantics or mutated owning operands");
            Reject(() => projection.ProjectNode(new BirConstant { Type = objectType }));
            Reject(() => projection.ProjectNode(new BirConstant { Value = OptionalField<BirLiteral>.Null }));
            Reject(() => projection.ProjectNode(new BirConstant { Type = OptionalField<TypeNode>.Null, Value = literal }));
        }
    }
}
