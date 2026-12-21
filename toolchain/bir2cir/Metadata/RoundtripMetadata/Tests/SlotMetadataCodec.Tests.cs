#nullable enable annotations
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using MessagePack;

static class SlotMetadataCodecTests
{
    internal static void Run()
    {
        const string codec = BirCarrier.BindingV1;
        const SlotMetadataTarget parameter = SlotMetadataTarget.Parameter;
        const SlotMetadataTarget result = SlotMetadataTarget.Return;
        var owner = new TypeNode.Nullable(new TypeNode.Tv("type", 0));
        var method = new TypeNode.Nullable(new TypeNode.Tv("method", 0));
        var shared = SlotMetadataCodec.Encode(new(Exact: owner, Erased: owner), parameter);
        var wire = new MessagePackReader(shared);
        if (wire.ReadMapHeader() != 3 || wire.ReadInt32() != 1 || wire.ReadArrayHeader() != 1)
            throw new InvalidOperationException("Equal slot types did not share one node");
        _ = TypeNodeMessagePack.Read(ref wire);
        if (wire.ReadInt32() != 2 || wire.ReadInt32() != 0 || wire.ReadInt32() != 4 || wire.ReadInt32() != 0 || !wire.End)
            throw new InvalidOperationException("An exact/erased slot must retain both distinct role keys");

        var exact = new TypeNode.Fn(false, owner, [method]);
        var alternate = exact with { Ctx = [] };
        var checkedCanonical = SlotMetadataCodec.Decode(codec,
            SlotMetadataCodec.Encode(new(Exact: exact, Erased: alternate), parameter), parameter);
        if (!ReferenceEquals(checkedCanonical.Exact, checkedCanonical.Erased))
            throw new InvalidOperationException("Pool equality must use the canonical TypeNode encoding");

        var suspend = new TypeNode.Fn(true, owner, [], method);
        var distinct = SlotMetadataCodec.Decode(codec,
            SlotMetadataCodec.Encode(new(owner, suspend, method, DeclarationSlotRole.ContextParameter), parameter), parameter);
        if (!TypeNodeDataEquality.Equal(distinct.Exact, owner) || !TypeNodeDataEquality.Equal(distinct.SuspendFunction, suspend)
            || !TypeNodeDataEquality.Equal(distinct.Erased, method) || distinct.Role != DeclarationSlotRole.ContextParameter)
            throw new InvalidOperationException("Scoped types or declaration role were not preserved");

        var unsorted = BirCarrier.EncodeMetadata(owner, static (ref MessagePackWriter writer, TypeNode type) => {
            writer.WriteMapHeader(3);
            writer.Write(4); writer.Write(0);
            writer.Write(2); writer.Write(0);
            writer.Write(1); writer.WriteArrayHeader(1);
            TypeNodeMessagePack.Write(ref writer, type);
        });
        var reordered = SlotMetadataCodec.Decode(codec, unsorted, SlotMetadataTarget.Field);
        if (!TypeNodeDataEquality.Equal(reordered.Exact, owner) || !ReferenceEquals(reordered.Exact, reordered.Erased))
            throw new InvalidOperationException("Slot maps must decode independently of field order");
        var bottom = SlotMetadataCodec.Encode(new(Bottom: true), result);
        if (!SlotMetadataCodec.Decode(codec, bottom, result).Bottom)
            throw new InvalidOperationException("Native fallback return lost bottom role");

        SignatureReferences(owner, method, suspend);
        WriterReferences(owner, method);
        SlotSignatureReaderTests.Run();

        Console.WriteLine("[typed slot metadata] self-test OK (local pool, separate roles and exact frames)");
    }

