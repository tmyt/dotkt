using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using MessagePack;

// Executable carriers share the file codecs' owning phase vocabulary and the
// declared codec dispatch, without an intermediate executable DOM graph.
static class ExecutableBirCodec
{
    internal const string Codec = BirCarrier.MessagePackV1;

    // MethodDefs own inline bodies or constructor adapters. Parameter rows
    // additionally carry the source argument index, not the physical sequence.
    internal const int DeclarationBody = -1;

    internal static void LinkBodies(BirFileDeclaration file, IReadOnlyDictionary<string, string> definitions,
        StdlibDefinitionScope stdlibDefinitions)
    {
        void Link(BirAttribute[] attributes, bool constructor = false)
        {
            foreach (var attribute in attributes)
            {
                if (attribute.Attr.OrDefault() is not TypeNode.Fqn { Name: CompilerCarrierCatalog.Body } ||
                    attribute.AttrExternal.OrDefault()) continue;
                var bytes = (BirOpaqueBytes)attribute.Args.Value[2];
                var content = bytes.Bytes.Value;
                BirGraphValue body = constructor ? ConstructorAdapterCarrier.Decode(Codec, content)
                    : DefaultBirCarrier.IsDefault(attribute) ? (BirGraphValue)ReadExpression(Codec, content)
                    : ReadInline(Codec, content);
                new EmbeddedBirMessagePack(definitions, stdlibDefinitions).Publish(bytes, body);
            }
        }
        var types = file.Types.OrEmpty();
        foreach (var method in file.Methods.OrEmpty().Concat(types.SelectMany(t => t.Methods.OrEmpty())))
        {
            Link(method.Attrs.OrEmpty());
            foreach (var parameter in method.Params.OrEmpty()) Link(parameter.Attrs.OrEmpty());
        }
        foreach (var ctor in types.SelectMany(t => t.Ctors.OrEmpty()))
        {
            Link(ctor.Attrs.OrEmpty(), constructor: true);
            foreach (var parameter in ctor.Params.OrEmpty()) Link(parameter.Attrs.OrEmpty());
        }
    }

    internal static BirAttribute Carrier(byte[] payload, int parameter = DeclarationBody) => new()
    {
        Attr = new TypeNode.Fqn(CompilerCarrierCatalog.Body),
        LocalCtorIndex = RoundtripMetadata.CompilerCarrierConstructorIndex,
        ArgTypes = new TypeNode[] { new TypeNode.Fqn("System.Int32"), new TypeNode.Fqn("System.String"),
            new TypeNode.Array(new TypeNode.Fqn("System.Byte")) },
        Args = new IBirAttributeValue[] {
            new BirConstant { Type = new TypeNode.Fqn("System.Int32"), Value = new BirLiteral.IntegerLiteral(parameter) },
            new BirConstant { Type = new TypeNode.Fqn("System.String"), Value = new BirLiteral.TextLiteral(Codec) },
            new BirOpaqueBytes { Bytes = payload },
        },
    };

    internal static byte[] EncodeExpression(string codec, IBirExpression body) => BirCarrier.EncodeBody(
        codec, body, (writer, value) => ((BirGraphValue)value).WriteJson(writer),
        (ref MessagePackWriter writer, IBirExpression value) => EmbeddedBirMessagePack.Plain.WriteBirExpression(ref writer, value, 0));

    internal static IBirExpression ReadExpression(string codec, byte[] content, Guid? module = null,
        StdlibDefinitionScope stdlibDefinitions = null) => BirCarrier.DecodeBody(
        codec, content, BirGraphJson.ReadBirExpression, new EmbeddedBirMessagePack(module, stdlibDefinitions).ReadBirExpression);

    internal static byte[] EncodeInline(string codec, BirInlinePayload body) => BirCarrier.EncodeBody(
        codec, body, (writer, value) => value.WriteJson(writer),
        (ref MessagePackWriter writer, BirInlinePayload value) => EmbeddedBirMessagePack.Plain.WriteBirInlinePayload(ref writer, value, 0));

    internal static BirInlinePayload ReadInline(string codec, byte[] content, Guid? module = null,
        StdlibDefinitionScope stdlibDefinitions = null) => BirCarrier.DecodeBody(
        codec, content, BirGraphJson.ReadBirInlinePayload, new EmbeddedBirMessagePack(module, stdlibDefinitions).ReadBirInlinePayload);

