using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    internal static void TypeHeaderSelfTest()
    {
        var user = HeaderMarker("Probe.UserAttribute");
        var frame = new NullableRepresentationFrame(2, Array.Empty<int>(), new[] { 1, 0 });
        var source = new SourceTypeFacts(new Dictionary<int, TypeNode[]> { [0] = new[] { new TypeNode.Fqn("Probe.Bound") } })
            .MergeNullableFrame(frame);
        var handoffType = new BirClassDefinition { Name = "Probe.Handoff", Kind = "class", KotlinSupertypesPre = source };
        var handoff = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { handoffType } };
        PrepareMetadata(handoff, runtimeMode: false, (_, _, _, _) =>
            throw new InvalidOperationException("A type header has no method identity to transfer"));
        if (handoffType.KotlinSupertypesPre.IsPresent
            || !ReferenceEquals(handoffType.RoundtripSupertypesPre.Value, source)
            || handoffType.RoundtripTypeHeaderPending.OrDefault() != true)
            throw new InvalidOperationException("Original stamp phase lost the exact frozen source-fact handoff");
        var member = new BirFunctionDeclaration { Name = "alreadyStamped" };
        var owner = new BirClassDefinition {
            Name = "Probe.Owner", Kind = "class", RoundtripTypeHeaderPending = true,
            Attrs = new[] { user }, Mods = new BirModifiers { Sealed = true, Inner = true },
            CapturedTypeParams = new[] { new BirTypeParameter { Name = "Captured" } },
            TypeParams = new[] { new BirTypeParameter { Name = "T", Variance = "out" } },
            RoundtripSupertypesPre = source, Methods = new[] { member },
            StaticCarrier = new BirStaticCarrier { Owner = "Probe.Source" },
        };
        var companion = new BirClassDefinition {
            Name = "Probe.Owner.Named", Kind = "class", RoundtripTypeHeaderPending = true,
            Mods = new BirModifiers { Object = true }, CompanionCarrier = new BirCompanionCarrier {
                Kind = "nested", Owner = "Probe.Owner", Name = "Named", Visibility = "public",
                PhysicalOwner = "Probe.Owner", PhysicalOwnerArity = 2,
            },
        };
        var contractFact = new BirManagedReferenceContract {
            Owner = "Probe.Source", Declaration = OptionalField<string>.Null, Invoke = "$ref$invoke", Slots = new[] { 1 },
        };
        var contract = new BirInterfaceDefinition {
            Name = "Probe.Contract", Kind = "interface", RoundtripTypeHeaderPending = true, Generated = true,
            RoundtripTypeFacts = new TypeMetadata(Flags: KotlinTypeFlags.ConstructedDispatch),
            Mods = new BirModifiers { Fun = true }, ManagedReferenceContract = contractFact,
            KotlinType = new TypeNode.Fqn("Probe.Source", new TypeNode[] { new TypeNode.Star() }),
        };
        var richFact = new BirRichEnumDeclaration {
            Entries = Array.Empty<BirRichEnumEntry>(), Name = "name", Ordinal = "ordinal", Values = "values", ValueOf = "valueOf",
        };
        var rich = new BirClassDefinition { Name = "Probe.Rich", Kind = "class", RoundtripTypeHeaderPending = true,
            RichEnum = richFact, EnumRich = true };
        var entry = new BirEnumEntryDeclaration { Name = "A", Attrs = new[] { user } };
        var enumeration = new BirEnumDefinition {
            Name = "Probe.Enum", Kind = "enum", RoundtripTypeHeaderPending = true, Entries = new[] { entry },
            BasicEnum = new BirBasicEnumCarrier { Underlying = "System.Int32", Entries = new[] {
                new BirBasicEnumCarrierEntry { Name = "A", Ordinal = 0, PhysicalValue = "7" },
            } },
        };
        var value = new BirClassDefinition { Name = "Probe.Value", Kind = "class", RoundtripTypeHeaderPending = true,
            Mods = new BirModifiers { Value = true } };
        var late = new BirClassDefinition { Name = "Probe.Late", Kind = "class", Mods = new BirModifiers { Object = true } };
        var types = new IBirTypeDeclaration[] { owner, companion, contract, rich, enumeration, value, late };
        var file = new BirFileDeclaration { Types = types };
        var methods = owner.Methods.Value;
        var entries = enumeration.Entries.Value;
        StampTypeHeaders(file, runtimeMode: false);
        if (!ReferenceEquals(file.Types.Value, types) || !ReferenceEquals(owner.Methods.Value, methods)
            || !ReferenceEquals(methods[0], member) || !ReferenceEquals(enumeration.Entries.Value, entries)
            || !ReferenceEquals(entries[0], entry) || !ReferenceEquals(owner.Attrs.Value[1], user)
            || !ReferenceEquals(entry.Attrs.Value[0], user) || late.Attrs.IsPresent
            || owner.RoundtripTypeHeaderPending.IsPresent || contract.ManagedReferenceContract.IsPresent
            || owner.RoundtripSupertypesPre.IsPresent || contract.KotlinType.IsPresent
            || companion.CompanionCarrier.IsPresent || rich.RichEnum.IsPresent || rich.EnumRich.IsPresent
            || enumeration.BasicEnum.IsPresent || owner.StaticCarrier.IsPresent)
            throw new InvalidOperationException("Typed type headers changed owning declarations, eligibility or consumed facts");
        var typeCarrier = TypeMetadataCodec.AttributeName;
        StampImplementationTypes(file);
        foreach (var type in types) FinalizeTypeMetadata(type, runtimeMode: false);
        ExpectNames(owner.Attrs.Value, ANullableCtx, "Probe.UserAttribute", AKStaticCarrier, AKSupertypes, typeCarrier);
        ExpectNames(companion.Attrs.Value, ANullableCtx, AKCompanion, typeCarrier);
        ExpectNames(contract.Attrs.Value, ANullableCtx, AKManagedReferenceContract, AKType, typeCarrier);
        ExpectNames(rich.Attrs.Value, ANullableCtx, AKRichEnum, AKEnumRuntimeApi, typeCarrier);
        ExpectNames(value.Attrs.Value, ANullableCtx, typeCarrier);
        ExpectNames(enumeration.Attrs.Value, AKBasicEnum, typeCarrier);
        ExpectNames(entry.Attrs.Value, "Probe.UserAttribute", AKBasicEnumOrdinal);
        ExpectTypeMetadata(owner, new(KotlinTypeRole.Authored, KotlinTypeFlags.Sealed, InnerCaptured: 1));
        ExpectTypeMetadata(companion, new(KotlinTypeRole.Authored, KotlinTypeFlags.Object));
        ExpectTypeMetadata(contract, new(KotlinTypeRole.Implementation, KotlinTypeFlags.FunInterface | KotlinTypeFlags.ConstructedDispatch));
        ExpectTypeMetadata(value, new(KotlinTypeRole.Authored, KotlinTypeFlags.Value));
        ExpectTypeMetadata(rich, new(KotlinTypeRole.Authored));
        ExpectTypeMetadata(enumeration, new(KotlinTypeRole.Authored));
        var context = owner.Attrs.Value[0];
        if (!context.AttrExternal.OrDefault() || context.AttrAssembly.Value != "System.Runtime"
            || context.Args.Value[0] is not BirAttributeLiteral { Value.Value: BirLiteral.IntegerLiteral { Value: 1 } })
            throw new InvalidOperationException("Typed type headers lost external nullability");
        ExpectPayload(owner, AKSupertypes, source.MergeVariances(new Dictionary<int, string> { [0] = "out" }).FrozenText);
        ExpectPayload(owner, AKStaticCarrier, """{"owner":"Probe.Source"}""");
        ExpectPayload(companion, AKCompanion, """{"kind":"nested","owner":"Probe.Owner","name":"Named","visibility":"public","physicalOwner":"Probe.Owner","physicalOwnerArity":2}""");
        ExpectPayload(contract, AKManagedReferenceContract, """{"owner":"Probe.Source","declaration":null,"invoke":"$ref$invoke","slots":[1]}""");
        ExpectPayload(contract, AKType, TypeNode.ToJson(new TypeNode.Fqn("Probe.Source", new TypeNode[] { new TypeNode.Star() })));
        ExpectBasicEnumMarker(enumeration);
        ExpectPayload(rich, AKRichEnum, """{"entries":[],"name":"name","ordinal":"ordinal","values":"values","valueOf":"valueOf"}""");
        if (!HasRepresentationTypeAssociations(file)) throw new InvalidOperationException("Typed representation association inventory missed the header result");
        var companionOnly = new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Attrs = new[] { HeaderMarker(RuntimeCompanionAttribute) } },
        } };
        if (!HasRepresentationTypeAssociations(companionOnly))
            throw new InvalidOperationException("A standalone runtime companion link requires its attribute definition");
        var attrs = owner.Attrs.Value;
        StampTypeHeaders(file, runtimeMode: false);
        if (!ReferenceEquals(owner.Attrs.Value, attrs)) throw new InvalidOperationException("Type header capability was consumed twice");

        RuntimeTypeHeaderSelfTest(user, richFact);
        DeferredVarianceSelfTest();
        DataIdentitySelfTest();
        TypeMetadataCodecSelfTest();
        Console.WriteLine("[typed type headers] self-test OK (phase eligibility, exact carrier bytes/order, frames/variance, enum entries, runtime and continuing owners)");
    }

    static void TypeMetadataCodecSelfTest()
    {
        var zero = new TypeMetadata(InnerCaptured: 0);
        var payload = TypeMetadataCodec.Encode(zero);
        if (!payload.SequenceEqual(new byte[] { 0x81, 3, 0 }) ||
            TypeMetadataCodec.Decode(BirCarrier.MessagePackV1, payload) != zero)
            throw new InvalidOperationException("An inner type with zero captured parameters lost its explicit width");
        foreach (var malformed in new byte[][] {
            [0x80], [0x82, 0, 1, 0, 2], [0x81, 0, 4], [0x81, 1, 0x40],
            [0x81, 3, 0xff], [0x81, 0, 1, 0], [0x81, 4, 0], [0x81, 3],
        })
        {
            try { _ = TypeMetadataCodec.Decode(BirCarrier.MessagePackV1, malformed); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException("Malformed current type metadata was accepted");
        }
    }

    static void DeferredVarianceSelfTest()
    {
        var frame = new NullableRepresentationFrame(2, [], [1, 0]);
        var source = SourceTypeFacts.Empty.MergeNullableFrame(frame)
            .MergeVariances(new Dictionary<int, string> { [0] = "out", [1] = "in" });
        var owner = new BirInterfaceDefinition { Name = "Probe.Reordered", Kind = "interface" };
        var pending = new PendingTypeVariance();
        if (!pending.Defer(owner, source) || !pending.TryGetFrame(owner, out var retainedFrame) || retainedFrame != frame)
            throw new InvalidOperationException("Deferred type facts lost the annotation frame");
        var physical = new CirTypeDeclaration {
            Name = owner.Name.Value, Kind = CirTypeKind.Interface,
            TypeParams = new[] { new CirTypeParameter { Name = "U", Variance = "in" }, new CirTypeParameter { Name = "T" } },
        };
        var result = pending.Apply(new BirFileDeclaration { Types = new IBirTypeDeclaration[] { owner } },
            new CirFileDeclaration { FileClass = "Probe.File", Types = [physical], Fields = [], Methods = [] }, release: false);
        var attribute = result.Types[0].Attrs.Value.Single();
        var codec = (AttributeArgument.TextValue)attribute.Args[0];
        var content = (AttributeArgument.BytesValue)attribute.Args[1];
        var expected = SourceTypeFacts.Empty.MergeNullableFrame(frame)
            .MergeVariances(new Dictionary<int, string> { [0] = "out" });
        if (attribute.Attr != new TypeNode.Fqn(AKSupertypes) ||
            !BirCarrier.LogicalMessagePack(codec.Value, content.Bytes).AsSpan().SequenceEqual(
                BirCarrier.EncodeMetadata(expected, SourceTypeFacts.WriteMetadata)))
            throw new InvalidOperationException("Variance delta did not use the actual mapped source slot");
    }

    static void RuntimeTypeHeaderSelfTest(BirAttribute user, BirRichEnumDeclaration richFact)
    {
        var representation = new BirInterfaceDefinition {
            Name = "Probe.Physical", Kind = "interface", RoundtripTypeHeaderPending = true, Generated = true,
            KotlinType = new TypeNode.Fqn("Probe.Source"), Attrs = new[] { user },
            RoundtripTypeFacts = new TypeMetadata(Flags: KotlinTypeFlags.Value),
        };
        var rich = new BirClassDefinition { Name = "Probe.Rich", Kind = "class", RoundtripTypeHeaderPending = true,
            RichEnum = richFact, EnumRich = true, KotlinCompanion = new BirKotlinCompanion { Owner = "Probe.Owner", Name = "Named" },
            StaticCarrier = new BirStaticCarrier { Owner = "Probe.Owner" }, Attrs = new[] { HeaderMarker(ANullableCtx) } };
        var empty = new BirClassDefinition { Name = "Probe.Empty", Kind = "class", RoundtripTypeHeaderPending = true,
            Attrs = Array.Empty<BirAttribute>() };
        var late = new BirClassDefinition { Name = "Probe.Late", Kind = "class",
            RoundtripTypeFacts = new TypeMetadata(Flags: KotlinTypeFlags.Value) };
        var entry = new BirEnumEntryDeclaration { Name = "A", Attrs = new[] { user } };
        var enumeration = new BirEnumDefinition { Name = "Probe.RuntimeEnum", Kind = "enum", RoundtripTypeHeaderPending = true,
            Entries = new[] { entry }, BasicEnum = new BirBasicEnumCarrier { Underlying = "System.Int32",
                Entries = new[] { new BirBasicEnumCarrierEntry { Name = "A", Ordinal = 0, PhysicalValue = "7" } } } };
        var file = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { representation, rich, empty, late, enumeration } };
        StampTypeHeaders(file, runtimeMode: true);
        foreach (var type in file.Types.Value) FinalizeTypeMetadata(type, runtimeMode: true);
        ExpectNames(representation.Attrs.Value, "Probe.UserAttribute", AKType);
        ExpectNames(rich.Attrs.Value, AKRichEnum, AKEnumRuntimeApi, TypeMetadataCodec.AttributeName);
        ExpectNames(late.Attrs.OrEmpty());
        ExpectNames(enumeration.Attrs.Value, AKBasicEnum, TypeMetadataCodec.AttributeName);
        ExpectNames(empty.Attrs.Value, TypeMetadataCodec.AttributeName);
        ExpectTypeMetadata(empty, new(KotlinTypeRole.Authored));
        ExpectNames(entry.Attrs.Value, "Probe.UserAttribute", AKBasicEnumOrdinal);
        ExpectBasicEnumMarker(enumeration);
        ExpectPayload(representation, AKType, TypeNode.ToJson(new TypeNode.Fqn("Probe.Source")));
        if (!ReferenceEquals(representation.Attrs.Value[0], user) || !HasRepresentationTypeAssociations(file)
            || representation.KotlinType.IsPresent || rich.RichEnum.IsPresent
            || rich.EnumRich.IsPresent || rich.KotlinCompanion.IsPresent || rich.StaticCarrier.IsPresent
            || enumeration.BasicEnum.IsPresent || enumeration.RoundtripTypeHeaderPending.IsPresent
            || entry.Attrs.Value[1].Args.Value[0] is not BirAttributeLiteral { Value.Value: BirLiteral.IntegerLiteral { Value: 0 } })
            throw new InvalidOperationException("Runtime type headers changed user annotations or retained compiler facts");
    }

    static void ExpectNames(BirAttribute[] attributes, params string[] names)
    {
        if (!attributes.Select(attribute => ((TypeNode.Fqn)attribute.Attr.Value).Name).SequenceEqual(names))
            throw new InvalidOperationException("Typed type header changed attribute order");
    }

    static void ExpectTypeMetadata(IBirTypeDeclaration type, TypeMetadata expected)
    {
        var attribute = type.Attrs.Value.Single(a => a.Attr.Value == new TypeNode.Fqn(TypeMetadataCodec.AttributeName));
        if (type.RoundtripTypeFacts is not null ||
            attribute.Args.Value is not [BirAttributeLiteral { Value.Value: BirLiteral.TextLiteral { Value: var codec } },
                BirOpaqueBytes { Bytes.Value: var bytes }] ||
            TypeMetadataCodec.Decode(codec, bytes) != expected)
            throw new InvalidOperationException("Type header did not consume and publish exact type metadata");
    }

    static void ExpectBasicEnumMarker(IBirTypeDeclaration type)
    {
        var attribute = type.Attrs.Value.Single(value => value.Attr.Value == new TypeNode.Fqn(AKBasicEnum));
        if (attribute.ArgTypes.Value.Length != 0 || attribute.Args.Value.Length != 0)
            throw new InvalidOperationException("The Kotlin enum marker must not contain native enum values");
    }

    static void ExpectPayload(IBirTypeDeclaration type, string carrier, string expected)
    {
        var attribute = type.Attrs.Value.Single(value => value.Attr.Value == new TypeNode.Fqn(carrier));
        if (carrier == AKType)
        {
            var expectedType = TypeNode.Parse(expected);
            if (attribute.Args.Value[0] is not BirAttributeLiteral { Value.Value: BirLiteral.TextLiteral { Value: TypeNodeCarrier.Codec } }
                || attribute.Args.Value[1] is not BirOpaqueBytes typeBytes
                || TypeNodeCarrier.Decode(TypeNodeCarrier.Codec, typeBytes.Bytes.Value) != expectedType
                || !typeBytes.Bytes.Value.SequenceEqual(TypeNodeCarrier.Encode(TypeNodeCarrier.Codec, expectedType)))
                throw new InvalidOperationException("Typed representation header changed its binary TypeNode payload");
            return;
        }
        if (attribute.Args.Value[0] is not BirAttributeLiteral { Value.Value: BirLiteral.TextLiteral { Value: BirCarrier.MessagePackV1 } }
            || attribute.Args.Value[1] is not BirOpaqueBytes bytes || !System.Text.Json.Nodes.JsonNode.DeepEquals(BirCarrier.DecodeMetadata(BirCarrier.MessagePackV1, bytes.Bytes.Value), System.Text.Json.Nodes.JsonNode.Parse(expected)))
            throw new InvalidOperationException("Typed type header changed a metadata carrier's payload bytes");
    }
}
