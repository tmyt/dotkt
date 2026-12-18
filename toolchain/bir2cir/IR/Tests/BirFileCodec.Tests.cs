using System.Buffers;
using System.Text;
using System.Text.Json;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using MessagePack;

static partial class BirFileCodec
{
    internal static void SelfTest()
    {
        byte[] Json(BirFileDeclaration file) => BirCarrier.EncodeBody(BirCarrier.JsonV1, file, (writer, value) => value.WriteJson(writer));
        BirFileDeclaration Roundtrip(BirFileDeclaration file)
        {
            var bytes = Encode(file);
            var result = Decode(bytes);
            if (!Json(file).SequenceEqual(Json(result)) || !bytes.SequenceEqual(Encode(result)))
                throw new InvalidOperationException("BIR MessagePack changed a value, presence or deterministic ordering");
            return result;
        }
        var absent = Roundtrip(new BirFileDeclaration { FileClass = "Codec" });
        var explicitSlots = Roundtrip(new BirFileDeclaration { FileClass = "Codec", Fields = DotKt.Cir.OptionalField<BirFieldDeclaration[]>.Null,
            Methods = Array.Empty<BirFunctionDeclaration>() });
        if (absent.Fields.IsPresent || !explicitSlots.Fields.IsNull || explicitSlots.Methods.Value.Length != 0)
            throw new InvalidOperationException("BIR binary file conflated absent, null and empty fields");

        var frame = new TypeNode.Tv("method", 3);
        var opaque = new byte[] { 0, 255, 0x81, 0xa1, 0x6b, 0xc0 };
        var call = new BirCallInline { DeclarationId = "exact-id", TypeArgs = new[] { frame }, RetType = frame,
            Args = new IBirExpression[] { null, new BirLocal { Name = "input", Sty = frame }, new BirLocal { Name = "input", Sty = frame } } };
        var literals = new BirLiteral[] {
            new BirLiteral.NullLiteral(), new BirLiteral.BooleanLiteral(false), new BirLiteral.IntegerLiteral(long.MinValue),
            new BirLiteral.IntegerLiteral(long.MaxValue), new BirLiteral.UnsignedIntegerLiteral(ulong.MaxValue),
            new BirLiteral.RealLiteral(-0.0), new BirLiteral.RealLiteral(1.25),
            new BirLiteral.TextLiteral("zero\0日本\ud800|\udfff"),
            new Float32Literal(unchecked((int)0xffa01234)), new Float32Literal(int.MinValue),
            new Float64Literal(unchecked((long)0x7ff0000000001234)), new Float64Literal(long.MinValue),
        };
        var input = new BirFileDeclaration { FileClass = "Codec", Methods = new[] { new BirFunctionDeclaration {
            Name = "generic", DeclarationId = "method-id", TypeParams = new[] { new BirTypeParameter {
                Name = "T", Constraints = new[] { new TypeNode.Fqn("Box", new[] { frame }) }, Reified = true,
            } }, Params = Array.Empty<BirParameter>(), Ret = frame,
            Body = literals.Select(value => (IBirStatement)new BirExpressionStatement {
                Expr = new BirConstant { Type = new TypeNode.Fqn("kotlin.Any"), Value = value },
            }).Append(new BirExpressionStatement { Expr = new BirPrimitiveOperation {
                Op = "inc", OwnerType = new TypeNode.Fqn("kotlin.Int"), Ret = new TypeNode.Fqn("kotlin.Int"),
                Recv = new BirLocal { Name = "n" }, Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(),
            } }).Append(new BirExpressionStatement { Expr = new BirIrOperation {
                Op = "EQEQ", Args = new IBirExpression[] { new BirLocal { Name = "x", Sty = frame }, new BirLocal { Name = "y", Sty = frame } },
            } }).Append(new BirExpressionStatement { Expr = call }).ToArray(),
            Attrs = new[] { new BirAttribute { Attr = new TypeNode.Fqn("Opaque"), Args = new IBirAttributeValue[] { new BirOpaqueBytes { Bytes = opaque } } } },
        } } };
        // This current phase declaration crosses the first presence-mask word.
        input.Methods.Value[0].RetSuspendFnType = new TypeNode.Fn(true, frame, Array.Empty<TypeNode>());
        var decoded = Roundtrip(input);
        if (!decoded.StructurallyEquals(BirGraphJson.ReadFile(Json(input))))
            throw new InvalidOperationException("Wide declaration fields diverged between JSON and MessagePack");
        var equality = (BirIrOperation)((BirExpressionStatement)decoded.Methods.Value[0].Body.Value[^2]).Expr.Value;
        var valueType = new TypeNode.Fqn("kotlin.Int");
        var applied = (BirIrOperation)TypedExecutableFrames.Substitute(equality, new TypeNode[] { frame, frame, frame, valueType }, 4);
        if (applied.Op.Value != "EQEQ" || applied.Args.Value is not [BirLocal { Name.Value: "x" } x, BirLocal { Name.Value: "y" } y]
            || x.Sty.Value != valueType || y.Sty.Value != valueType || ((BirLocal)equality.Args.Value[0]).Sty.Value != frame)
            throw new InvalidOperationException("IR operation lost its role, operand order or independent generic frame");
        var decodedCall = (BirCallInline)((BirExpressionStatement)decoded.Methods.Value[0].Body.Value[^1]).Expr.Value;
        if (decodedCall.Args.Value[0] != null || decodedCall.RetType.Value != frame
            || decodedCall.DeclarationId.Value != "exact-id" || ReferenceEquals(decodedCall.Args.Value, call.Args.Value)
            || ReferenceEquals(decodedCall.Args.Value[1], decodedCall.Args.Value[2]))
            throw new InvalidOperationException("Binary BIR changed a null argument/frame/ID or shared executable identity");
        decodedCall.Args.Value[1] = new BirLocal { Name = "changed" };
        if (((BirLocal)call.Args.Value[1]).Name.Value != "input" || ((BirLocal)decodedCall.Args.Value[2]).Name.Value != "input")
            throw new InvalidOperationException("Binary executable mutation escaped its owning occurrence");

        // Every current executable kind has a concrete codec, without a dynamic IR bag.
        foreach (var type in typeof(BirGraphNode).Assembly.GetTypes().Where(type => !type.IsAbstract && type.IsSubclassOf(typeof(BirGraphNode))))
        {
            var node = (BirGraphNode)Activator.CreateInstance(type, nonPublic: true);
            if (node is BirCallInstance instance) instance.Target = BirInstanceTarget.Kotlin(frame, "selected");
            if (node is BirCallStatic statik) statik.Target = BirStaticTarget.Kotlin("selected", owner: frame);
            if (node is BirConstrainedCall constrained)
                constrained.Target = BirConstrainedTarget.Kotlin(new TypeNode.Fqn("Contract"), "selected");
            var buffer = new ArrayBufferWriter<byte>();
            var writer = new MessagePackWriter(buffer);
            FileBirMessagePack.WriteNode(ref writer, node, 0);
            writer.Flush();
            var reader = new MessagePackReader(buffer.WrittenMemory);
            var restored = FileBirMessagePack.ReadNode(ref reader);
            if (!reader.End || restored.GetType() != type)
                throw new InvalidOperationException("Missing BIR binary kind: " + node.Tag);
        }

        foreach (var target in new[] {
            """{"kind":"kotlin","owner":null,"calleeOwner":{"t":"fqn","name":"Producer"},"declarationId":"selected","nativeMethodKey":"witness"}""",
            """{"kind":"native","ownerType":{"t":"fqn","name":"Owner","assembly":"Library"},"nativeMethodKey":"method"}""",
            """{"kind":"await","owner":null,"awaitProtocol":"task","awaitResult":{"t":"fqn","name":"Result"}}""",
        })
        {
            var json = $$$"""{"k":"callStatic","target":{{{target}}},"method":"read","args":[]}""";
            var expected = (BirCallStatic)ExecutableBirCodec.ReadExpression(BirCarrier.JsonV1, Encoding.UTF8.GetBytes(json));
            foreach (var codec in new[] { BirCarrier.JsonV1, BirCarrier.MessagePackV1 })
            {
                var restored = ExecutableBirCodec.ReadExpression(codec, ExecutableBirCodec.EncodeExpression(codec, expected));
                if (!expected.StructurallyEquals((BirGraphValue)restored))
                    throw new InvalidOperationException($"Changed {codec} static selection: {target}");
            }
        }

        foreach (var target in new[] {
            """{"kind":"kotlin","owner":null,"ownerType":{"t":"fqn","name":"Owner"},"declarationId":"selected"}""",
            """{"kind":"bound","owner":null,"declarationId":"other","memberRef":{}}""",
            """{"kind":"bound","owner":{"t":"fqn","name":"Helpers"},"memberRef":{}}""",
            """{"kind":"bound","owner":{"t":"fqn","name":"Helpers"},"memberRef":{"assembly":"Lib","kind":"method","name":"read","declaringType":{"t":"fqn","name":"Helpers"},"genericArity":0,"returnType":{"t":"fqn","name":"Result"},"parameterTypes":[],"callingConvention":"instance"}}""",
            """{"kind":"kotlin","ownerType":{"t":"fqn","name":"Owner"}}""",
            """{"kind":"native","ownerType":{"t":"fqn","name":"Owner"},"nativeMethodKey":"key","declarationId":"other"}""",
            """{"kind":"inherited","ownerType":{"t":"fqn","name":"Owner"},"overrides":[]}""",
            """{"kind":"await","ownerType":{"t":"fqn","name":"Owner"},"awaitProtocol":"task"}""",
            """{"kind":"objectSlot","ownerType":{"t":"fqn","name":"Owner"},"anySlot":false}""",
            """{"kind":"iterator","ownerType":{"t":"fqn","name":"Owner"},"externalMember":{"iteratorProtocol":"iterator"}}""",
        })
        {
            foreach (var json in new[] {
                $$$"""{"k":"callInstance","target":{{{target}}},"method":"read","args":[],"recv":{"k":"this"}}""",
                $$$"""{"k":"callStatic","target":{{{target}}},"method":"read","args":[]}""",
            })
            foreach (var codec in new[] { BirCarrier.JsonV1, BirCarrier.MessagePackV1 })
            {
                var bytes = codec == BirCarrier.JsonV1 ? Encoding.UTF8.GetBytes(json) : MessagePackSerializer.ConvertFromJson(json);
                try { ExecutableBirCodec.ReadExpression(codec, bytes); }
                catch (FormatException) { continue; }
                throw new InvalidOperationException($"Invalid {codec} call target accepted: {json}");
            }
        }

        var contractApplication = new TypeNode.Fqn("Contract`1", [new TypeNode.Tv("type", 0)]) { Assembly = "Library" };
        var reference = BirMemberReference.FromPhysical(new MemberRefNode("method", "Library",
            contractApplication with { Assembly = null }, "Pick", 1, new TypeNode.Tv("method", 0),
            MemberRefNode.Instance, [new TypeNode.Tv("type", 0)]));
        var linkedTarget = BirConstrainedTarget.Kotlin(contractApplication, "selected").BindExternal(reference);
        bool RefusesRetarget(Func<BirConstrainedTarget> attempt)
        {
            try { _ = attempt(); return false; }
            catch (InvalidOperationException) { return true; }
        }
        if (!RefusesRetarget(() => linkedTarget.BindExternal(reference))
            || !RefusesRetarget(() => linkedTarget.AuthorNative("other"))
            || !RefusesRetarget(() => linkedTarget.WithLocalDefinition(new MethodDefinitionIdentity())))
            throw new InvalidOperationException("A linked constrained target can be silently rebound");
        foreach (var codec in new[] { BirCarrier.JsonV1, BirCarrier.MessagePackV1 })
        {
            foreach (var target in new[] { BirConstrainedTarget.Kotlin(contractApplication, "selected", "witness"),
                         BirConstrainedTarget.Native(contractApplication, "key"), BirConstrainedTarget.External(reference) })
            {
                var invocation = new BirConstrainedCall { Target = target, Method = "Pick", Recv = new BirLocal { Name = "r" },
                    RecvType = new TypeNode.Tv("method", 1), TypeArgs = new TypeNode[] { new TypeNode.Tv("method", 2) },
                    Args = Array.Empty<IBirExpression>() };
                var restored = ExecutableBirCodec.ReadExpression(codec, ExecutableBirCodec.EncodeExpression(codec, invocation));
                if (!invocation.StructurallyEquals((BirGraphValue)restored))
                    throw new InvalidOperationException("Constrained target changed its owner, method or receiver frame");
            }
            foreach (var target in new[] {
                """{"kind":"kotlin","iface":{"t":"fqn","name":"Contract"}}""",
                """{"kind":"native","iface":{"t":"fqn","name":"Contract"},"nativeMethodKey":"key","declarationId":"selected"}""",
                """{"kind":"external","iface":{"t":"fqn","name":"Contract"},"memberRef":{}}""",
                """{"kind":"external","iface":{"t":"fqn","name":"Contract","assembly":"Decoy"},"memberRef":{"kind":"method","assembly":"Library","declaringType":{"t":"fqn","name":"Contract"},"name":"Pick","genericArity":0,"returnType":{"t":"fqn","name":"void"},"callingConvention":"instance","parameterTypes":[]}}""",
            })
            {
                var json = $$$"""{"k":"constrainedCall","target":{{{target}}},"method":"Pick","args":[]}""";
                var bytes = codec == BirCarrier.JsonV1 ? Encoding.UTF8.GetBytes(json) : MessagePackSerializer.ConvertFromJson(json);
                try { ExecutableBirCodec.ReadExpression(codec, bytes); }
                catch (FormatException) { continue; }
                throw new InvalidOperationException($"Invalid {codec} constrained target accepted: {json}");
            }
            var local = new BirConstrainedCall {
                Target = BirConstrainedTarget.Local(contractApplication, new MethodDefinitionIdentity()), Method = "Pick",
                Args = Array.Empty<IBirExpression>()
            };
            bool refused = false;
            try { ExecutableBirCodec.EncodeExpression(codec, local); }
            catch (FormatException) { refused = true; }
            if (!refused) throw new InvalidOperationException("An embedded body exported a live local target");
            var witnessed = local with { Target = BirConstrainedTarget.Kotlin(contractApplication, "selected", "unrelated-native-method") };
            var restoredWitness = (BirConstrainedCall)ExecutableBirCodec.ReadExpression(codec, ExecutableBirCodec.EncodeExpression(codec, witnessed));
            bool rejectedWitness = false;
            try { restoredWitness.LocalMethodDefinition = new MethodDefinitionIdentity(); }
            catch (InvalidOperationException) { rejectedWitness = true; }
            if (!rejectedWitness) throw new InvalidOperationException("A local constrained call discarded a conflicting native selection");
        }

        var valid = Encode(input);
        foreach (var malformed in new[] { valid[..^1], valid.Concat(new byte[] { 0 }).ToArray(), "DOTKT\0CIR\0MSGPACK\0"u8.ToArray() })
        {
            var failed = false;
            try { Decode(malformed); }
            catch (Exception error) when (error is FormatException or MessagePackSerializationException or EndOfStreamException) { failed = true; }
            if (!failed) throw new InvalidOperationException("Malformed current BIR framing was accepted");
        }
        foreach (var fields in new[] {
            new[] { ("k", "const"), ("unknownField", "value") },
            new[] { ("k", "const"), ("k", "const") },
            new[] { ("k", "unknownKind") },
        })
        {
            var buffer = new ArrayBufferWriter<byte>();
            var writer = new MessagePackWriter(buffer);
            writer.WriteMapHeader(fields.Length);
            foreach (var (key, value) in fields) { writer.Write(key); writer.Write(value); }
            writer.Flush();
            var reader = new MessagePackReader(buffer.WrittenMemory);
            var failed = false;
            try { FileBirMessagePack.ReadNode(ref reader); }
            catch (FormatException) { failed = true; }
            if (!failed) throw new InvalidOperationException("Malformed current BIR fields/kind were accepted");
        }
        var duplicateWideJson = new Utf8JsonReader("{\"retSuspendFnType\":null,\"retSuspendFnType\":null}"u8);
        duplicateWideJson.Read();
        var rejectedWide = false;
        try { BirGraphJson.ReadBirFunctionDeclaration(ref duplicateWideJson); }
        catch (FormatException) { rejectedWide = true; }
        if (!rejectedWide) throw new InvalidOperationException("Duplicate current wide JSON declaration field was accepted");
        var wideBuffer = new ArrayBufferWriter<byte>();
        var wideWriter = new MessagePackWriter(wideBuffer);
        wideWriter.WriteMapHeader(2);
        for (var index = 0; index < 2; index++) { wideWriter.Write("retSuspendFnType"); wideWriter.WriteNil(); }
        wideWriter.Flush();
        var duplicateWideBinary = new MessagePackReader(wideBuffer.WrittenMemory);
        rejectedWide = false;
        try { FileBirMessagePack.ReadBirFunctionDeclaration(ref duplicateWideBinary); }
        catch (FormatException) { rejectedWide = true; }
        if (!rejectedWide) throw new InvalidOperationException("Duplicate current wide binary declaration field was accepted");
        Console.WriteLine("[BIR MessagePack] self-test OK (all kinds, numeric bits/UTF16, presence, exact frames/IDs, opaque bytes, independent executable mutation)");
    }
}