    private static void WriterReferences(TypeNode ownerType, TypeNode methodType)
    {
        foreach (var variant in new[] { "direct", "reorder", "birth", "generatedSource", "generatedLater", "changedFrame", "duplicate", "hidden" })
        foreach (var suspend in new[] { false, true })
        {
            const string identity = "source-method";
            var source = new BirFunctionDeclaration {
                Name = "source", DeclarationId = identity, Ret = methodType,
                TypeParams = new[] { new BirTypeParameter { Name = "M" } },
                Params = new[] {
                    new BirParameter { Name = "owner", Type = ownerType },
                    new BirParameter { Name = "method", Type = methodType },
                },
            };
            if (variant == "generatedSource") source.Generated = true;
            var original = new BirFileDeclaration {
                Types = new IBirTypeDeclaration[] { new BirClassDefinition {
                    Name = "Owner", Kind = "class", TypeParams = new[] { new BirTypeParameter { Name = "O" } },
                    Methods = new[] { source },
                } },
            };
            var capture = new SourceDeclarationSignatures();
            var file = capture.Capture([original]).Single();
            var owner = file.Types.Value.Single();
            var method = owner.Methods.Value.Single();
            if (!capture.TryGetValue(identity, out var signature)) throw new InvalidOperationException("no source capture");
            if (variant == "generatedSource" && (method.SlotSourceOrigin is not null
                || method.Params.Value.Any(parameter => parameter.SlotSourceOrigin is not null)))
                throw new InvalidOperationException("generated source acquired slot proofs");
            if (variant == "generatedLater") method.Generated = true;
            method = variant == "birth" ? (BirFunctionDeclaration)method.DeepClone() : method;
            owner.Methods = new[] { method };
            method.RoundtripDeclarationIdentity = new BirRoundtripDeclarationIdentity {
                DeclarationId = identity, DeclarationSourceName = method.Name, DeclarationSemanticSignature = signature,
            };
            var first = method.Params.Value[0];
            var second = method.Params.Value[1];
            method.RetAttrs = default;
            method.RoundtripReturnSlot = new BirPendingSlotMetadata { Exact = methodType };
            if (suspend) method.SuspendResult = methodType;
            first.RoundtripSlot = new BirPendingSlotMetadata { Exact = ownerType };
            second.RoundtripSlot = new BirPendingSlotMetadata { Exact = methodType };
            if (variant == "changedFrame")
            {
                // Another binder has the same declaration spelling and type shape.
                method.TypeParams = new[] { new BirTypeParameter { Name = "M", SlotBinderOrigin = new() } };
            }
            method.Params = variant switch {
                "direct" => new[] { first, second },
                "duplicate" => new[] { first, first with { } },
                "hidden" => new[] { first, second, first with { } },
                _ => new[] { second, first },
            };
            if (variant == "hidden") method.RoundtripDeclarationIdentity.Value.NullableWitnessIndices = new[] { 0 };

            RoundtripMetadata.FinalizeDeclarationRecords(file, runtimeMode: false);
            if (method.SlotSourceOrigin is not null || method.Params.Value.Any(p => p.SlotSourceOrigin is not null))
                throw new InvalidOperationException("slot writer left an occurrence proof behind");
            if (variant == "direct" && !suspend)
            {
                var binding = method.Attrs.Value.Single();
                var signatureRow = MemberMetadataCodec.Decode(BirCarrier.BindingV1,
                    ((BirOpaqueBytes)binding.Args.Value[1]).Bytes.Value, MemberMetadataTarget.Method, 1).Callable.Signature;
                if (method.RetAttrs.OrEmpty().Length != 0 || method.Params.Value.Any(p => p.Attrs.OrEmpty().Length != 0)
                    || !TypeNodeDataEquality.Equal(signatureRow.DirectSlot(0), methodType)
                    || !TypeNodeDataEquality.Equal(signatureRow.DirectSlot(1), ownerType)
                    || !TypeNodeDataEquality.Equal(signatureRow.DirectSlot(2), methodType))
                    throw new InvalidOperationException("Direct slots must use the declaration, without Param attributes");
                continue;
            }
            var occurrences = new List<SlotSourceOccurrence>();
            TypeNode Resolve(SlotSourceOccurrence occurrence)
            {
                occurrences.Add(occurrence);
                return occurrence.ParameterIndex is int index ? signature.Parameters[index] : signature.Return;
            }
            var values = method.Params.Value.Select(parameter =>
                Read(parameter.Attrs.Value.Single(), SlotMetadataTarget.Parameter, Resolve).Exact).ToArray();
            var expectedTypes = variant switch {
                "direct" => new[] { ownerType, methodType },
                "duplicate" => new[] { ownerType, ownerType },
                "hidden" => new[] { ownerType, methodType, ownerType },
                _ => new[] { methodType, ownerType },
            };
            if (values.Length != expectedTypes.Length || values.Where((value, i) =>
                    !TypeNodeDataEquality.Equal(value, expectedTypes[i])).Any())
                throw new InvalidOperationException("source occurrence sharing changed a slot's type");
            _ = Read(method.RetAttrs.Value.Single(), SlotMetadataTarget.Return, Resolve);
            SlotSourceOccurrence[] expected = variant switch {
                "direct" => [new(0), new(1), SlotSourceOccurrence.Return],
                "reorder" => [new(1), new(0), SlotSourceOccurrence.Return],
                "duplicate" => [SlotSourceOccurrence.Return],
                "hidden" => [new(1), SlotSourceOccurrence.Return],
                _ => [],
            };
            if (!occurrences.SequenceEqual(expected))
                throw new InvalidOperationException($"Incorrect signature reference eligibility: {variant}");
            var member = method.Attrs.Value.Single(attribute =>
                attribute.Attr.OrDefault() is TypeNode.Fqn { Name: MemberMetadataCodec.AttributeName });
            var logicalResult = MemberMetadataCodec.Decode(BirCarrier.BindingV1,
                ((BirOpaqueBytes)member.Args.Value[1]).Bytes.Value, MemberMetadataTarget.Method, 1).SuspendResult;
            if (!suspend)
            {
                if (logicalResult != null) throw new InvalidOperationException("ordinary method acquired a suspend result");
                continue;
            }
            if ((logicalResult is MemberSuspendResult.SourceReturn) != expected.Contains(SlotSourceOccurrence.Return)
                || logicalResult is MemberSuspendResult.Literal literal && !TypeNodeDataEquality.Equal(literal.Type, methodType)
                || logicalResult is null)
                throw new InvalidOperationException($"Incorrect logical result occurrence eligibility: {variant}");
        }

        static SlotMetadata Read(BirAttribute attribute, SlotMetadataTarget target, Func<SlotSourceOccurrence, TypeNode> resolve) =>
            SlotMetadataCodec.Decode(BirCarrier.BindingV1, ((BirOpaqueBytes)attribute.Args.Value[1]).Bytes.Value, target, resolve);
    }

