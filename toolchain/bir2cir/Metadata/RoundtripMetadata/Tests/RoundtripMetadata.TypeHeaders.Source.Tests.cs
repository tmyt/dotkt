using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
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
            RoundtripTypeFacts = new TypeMetadata(Visibility: "internal"),
            Mods = new BirModifiers { Object = true }, CompanionCarrier = new BirCompanionCarrier {
                Owner = "Probe.Owner", Name = "Named", Visibility = "internal",
            },
        };
        var contractFact = new BirManagedReferenceContract {
            Owner = "Probe.Source", Declaration = OptionalField<string>.Null, SlotId = "slot", InvokerId = "invoker", Slots = new[] { 1 },
        };
        var contract = new BirInterfaceDefinition {
            Name = "Probe.Contract", Kind = "interface", RoundtripTypeHeaderPending = true, Generated = true,
            TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            RoundtripTypeFacts = new TypeMetadata(Flags: KotlinTypeFlags.ConstructedDispatch),
            Mods = new BirModifiers { Fun = true }, ManagedReferenceContract = contractFact,
            KotlinType = new TypeNode.Fqn("Probe.Source", new TypeNode[] { new TypeNode.Star() }),
        };
        var richFact = new BirRichEnumDeclaration {
            Entries = new[] {
                new BirRichEnumEntry { Name = "SECOND", Field = "SlotTwo" },
                new BirRichEnumEntry { Name = "FIRST", Field = "FIRST" },
            }, Name = "CaseName", Ordinal = "CaseIndex", Values = "enum:values", ValueOf = "enum:parse",
        };
        var rich = new BirClassDefinition { Name = "Probe.Rich", Kind = "class", RoundtripTypeHeaderPending = true,
            RichEnum = richFact, EnumRich = true, Methods = RichEnumHeaderMethods() };
        var entry = new BirEnumEntryDeclaration { Name = "A", Attrs = new[] { user } };
        var enumeration = new BirEnumDefinition {
            Name = "Probe.Enum", Kind = "enum", RoundtripTypeHeaderPending = true, Entries = new[] { entry },
            BasicEnum = new BirBasicEnumCarrier { Underlying = "System.Int32", Entries = new[] {
                new BirBasicEnumCarrierEntry { Name = "A", Ordinal = 0, PhysicalValue = "7" },
            } },
        };
        var storage = new BirFieldDeclaration { Name = "physical", SourceFieldId = "source-storage",
            ExecutableFieldId = "selected-storage", ValueClassStorage = "data", AnnotationBackingGetter = "selected-getter" };
        var value = new BirClassDefinition { Name = "Probe.Value", Kind = "class", RoundtripTypeHeaderPending = true,
            Mods = new BirModifiers { Value = true },
            Fields = new[] { new BirFieldDeclaration { Name = "data", SourceFieldId = "decoy" }, storage } };
        var late = new BirClassDefinition { Name = "Probe.Late", Kind = "class", Mods = new BirModifiers { Object = true } };
        var types = new IBirTypeDeclaration[] { owner, companion, contract, rich, enumeration, value, late };
        var file = new BirFileDeclaration { Types = types };
        LocalFieldDefinitions.BindSource(new[] { file }, out _);
        if (storage.ValueClassStorage.IsPresent || storage.LocalFieldDefinition?.ValueStorage?.FieldId != "selected-storage"
            || storage.LocalFieldDefinition.PublishedExecutableId != null || value.RoundtripTypeFacts?.ValueStorage != null)
            throw new InvalidOperationException("Value-class storage lost its producer-selected field identity");
        var methods = owner.Methods.Value;
        var entries = enumeration.Entries.Value;
        StampTypeHeaders(file, runtimeMode: false);
        if (storage.LocalFieldDefinition.PublishedExecutableId != "selected-storage")
            throw new InvalidOperationException("Value-class metadata did not publish the selected FieldDef");
        if (!HasRepresentationTypeAssociations(file)) throw new InvalidOperationException("Typed representation inventory missed the staged header result");
        if (!ReferenceEquals(file.Types.Value, types) || !ReferenceEquals(owner.Methods.Value, methods)
            || !ReferenceEquals(methods[0], member) || !ReferenceEquals(enumeration.Entries.Value, entries)
            || !ReferenceEquals(entries[0], entry) || !ReferenceEquals(owner.Attrs.Value[1], user)
            || !ReferenceEquals(entry.Attrs.Value[0], user) || late.Attrs.IsPresent
            || owner.RoundtripTypeHeaderPending.IsPresent
            || owner.RoundtripSupertypesPre.IsPresent || contract.KotlinType.IsPresent
            || companion.CompanionCarrier.IsPresent || rich.RichEnum.IsPresent || rich.EnumRich.IsPresent
            || enumeration.BasicEnum.IsPresent || owner.StaticCarrier.IsPresent)
            throw new InvalidOperationException("Typed type headers changed owning declarations, eligibility or consumed facts");
        var typeCarrier = TypeMetadataCodec.AttributeName;
        StampImplementationTypes(file);
        foreach (var type in types) FinalizeTypeMetadata(type, runtimeMode: false);
        ExpectNames(owner.Attrs.Value, ANullableCtx, "Probe.UserAttribute", typeCarrier);
        ExpectNames(companion.Attrs.Value, ANullableCtx, typeCarrier);
        ExpectNames(contract.Attrs.Value, ANullableCtx, typeCarrier);
        if (contract.ManagedReferenceContract.IsPresent ||
            contract.Attrs.Value[^1].Args.Value[1] is not BirOpaqueBytes { TokenKeys.Value: ["slot", "invoker"] })
            throw new InvalidOperationException("The reference contract lost its selected slot or invoker before linking");
        ExpectNames(rich.Attrs.Value, ANullableCtx, AKEnumRuntimeApi, typeCarrier);
        ExpectNames(value.Attrs.Value, ANullableCtx, typeCarrier);
        ExpectNames(enumeration.Attrs.Value, AKBasicEnum, typeCarrier);
        ExpectNames(entry.Attrs.Value, "Probe.UserAttribute", AKBasicEnumOrdinal);
        ExpectTypeMetadata(owner, new(KotlinTypeRole.Authored, InnerCaptured: 1,
            Hierarchy: source.MergeVariances(new Dictionary<int, string> { [0] = "out" }).ToHierarchyMetadata(),
            Statics: new("Probe.Source")));
        ExpectTypeMetadata(companion, new(KotlinTypeRole.Authored, KotlinTypeFlags.Object,
            Companion: new("Probe.Owner", "Named", "internal")));
        ExpectTypeMetadata(contract, new(KotlinTypeRole.Implementation, KotlinTypeFlags.ConstructedDispatch,
            Representation: new TypeNode.Fqn("Probe.Source", [new TypeNode.Star()]),
            ManagedReference: new("Probe.Source", null, [1], 0, 0)));
        ExpectTypeMetadata(value, new(KotlinTypeRole.Authored, KotlinTypeFlags.Value,
            ValueStorage: new("data", 0, 0)));
        if (value.Attrs.Value[^1].Args.Value[1] is not BirOpaqueBytes { TokenKeys.Value: ["selected-storage", "selected-getter"] })
            throw new InvalidOperationException("The value class lost its selected storage or getter before linking");
        ExpectTypeMetadata(rich, new(KotlinTypeRole.Authored, RichEntries: [new("SECOND", "SlotTwo"), new("FIRST")]));
        ExpectTypeMetadata(enumeration, new(KotlinTypeRole.Authored));
        var context = owner.Attrs.Value[0];
        if (!context.AttrExternal.OrDefault() || context.AttrAssembly.Value != "System.Runtime"
            || context.Args.Value[0] is not BirAttributeLiteral { Value.Value: BirLiteral.IntegerLiteral { Value: 1 } })
            throw new InvalidOperationException("Typed type headers lost external nullability");
        ExpectBasicEnumMarker(enumeration);
        if (!rich.Attrs.Value[1].Args.Value.Select(arg =>
                ((BirLiteral.TextLiteral)((BirAttributeLiteral)arg).Value.Value).Value)
            .SequenceEqual(new[] { "CaseName", "CaseIndex", "Cases", "ParseCase" }))
            throw new InvalidOperationException("Rich enum moved or renamed the selected runtime members");
        var companionOnly = new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Attrs = new[] { HeaderMarker(RuntimeCompanionAttribute) } },
        } };
        if (!HasRepresentationTypeAssociations(companionOnly))
            throw new InvalidOperationException("A standalone runtime companion link requires its attribute definition");
        var attrs = owner.Attrs.Value;
        StampTypeHeaders(file, runtimeMode: false);
        if (!ReferenceEquals(owner.Attrs.Value, attrs)) throw new InvalidOperationException("Type header capability was consumed twice");

        RuntimeTypeHeaderSelfTest(user, richFact with { Entries = Array.Empty<BirRichEnumEntry>() });
        DeferredVarianceSelfTest();
        // A plugin can replace a declaration in another container. Neither
        // a moved member nor a moved package function proves the host role.
        BirFunctionDeclaration Linked(string key, bool isStatic) => new() {
            RoundtripDeclarationIdentity = new BirRoundtripDeclarationIdentity { DeclarationId = key }, Static = isStatic,
        };
        var movedHost = new BirClassDefinition {
            RoundtripTypeFacts = new TypeMetadata(KotlinTypeRole.Authored),
            Methods = new[] { Linked("package", true), Linked("member", false) },
        };
        var movedFile = new BirFileDeclaration {
            FileClass = "Facade", RoundtripMetadataPending = true,
            Methods = new[] { Linked("movedMember", true) }, Types = new IBirTypeDeclaration[] { movedHost },
        };
        var firOwner = new FirOwner(new DotKt.Klib.Metadata.Class {
            TypeParameter = { new DotKt.Klib.Metadata.TypeParameter { Variance = DotKt.Klib.Metadata.TypeParameter.Types.Variance.Out } }
        }, 1);
        var linked = new FirLinks();
        PreferFirOwners([movedFile], ["package"], new() { ["member"] = firOwner, ["movedMember"] = firOwner }, linked);
        var variant = new TypeMetadata(KotlinTypeRole.Authored, Hierarchy: new(
            Variances: ImmutableSortedDictionary<int, string>.Empty.Add(0, "out")));
        var residual = firOwner.Delta(variant, 1);
        if (!residual.IsEmpty || firOwner.Restore(residual).Hierarchy?.Variances?[0] != "out")
            throw new InvalidOperationException("FIR variance did not round-trip without a binding");
        if (linked.Owners.ContainsKey(movedHost) || !movedFile.RoundtripMetadataPending.OrDefault())
            throw new InvalidOperationException("Moved FIR declarations displaced the physical owner role");
        DataIdentitySelfTest();
        TypeMetadataCodecSelfTest();
        Console.WriteLine("[typed type headers] self-test OK (phase eligibility, exact carrier bytes/order, frames/variance, enum entries, runtime and continuing owners)");
    }

    static void TypeMetadataCodecSelfTest()
    {
        var storage = new TypeMetadata(Hierarchy: new(NullableFrame: new(1, [], storageIndices: [0])));
        var sparse = TypeMetadataCodec.Encode(storage);
        if (TypeMetadataCodec.Decode(BirCarrier.BindingV1, sparse, physicalArity: 2).Hierarchy.NullableFrame is not
            { SourceArity: 1, StorageIndices: [0], PhysicalOrder: [0, 1] } ||
            !sparse.TakeLast(4).SequenceEqual(new byte[] { 0x81, 2, 0x91, 0 }))
            throw new InvalidOperationException("A canonical storage companion needs only its source index");
        var zero = new TypeMetadata(InnerCaptured: 0);
        var payload = TypeMetadataCodec.Encode(zero);
        if (!payload.SequenceEqual(new byte[] { 0x81, 3, 0 }) ||
            TypeMetadataCodec.Decode(BirCarrier.BindingV1, payload, physicalArity: 0) != zero)
            throw new InvalidOperationException("An inner type with zero captured parameters lost its explicit width");
        var emptyRich = TypeMetadataCodec.Encode(new(RichEntries: []));
        if (!emptyRich.SequenceEqual(new byte[] { 0x81, 9, 0x90 }) ||
            TypeMetadataCodec.Decode(BirCarrier.BindingV1, emptyRich, physicalArity: 0).RichEntries.IsDefault)
            throw new InvalidOperationException("A rich enum with no entries is still a rich enum");
        var hierarchy = new TypeHierarchyMetadata(
            Bounds: ImmutableSortedDictionary<int, ImmutableArray<TypeNode>>.Empty.Add(0, []),
            NullableFrame: new NullableRepresentationFrame(1, [0], [1, 0]));
        var type = new TypeMetadata(Representation: new TypeNode.Fqn("Probe.Facet"), Hierarchy: hierarchy);
        var decoded = TypeMetadataCodec.Decode(BirCarrier.BindingV1, TypeMetadataCodec.Encode(type), physicalArity: 2);
        if (decoded.Hierarchy?.Bounds is not { Count: 1 } bounds || bounds[0].IsDefault || bounds[0].Length != 0 ||
            !decoded.Hierarchy.NullableFrame.PhysicalOrder.SequenceEqual(new[] { 1, 0 }) || decoded.Representation != type.Representation)
            throw new InvalidOperationException("A retained empty bound row lost its source-frame meaning");
        foreach (var malformed in new byte[][] {
            [0x80], [0x82, 0, 1, 0, 2], [0x81, 0, 4], [0x81, 1, 0x40],
            [0x81, 3, 0xff], [0x81, 0, 1, 0], [0x81, 4, 0], [0x81, 3],
            // Value storage explicitly marked as accessor-routed, with no getter ID.
            [0x82, 1, 8, 11, 0x93, 0xa1, (byte)'p', 0xa1, (byte)'f', 0xc3],
            [0x81, 9, 0x91, 0x81, 0xa5, (byte)'f', (byte)'i', (byte)'e', (byte)'l', (byte)'d', 0xa1, (byte)'x'],
        })
        {
            try { _ = TypeMetadataCodec.Decode(BirCarrier.BindingV1, malformed, physicalArity: 0); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException("Malformed current type metadata was accepted");
        }
        var invalidHierarchies = new[] {
            hierarchy with { Bounds = hierarchy.Bounds.Add(1, []) },
            hierarchy with { Bounds = hierarchy.Bounds.SetItem(0, [new TypeNode.Fqn("Probe.Bound", [new TypeNode.Tv("type", 1)])]) },
        };
        foreach (var invalid in invalidHierarchies)
        {
            var bad = TypeMetadataCodec.Encode(type with { Hierarchy = invalid });
            try { _ = TypeMetadataCodec.Decode(BirCarrier.BindingV1, bad, physicalArity: 2); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException("A bound row addressed a companion slot instead of a source parameter");
        }
    }

    static void DeferredVarianceSelfTest()
    {
        var frame = new NullableRepresentationFrame(2, [], [1, 0]);
        var source = SourceTypeFacts.Empty.MergeNullableFrame(frame)
            .MergeVariances(new Dictionary<int, string> { [0] = "out", [1] = "in" });
        var owner = new BirInterfaceDefinition { Name = "Probe.Reordered", Kind = "interface",
            RoundtripTypeFacts = new(KotlinTypeRole.Authored, Hierarchy: source.ToHierarchyMetadata()) };
        var pending = new PendingTypeVariance();
        pending.Defer(owner);
        if (!pending.IsDeferred(owner) || owner.RoundtripTypeFacts.Hierarchy.NullableFrame != frame)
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
        var expected = new TypeMetadata(KotlinTypeRole.Authored, Hierarchy: SourceTypeFacts.Empty.MergeNullableFrame(frame)
            .MergeVariances(new Dictionary<int, string> { [0] = "out" }).ToHierarchyMetadata());
        if (attribute.Attr != new TypeNode.Fqn(TypeMetadataCodec.AttributeName) || owner.RoundtripTypeFacts != null ||
            !BirCarrier.LogicalMessagePack(codec.Value, content.Bytes, BirCarrier.BindingV1).AsSpan().SequenceEqual(
                TypeMetadataCodec.Encode(expected)))
            throw new InvalidOperationException("Variance delta did not use the actual mapped source slot");
        owner.RoundtripTypeFacts = new(KotlinTypeRole.Authored, Hierarchy: SourceTypeFacts.Empty
            .MergeVariances(new Dictionary<int, string> { [0] = "in" }).ToHierarchyMetadata());
        pending.Defer(owner);
        var reduced = pending.Apply(new BirFileDeclaration { Types = new IBirTypeDeclaration[] { owner } },
            new CirFileDeclaration { FileClass = "Probe.File", Types = [physical], Fields = [], Methods = [] }, release: false);
        var bytes = (AttributeArgument.BytesValue)reduced.Types[0].Attrs.Value.Single().Args[1];
        if (TypeMetadataCodec.Decode(BirCarrier.BindingV1, bytes.Bytes, physicalArity: 2) != new TypeMetadata(KotlinTypeRole.Authored))
            throw new InvalidOperationException("Removing redundant hierarchy must retain other type facts");
    }

    static BirFunctionDeclaration[] RichEnumHeaderMethods() => [
        new() { Name = "Cases", RoundtripDeclarationIdentity = new BirRoundtripDeclarationIdentity { DeclarationId = "enum:values" } },
        new() { Name = "ParseCase", RoundtripDeclarationIdentity = new BirRoundtripDeclarationIdentity { DeclarationId = "enum:parse" } },
    ];

    static void RuntimeTypeHeaderSelfTest(BirAttribute user, BirRichEnumDeclaration richFact)
    {
        var representation = new BirInterfaceDefinition {
            Name = "Probe.Physical", Kind = "interface", RoundtripTypeHeaderPending = true, Generated = true,
            KotlinType = new TypeNode.Fqn("Probe.Source"), Attrs = new[] { user },
            RoundtripTypeFacts = new TypeMetadata(Flags: KotlinTypeFlags.Value),
        };
        var rich = new BirClassDefinition { Name = "Probe.Rich", Kind = "class", RoundtripTypeHeaderPending = true,
            RichEnum = richFact, EnumRich = true, KotlinCompanion = new BirKotlinCompanion { Owner = "Probe.Owner", Name = "Named" },
            StaticCarrier = new BirStaticCarrier { Owner = "Probe.Owner" }, Attrs = new[] { HeaderMarker(ANullableCtx) }, Methods = RichEnumHeaderMethods() };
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
        if (!HasRepresentationTypeAssociations(file)) throw new InvalidOperationException("Runtime inventory missed roleless representation");
        foreach (var type in file.Types.Value) FinalizeTypeMetadata(type, runtimeMode: true);
        ExpectNames(representation.Attrs.Value, "Probe.UserAttribute", TypeMetadataCodec.AttributeName);
        ExpectNames(rich.Attrs.Value, AKEnumRuntimeApi, TypeMetadataCodec.AttributeName);
        ExpectNames(late.Attrs.OrEmpty());
        ExpectNames(enumeration.Attrs.Value, AKBasicEnum, TypeMetadataCodec.AttributeName);
        ExpectNames(empty.Attrs.Value, TypeMetadataCodec.AttributeName);
        ExpectTypeMetadata(empty, new(KotlinTypeRole.Authored));
        ExpectTypeMetadata(rich, new(KotlinTypeRole.Authored, RichEntries: []));
        ExpectNames(entry.Attrs.Value, "Probe.UserAttribute", AKBasicEnumOrdinal);
        ExpectBasicEnumMarker(enumeration);
        ExpectTypeMetadata(representation, new(Representation: new TypeNode.Fqn("Probe.Source")));
        if (!ReferenceEquals(representation.Attrs.Value[0], user)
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
            !TypeMetadataCodec.Encode(TypeMetadataCodec.Decode(codec, bytes,
                type.TypeParams.OrEmpty().Length + type.CapturedTypeParams.OrEmpty().Length)).AsSpan().SequenceEqual(TypeMetadataCodec.Encode(expected)))
            throw new InvalidOperationException("Type header did not consume and publish exact type metadata");
    }

    static void ExpectBasicEnumMarker(IBirTypeDeclaration type)
    {
        var attribute = type.Attrs.Value.Single(value => value.Attr.Value == new TypeNode.Fqn(AKBasicEnum));
        if (attribute.ArgTypes.Value.Length != 0 || attribute.Args.Value.Length != 0)
            throw new InvalidOperationException("The Kotlin enum marker must not contain native enum values");
    }

}