    // Conflict checks are not graph hand-offs. Compare the canonical logical
    // encoding only when duplicate declarations actually need to be compared.
    internal static bool SameInline(BirInlinePayload left, BirInlinePayload right) => ReferenceEquals(left, right)
        || EncodeInline(Codec, left).AsSpan().SequenceEqual(EncodeInline(Codec, right));

    internal static bool SameDefaults(IReadOnlyDictionary<int, IBirExpression> first,
        IReadOnlyDictionary<int, IBirExpression> second)
    {
        if (first.Count != second.Count) return false;
        foreach (var (position, expression) in first)
            if (!second.TryGetValue(position, out var other) || !ReferenceEquals(expression, other)
                && !EncodeExpression(Codec, expression).AsSpan().SequenceEqual(EncodeExpression(Codec, other))) return false;
        return true;
    }

    internal static void SelfTest()
    {
        var text = new TypeNode.Fqn("kotlin.String");
        var frame = new TypeNode.Tv("method", 1);
        var suspendShape = new TypeNode.Fn(true, new TypeNode.Nullable(frame), new TypeNode[] { frame });
        // The same spelling can be a program string or structured BIR. Assert
        // the wire token types independently of the round-tripping reader.
        var spelling = TypeNode.ToJson(frame);
        var typedParameter = new BirParameter { Name = spelling, KotlinType = frame };
        var wire = BirCarrier.EncodeMetadata(typedParameter, (ref MessagePackWriter writer, BirParameter parameter) =>
            EmbeddedBirMessagePack.Plain.WriteBirParameter(ref writer, parameter, 0));
        var fields = BirCarrier.DecodeMetadata(Codec, wire);
        if (fields["name"]?.GetValue<string>() != spelling || fields["kotlinType"] is not JsonObject typeMap
            || typeMap["t"]?.GetValue<string>() != "tv")
            throw new InvalidOperationException("Embedded BIR conflated a string with a type record");
        var selection = new BirCallInstance {
            Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("Parent", [frame]), "read-id", "native-witness",
                new[] { new BirOverride { Owner = new TypeNode.Fqn("Base", [frame]), DeclarationId = "base-id" } }),
            Method = "read", Recv = new BirThis(), Args = Array.Empty<IBirExpression>(),
        };
        var defaultLocal = new BirVariable { Name = "value", Type = text, Init = new BirConstant {
            Type = text, Value = new BirLiteral.TextLiteral("a\ud800b\udfff"),
        } };
        var sourceDefault = new BirValueBlock {
            Type = text,
            Stmts = new IBirStatement[] { new BirSourcePoint { Span = new BirSourceSpan { F = "producer.kt", L = 3 } }, defaultLocal },
            Result = new BirLocal { Binding = defaultLocal.Binding },
        };
        var valueParam = new BirParameter { Name = "value", Type = frame };
        var actionParam = new BirParameter { Name = "action", Type = suspendShape, SuspendFnTypePre = suspendShape };
        var liftedParam = new BirParameter { Name = "action", Type = suspendShape, SuspendFnTypePre = suspendShape };
        var source = new BirInlinePayload {
            V = 1, Fqn = "Sample.Owner.read", Owner = "Sample.Owner", FileClass = OptionalField<string>.Null,
            Recv = "none", Static = true, DeclarationId = "exact-declaration",
            TypeParams = new[] { new BirTypeParameter { Name = "O" }, new BirTypeParameter { Name = "T", Reified = true } },
            Params = new[] { valueParam,
                new BirParameter { Name = "text", Type = text, Attrs = new[] { DefaultBirCarrier.Create(1, sourceDefault) } },
                actionParam },
            Ret = frame, Body = new IBirStatement[] { new BirReturn { Value = new BirLocal { Binding = valueParam.Binding, Sty = frame } } },
            Lifted = new[] { new BirFunctionDeclaration { Name = "lifted", Static = true, Generated = true,
                NullableRepresentationFrame = new NullableRepresentationFrame(2, new[] { 1 },
                    new[] { 3, 0, 2, 1, 4, 5, 6 }, new[] { 0 }, new[] { 1 },
                    nonNullElementIndices: new[] { 0 }, nonNullIndices: new[] { 1 }),
                Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Fqn("kotlin.Double"),
                Body = new IBirStatement[] { new BirReturn { Value = new BirConstant {
                    Type = new TypeNode.Fqn("kotlin.Double"), Value = new Float64Literal(unchecked((long)0xfff800000000002aUL)) } } } },
                new BirFunctionDeclaration { Name = "readAction", Static = true, Generated = true,
                    TypeParams = new[] { new BirTypeParameter { Name = "O" }, new BirTypeParameter { Name = "T" } },
                Params = new[] { liftedParam },
                    Ret = suspendShape, RetSuspendFnTypePre = suspendShape,
                Body = new IBirStatement[] { new BirReturn { Value = new BirLocal { Binding = liftedParam.Binding, Sty = suspendShape } } } } },
        };
        foreach (var codec in new[] { BirCarrier.JsonV1, BirCarrier.MessagePackV1, BirCarrier.MessagePackDeflateV1 })
        {
            var restored = ReadInline(codec, EncodeInline(codec, source));
            var selected = (BirCallInstance)ReadExpression(codec, EncodeExpression(codec, selection));
            var clone = (BirCallInstance)selected.DeepClone();
            clone.RewriteTypeFieldsInPlace(t => t is TypeNode.Fqn fqn ? fqn with { Args = [text] } : t);
            clone.Overrides.Value[0].DeclarationId = "changed";
            if (!selected.StructurallyEquals(selection) || selected.Target.Kind.Value != "kotlin"
                || clone.OwnerType.Value is not TypeNode.Fqn { Args: [var arg] } || arg != text
                || clone.DeclarationId.Value != "read-id" || clone.NativeMethodKey.Value != "native-witness")
                throw new InvalidOperationException("Instance selection lost its applied owner, witness or occurrence");
            if (!JsonNode.DeepEquals(restored.ToDom(), source.ToDom()) || !SameInline(restored, source)
                || restored.Ret.Value != frame || !restored.FileClass.IsNull)
                throw new InvalidOperationException("Executable carrier lost frames, values or presence");
            var liftedFrame = restored.Lifted.Value[0].NullableRepresentationFrame.Value;
            if (!liftedFrame.PhysicalOrder.SequenceEqual(new[] { 3, 0, 2, 1, 4, 5, 6 })
                || !liftedFrame.NonNullElementIndices.SequenceEqual(new[] { 0 })
                || !liftedFrame.NonNullIndices.SequenceEqual(new[] { 1 }))
                throw new InvalidOperationException("Executable carrier lost its lifted method frame");
            if (!suspendShape.Equals(restored.Params.Value[2].SuspendFnTypePre.Value)
                || !suspendShape.Equals(restored.Lifted.Value[1].RetSuspendFnTypePre.Value)
                || !suspendShape.Equals(restored.Lifted.Value[1].Params.Value[0].SuspendFnTypePre.Value))
                throw new InvalidOperationException("Executable carrier lost a pre-erasure suspend signature");
            var first = restored.ToDom();
            var second = restored.ToDom();
            first["body"][0]["value"]["binding"] = 500;
            var restoredValue = restored.Params.Value[0].Binding;
            var restoredLift = restored.Lifted.Value[1];
            if (second["body"][0]["value"]["binding"].GetValue<int>() != second["params"][0]["binding"].GetValue<int>()
                || ((BirLocal)((BirReturn)restored.Body.Value[0]).Value.Value).Binding != restoredValue
                || ((BirLocal)((BirReturn)restoredLift.Body.Value[0]).Value.Value).Binding != restoredLift.Params.Value[0].Binding
                || restoredValue == valueParam.Binding || restored.Params.Value[2].Binding == restoredLift.Params.Value[0].Binding)
                throw new InvalidOperationException("Executable carrier materializations share mutable nodes");
            var defaultBody = (BirGraphValue)ReadExpression(codec, EncodeExpression(codec, sourceDefault));
            if (!JsonNode.DeepEquals(defaultBody.ToDom(), sourceDefault.ToDom()))
                throw new InvalidOperationException("Default codec changed UTF16 or source facts");
        }
        var preparedCall = new BirCallInline {
            Recvs = new BirInlineReceivers { DispatchOwnerTypeArgs = new TypeNode[] { frame } },
            PreparedDefaults = new IBirExpression[] { null, new BirDefaultParameter { Idx = 1 } },
        };
        var captured = new BirNewClosure {
            ClosureType = new TypeNode.Fqn("Captured"), Method = "invoke", Captures = Array.Empty<IBirExpression>(),
            FuncType = new TypeNode.Fn(false, text, Array.Empty<TypeNode>()),
            SynthClass = new BirClosureDefinition {
                Name = "Captured", OuterTypeParamCount = 2,
                TypeParams = new[] { new BirTypeParameter { Name = "O" }, new BirTypeParameter { Name = "T" } },
                Fields = Array.Empty<BirCaptureDescriptor>(), Params = Array.Empty<BirLambdaParameter>(), Ret = text,
                Body = new IBirStatement[] { new BirReturn { Value = new BirConstant {
                    Type = text, Value = new BirLiteral.TextLiteral("captured") } } },
            },
        };
        foreach (var codec in new[] { BirCarrier.JsonV1, BirCarrier.MessagePackV1, BirCarrier.MessagePackDeflateV1 })
        {
            var prepared = (BirCallInline)ReadExpression(codec,
                EncodeExpression(codec, preparedCall));
            if (prepared.Recvs.Value.DispatchOwnerTypeArgs.Value[0] != frame
                || prepared.PreparedDefaults.Value.Length != 2 || prepared.PreparedDefaults.Value[0] != null
                || prepared.PreparedDefaults.Value[1] is not BirDefaultParameter { Idx.Value: 1 })
                throw new InvalidOperationException("Executable carrier lost prepared default or dispatch owner facts");
            var capture = (BirNewClosure)ReadExpression(codec, EncodeExpression(codec, captured));
            if (capture.SynthClass.Value.OuterTypeParamCount.Value != 2
                || capture.SynthClass.Value.TypeParams.Value.Length != 2)
                throw new InvalidOperationException("Executable carrier lost a closure's enclosing generic frame");
        }
        var outgoing = (BirInlinePayload)source.DeepClone();
        MaterializedBirPayload.HideSourceSpans(outgoing);
        var hidden = ReadInline(Codec, EncodeInline(Codec, outgoing));
        var defaultAttribute = hidden.Params.Value[1].Attrs.Value[0];
        if (DefaultBirCarrier.Decode(defaultAttribute) is not BirValueBlock {
                Stmts.Value: [BirSourcePoint { Span.IsPresent: false }, BirVariable decodedDefault],
                Result.Value: BirLocal defaultUse }
            || defaultUse.Binding != decodedDefault.Binding || defaultUse.Binding == hidden.Params.Value[0].Binding
            || sourceDefault.Stmts.Value[0] is not BirSourcePoint { Span.HasValue: true }
            || defaultAttribute.Args.Value[1] is not BirConstant { Value.Value: BirLiteral.TextLiteral { Value: Codec } })
            throw new InvalidOperationException("Executable carrier rewrote source ownership or lost nested codec identity");
        var adapterBinding = new BirLocalBinding();
        var adapter = new BirConstructorAdapterPayload {
            Parameters = new[] { adapterBinding }, Signature = new[] { text }, Statements = Array.Empty<IBirStatement>(),
            Arguments = new IBirExpression[] { new BirLocal { Binding = adapterBinding } }, TerminalSignature = new[] { text },
        };
        foreach (var codec in new[] { BirCarrier.JsonV1, BirCarrier.MessagePackV1, BirCarrier.MessagePackDeflateV1 })
        {
            var restored = ConstructorAdapterCarrier.Decode(codec, ConstructorAdapterCarrier.Encode(codec, adapter));
            if (restored.Parameters.Value[0] == adapterBinding
                || restored.Parameters.Value[0] != ((BirLocal)restored.Arguments.Value[0]).Binding.Value)
                throw new InvalidOperationException("Constructor adapter did not preserve the selected formal in its own key space");
        }
        foreach (var codec in new[] { BirCarrier.MessagePackV1, BirCarrier.MessagePackDeflateV1 })
        foreach (var literal in new BirLiteral[] { new Float32Literal(unchecked((int)0x80000000)),
                     new Float64Literal(unchecked((long)0x7ff8000000000042UL)),
                     new BirLiteral.IntegerLiteral(long.MinValue), new BirLiteral.UnsignedIntegerLiteral(ulong.MaxValue) })
        {
            var expression = new BirConstant { Type = new TypeNode.Fqn("kotlin.Any"), Value = literal };
            var restored = (BirConstant)ReadExpression(codec, EncodeExpression(codec, expression));
            if (restored.Value.Value != literal)
                throw new InvalidOperationException("Executable binary carrier changed scalar bits");
        }
        Console.WriteLine("[executable BIR codecs] self-test OK (inline/default JSON+MessagePack, frames, UTF16/bits, opaque nested defaults, independent materializations)");
    }
}
