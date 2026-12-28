using System.Buffers;
using System.Text;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using MessagePack;

static partial class BirFileCodec
{
    internal static void InMemoryLoweringTest()
    {
        // Nested logical values use the same storage on each invocation.
        var type = new TypeNode.Fqn("System.Tuple`1", [new TypeNode.Fqn("kotlin.CharSequence")]);
        var source = new BirFileDeclaration { FileClass = "MemoryKt",
            Fields = new[] { new BirFieldDeclaration { Name = "text", Type = type, Static = true } },
            Methods = Array.Empty<BirFunctionDeclaration>(), Types = Array.Empty<IBirTypeDeclaration>() };
        var bytes = Encode(source);
        var core = typeof(object).Assembly.Location;
        string[] references = [core, Path.Combine(Path.GetDirectoryName(core)!, "System.Runtime.dll")];
        static CirFileDeclaration MemoryFile(
            IReadOnlyList<(string OutputName, CirFileDeclaration Model)> files, string nestedType)
        {
            var file = files.Single(f => f.OutputName == "memory.cir.json");
            if (file.Model.FileClass != "MemoryKt" || file.Model.Fields.Single().Name != "text"
                || files.Count(f => f.OutputName == "000-dotkt-roundtrip-attrs.cir.json") != 1
                || file.Model.Fields.Single().Type is not TypeNode.Fqn { Args: [TypeNode.Fqn element] }
                || element.Name != nestedType)
                throw new InvalidOperationException("In-memory lowering lost a declaration or nested text representation");
            return file.Model;
        }
        CirFileDeclaration Lower(BirBuffer input) => MemoryFile(Bir2Cir.Lower([input], references), "System.Object");

        var first = Lower(new BirBuffer("memory", bytes, BirFormat.MessagePack));
        var snapshot = CirFileCodec.Encode(first);
        // A reserved output name fails after lowering. Retry the same BIR under a new name.
        try
        {
            Bir2Cir.Lower([new BirBuffer("000-dotkt-roundtrip-attrs", bytes, BirFormat.MessagePack)], references);
            throw new InvalidOperationException("Expected a synthetic output name collision");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("reserved synthetic CIR name")) { }
        // A misleading suffix must never select the host codec.
        var json = BirCarrier.EncodeBody(BirCarrier.JsonV1, source, (writer, value) => value.WriteJson(writer));
        var retry = Lower(new BirBuffer("memory.bir.msgpack", json, BirFormat.Json));
        if (ReferenceEquals(first.Fields, retry.Fields) || !snapshot.SequenceEqual(CirFileCodec.Encode(first)))
            throw new InvalidOperationException("In-memory lowering reused or mutated an earlier result");

        var input = new BirBuffer("memory", bytes, BirFormat.MessagePack);
        // Both modules use the same input, facade, and field names, but have different field types.
        var alternate = input with { Content = Encode(source with {
            Fields = new[] { source.Fields.Value.Single() with {
                Type = new TypeNode.Fqn("System.Tuple`1", [new TypeNode.Fqn("System.String")]),
            } },
        }) };
        var alternateOneShot = MemoryFile(Bir2Cir.Lower([alternate], references), "System.String");
        static MemberRefNode EqualsRef(CirFileDeclaration file) => file.WellKnownRefs.Value["Object.Equals"];
        var baseline = EqualsRef(first);
        var expectedRef = baseline with { ParameterTypes = [.. baseline.ParameterTypes] };
        void CheckSessionResult(CirFileDeclaration actual, CirFileDeclaration oneShot)
        {
            if (actual.Fields.Single().Type != oneShot.Fields.Single().Type || EqualsRef(actual) != expectedRef)
                throw new InvalidOperationException("Session lowering disagreed with one-shot lowering");
        }

        using var session = Bir2Cir.CreateSession(new BirLoweringOptions { CompileReferences = references });
        var outputs = session.Lower([input]);
        var hosted = MemoryFile(outputs, "System.Object");
        CheckSessionResult(hosted, first);
        var editedParameter = new TypeNode.Fqn("System.Int32");
        EqualsRef(hosted).ParameterTypes[0] = editedParameter;
        if (EqualsRef(outputs.Single(f => f.OutputName == "000-dotkt-roundtrip-attrs.cir.json").Model) != expectedRef)
            throw new InvalidOperationException("Editing a returned signature changed another output file");
        var alternateHosted = MemoryFile(session.Lower([alternate]), "System.String");
        CheckSessionResult(alternateHosted, alternateOneShot);
        try
        {
            session.Lower([alternate with { Name = "000-dotkt-roundtrip-attrs" }]);
            throw new InvalidOperationException("Expected a synthetic output name collision");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("reserved synthetic CIR name")) { }
        var next = MemoryFile(session.Lower([new BirBuffer("memory", json, BirFormat.Json)]), "System.Object");
        CheckSessionResult(next, first);
        session.Dispose();
        if (hosted.Fields.Single().Type != first.Fields.Single().Type
            || EqualsRef(hosted) != (expectedRef with { ParameterTypes = [editedParameter] }))
            throw new InvalidOperationException("Later session calls changed an earlier result owned by the host");
        CheckSessionResult(alternateHosted, alternateOneShot);
        try
        {
            session.Lower([input]);
            throw new InvalidOperationException("A disposed lowering session accepted a module");
        }
        catch (ObjectDisposedException) { }
    }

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
        var xParameter = new BirParameter { Name = "input", Type = frame };
        var yParameter = new BirParameter { Name = "input", Type = frame };
        var call = new BirCallInline { DeclarationId = "exact-id", TypeArgs = new[] { frame }, RetType = frame,
            Args = new IBirExpression[] { null, new BirLocal { Binding = xParameter.Binding, Sty = frame },
                new BirLocal { Binding = xParameter.Binding, Sty = frame } } };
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
            } }, Params = new[] { xParameter, yParameter }, Ret = frame,
            Body = literals.Select(value => (IBirStatement)new BirExpressionStatement {
                Expr = new BirConstant { Type = new TypeNode.Fqn("kotlin.Any"), Value = value },
            }).Append(new BirExpressionStatement { Expr = new BirPrimitiveOperation {
                Op = "inc", OwnerType = new TypeNode.Fqn("kotlin.Int"), Ret = new TypeNode.Fqn("kotlin.Int"),
                Recv = new BirLocal { Binding = xParameter.Binding }, Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(),
            } }).Append(new BirExpressionStatement { Expr = new BirIrOperation {
                Op = "EQEQ", Args = new IBirExpression[] { new BirLocal { Binding = xParameter.Binding, Sty = frame },
                    new BirLocal { Binding = yParameter.Binding, Sty = frame } },
            } }).Append(new BirExpressionStatement { Expr = call }).ToArray(),
            Attrs = new[] { new BirAttribute { Attr = new TypeNode.Fqn("Opaque"), Args = new IBirAttributeValue[] { new BirOpaqueBytes { Bytes = opaque } } } },
        } } };
        // This current phase declaration crosses the first presence-mask word.
        input.Methods.Value[0].RetSuspendFnType = new TypeNode.Fn(true, frame, Array.Empty<TypeNode>());
        var decoded = Roundtrip(input);
        var jsonDecoded = BirGraphJson.ReadFile(Json(input));
        if (!Json(decoded).SequenceEqual(Json(jsonDecoded)))
            throw new InvalidOperationException("Wide declaration fields diverged between JSON and MessagePack");
        var method = decoded.Methods.Value[0];
        var equality = (BirIrOperation)((BirExpressionStatement)method.Body.Value[^2]).Expr.Value;
        var jsonMethod = jsonDecoded.Methods.Value[0];
        var jsonEquality = (BirIrOperation)((BirExpressionStatement)jsonMethod.Body.Value[^2]).Expr.Value;
        if (method.Params.Value[0].Binding == xParameter.Binding || method.Params.Value[0].Binding == jsonMethod.Params.Value[0].Binding
            || jsonMethod.Params.Value[0].Binding != ((BirLocal)jsonEquality.Args.Value[0]).Binding
            || jsonMethod.Params.Value[1].Binding != ((BirLocal)jsonEquality.Args.Value[1]).Binding
            || method.Params.Value[0].Binding == method.Params.Value[1].Binding)
            throw new InvalidOperationException("Independent BIR roots shared a binding or conflated equal display names");
        var valueType = new TypeNode.Fqn("kotlin.Int");
        var applied = (BirIrOperation)TypedExecutableFrames.Substitute(equality, new TypeNode[] { frame, frame, frame, valueType }, 4);
        if (applied.Op.Value != "EQEQ" || applied.Args.Value is not [BirLocal x, BirLocal y]
            || x.Binding != method.Params.Value[0].Binding || y.Binding != method.Params.Value[1].Binding
            || x.Sty.Value != valueType || y.Sty.Value != valueType || ((BirLocal)equality.Args.Value[0]).Sty.Value != frame)
            throw new InvalidOperationException("IR operation lost its role, operand order or independent generic frame");
        var decodedCall = (BirCallInline)((BirExpressionStatement)method.Body.Value[^1]).Expr.Value;
        if (decodedCall.Args.Value[0] != null || decodedCall.RetType.Value != frame
            || decodedCall.DeclarationId.Value != "exact-id" || ReferenceEquals(decodedCall.Args.Value, call.Args.Value)
            || ReferenceEquals(decodedCall.Args.Value[1], decodedCall.Args.Value[2]))
            throw new InvalidOperationException("Binary BIR changed a null argument/frame/ID or shared executable identity");
        decodedCall.Args.Value[1] = new BirLocal { Binding = y.Binding };
        if (((BirLocal)call.Args.Value[1]).Binding != xParameter.Binding || ((BirLocal)decodedCall.Args.Value[2]).Binding != x.Binding)
            throw new InvalidOperationException("Binary executable mutation escaped its owning occurrence");

        // Every current executable kind has a concrete codec, without a dynamic IR bag.
        foreach (var type in typeof(BirGraphNode).Assembly.GetTypes().Where(type => !type.IsAbstract && type.IsSubclassOf(typeof(BirGraphNode))))
        {
            var node = (BirGraphNode)Activator.CreateInstance(type, nonPublic: true);
            if (node is BirCallInstance instance) instance.Target = BirInstanceTarget.Kotlin(frame, "selected");
            if (node is BirCallStatic statik) statik.Target = BirStaticTarget.Kotlin("selected", owner: frame);
            if (node is BirConstrainedCall constrained)
                constrained.Target = BirConstrainedTarget.Kotlin(new TypeNode.Fqn("Contract"), "selected");
            if (node is BirLocal read) read.Binding = xParameter.Binding;
            if (node is BirSetLocal store) store.Binding = xParameter.Binding;
            var buffer = new ArrayBufferWriter<byte>();
            var writer = new MessagePackWriter(buffer);
            FileBirMessagePack.Plain.WriteNode(ref writer, node, 0);
            writer.Flush();
            var reader = new MessagePackReader(buffer.WrittenMemory);
            var restored = FileBirMessagePack.Plain.ReadNode(ref reader);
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
                var invocation = new BirConstrainedCall { Target = target, Method = "Pick", Recv = new BirThis(),
                    RecvType = new TypeNode.Tv("method", 1), TypeArgs = new TypeNode[] { new TypeNode.Tv("method", 2) },
                    Args = Array.Empty<IBirExpression>() };
                var restored = ExecutableBirCodec.ReadExpression(codec, ExecutableBirCodec.EncodeExpression(codec, invocation));
                if (!invocation.StructurallyEquals((BirGraphValue)restored))
                    throw new InvalidOperationException("Constrained target changed its owner, method or receiver frame");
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
        Console.WriteLine("[BIR MessagePack] self-test OK (all kinds, numeric bits/UTF16, presence, exact frames/IDs, opaque bytes, independent executable mutation)");
    }
}