    private static void SignatureReferences(TypeNode owner, TypeNode method, TypeNode suspend)
    {
        const string codec = BirCarrier.BindingV1;
        const SlotMetadataTarget parameter = SlotMetadataTarget.Parameter;
        const SlotMetadataTarget result = SlotMetadataTarget.Return;
        var sourceParameter = new SlotSourceOccurrence(2);
        var reference = new SlotSignatureNode(sourceParameter, owner);
        var shared = SlotMetadataCodec.Encode(new(Exact: owner, Erased: owner), parameter, reference);
        var wire = new MessagePackReader(shared);
        if (wire.ReadMapHeader() != 2) throw new InvalidOperationException("Shared source refs still use a local pool");
        foreach (var role in new[] { 2, 4 })
            if (wire.ReadInt32() != role || wire.ReadArrayHeader() != 2
                || wire.ReadString() != "param" || wire.ReadInt32() != 2)
                throw new InvalidOperationException("An explicit source parameter did not retain both roles");
        if (!wire.End) throw new InvalidOperationException("Local data followed the source reference");

        var calls = 0;
        TypeNode Resolve(SlotSourceOccurrence occurrence)
        {
            if (occurrence != sourceParameter) throw new InvalidOperationException("Source ordinal changed");
            calls++;
            return owner;
        }
        var decoded = SlotMetadataCodec.Decode(codec, shared, parameter, Resolve);
        if (calls != 1 || !ReferenceEquals(decoded.Exact, owner) || !ReferenceEquals(decoded.Erased, owner))
            throw new InvalidOperationException("The same source occurrence was lost or resolved twice");
        var mixed = SlotMetadataCodec.Decode(codec, SlotMetadataCodec.Encode(new(owner, suspend, method),
            parameter, reference), parameter, Resolve);
        if (!ReferenceEquals(mixed.Exact, owner) || !TypeNodeDataEquality.Equal(mixed.Erased, method)
            || !TypeNodeDataEquality.Equal(mixed.SuspendFunction, suspend))
            throw new InvalidOperationException("Matching and nonmatching scopes did not retain independent references");
        var returned = SlotMetadataCodec.Encode(new(Erased: method), result, new(SlotSourceOccurrence.Return, method));
        var exactReturn = SlotMetadataCodec.Decode(codec, returned, result, occurrence =>
            occurrence == SlotSourceOccurrence.Return ? method : throw new FormatException());
        if (!ReferenceEquals(exactReturn.Erased, method) || exactReturn.Exact is not null)
            throw new InvalidOperationException("Sharing an erased return added or removed a semantic role");

        Reject(shared, parameter); // No exact declaring signature available.
        Reject(shared, result, Resolve);
        Reject(shared, SlotMetadataTarget.Field, Resolve);

        static void Reject(byte[] bytes, SlotMetadataTarget target, Func<SlotSourceOccurrence, TypeNode>? resolve = null)
        {
            try { _ = SlotMetadataCodec.Decode(BirCarrier.BindingV1, bytes, target, resolve); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Malformed current source occurrence was accepted");
        }
    }
}
