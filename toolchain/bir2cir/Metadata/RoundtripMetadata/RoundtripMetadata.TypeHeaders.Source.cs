using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    internal static void StampImplementationTypes(BirFileDeclaration file)
    {
        // Generated is a compiler-owned fact on the actual declaration. A
        // source-authored CLR CompilerGenerated attribute alone says nothing
        // about which owner/frame rules may be applied to the definition.
        foreach (var type in file.Types.OrEmpty().Where(type => type.Generated.OrDefault()))
            type.RoundtripTypeFacts = TypeRecord(type) with { Role = KotlinTypeRole.Implementation };
    }

    // PrepareMetadata grants this capability at the declaration metadata phase.
    // In particular, types synthesized by CapturedGenericInvocation afterwards
    // must not acquire a source header from their mere presence at this seam.
    internal static void StampTypeHeaders(BirFileDeclaration file, bool runtimeMode, PendingTypeVariance typeVariance = null)
    {
        foreach (var declaration in file.Types.OrEmpty())
        {
            var type = (IBirTypeDeclaration)declaration;
            if (!HeaderPending(type)) continue;
            ClearHeaderPending(type);
            if (runtimeMode)
            {
                type.RoundtripTypeFacts = null;
                StripRuntimeTypeHeader(type);
            }
            else StampTypeHeader(type, typeVariance);
            if (!type.Generated.OrDefault())
                type.RoundtripTypeFacts = TypeRecord(type) with { Role = KotlinTypeRole.Authored };
            if (type.Mods.OrDefault() is { } modifiers) modifiers.Data = default;
        }
    }

    static bool HeaderPending(IBirTypeDeclaration type) => type switch {
        BirClassDefinition value => value.RoundtripTypeHeaderPending.OrDefault(),
        BirInterfaceDefinition value => value.RoundtripTypeHeaderPending.OrDefault(),
        BirEnumDefinition value => value.RoundtripTypeHeaderPending.OrDefault(),
        _ => false,
    };

    static void ClearHeaderPending(IBirTypeDeclaration type)
    {
        switch (type)
        {
            case BirClassDefinition value: value.RoundtripTypeHeaderPending = default; break;
            case BirInterfaceDefinition value: value.RoundtripTypeHeaderPending = default; break;
            case BirEnumDefinition value: value.RoundtripTypeHeaderPending = default; break;
        }
    }

    static SourceTypeFacts HeaderSupertypes(IBirTypeDeclaration type) => type switch {
        BirClassDefinition value => value.RoundtripSupertypesPre.OrDefault(),
        BirInterfaceDefinition value => value.RoundtripSupertypesPre.OrDefault(),
        _ => null,
    };

    static void ClearHeaderSupertypes(IBirTypeDeclaration type)
    {
        switch (type)
        {
            case BirClassDefinition value: value.RoundtripSupertypesPre = default; break;
            case BirInterfaceDefinition value: value.RoundtripSupertypesPre = default; break;
        }
    }

    static void AppendHeader(IBirTypeDeclaration type, BirAttribute attribute)
        => type.Attrs = type.Attrs.OrEmpty().Append(attribute).ToArray();

    static TypeMetadata TypeRecord(IBirTypeDeclaration type) => type.RoundtripTypeFacts ?? new();

    static void AddTypeFlags(IBirTypeDeclaration type, KotlinTypeFlags flags)
    {
        if (flags == KotlinTypeFlags.None) return;
        var current = TypeRecord(type);
        type.RoundtripTypeFacts = current with { Flags = current.Flags | flags };
    }

    static BirAttribute TypeMetadataAttribute(TypeMetadata facts) =>
        PlacementCarrier(TypeMetadataCodec.AttributeName, TypeMetadataCodec.Encode(facts));

    internal static void RecordTypeDefinition(IBirTypeDeclaration type, string sourceDeclaration, string role) =>
        type.DefinitionKey = DeclarationIdentityBinding.PhysicalOnlyId(sourceDeclaration, role);

    static void FinalizeTypeMetadata(IBirTypeDeclaration type, bool runtimeMode)
    {
        var value = type.RoundtripTypeFacts;
        string[] storageKeys = null;
        if (type.Fields.OrEmpty().SingleOrDefault(field => field.ObjectSingleton.OrDefault()) is { } singleton)
        {
            value = TypeRecord(type) with { SingletonField = 0 };
            storageKeys = [SingletonStorageId(singleton)];
        }
        else if (!runtimeMode && value?.HasFlag(KotlinTypeFlags.Value) == true)
        {
            var selection = type.Fields.OrEmpty().Select(field => field.LocalFieldDefinition?.ValueStorage).Single(v => v != null);
            value = value with { ValueStorage = new(selection.Property, 0, selection.GetterId != null ? 0 : null) };
            storageKeys = selection.GetterId is { } getter ? [selection.FieldId, getter] : [selection.FieldId];
        }
        if (value == null) return;
        type.RoundtripTypeFacts = null;
        if (runtimeMode)
            value = new TypeMetadata(value.Role == KotlinTypeRole.Authored ? value.Role : KotlinTypeRole.None,
                Representation: value.Representation, RichEntries: value.RichEntries,
                SingletonField: value.SingletonField);
        if (!runtimeMode && type is BirInterfaceDefinition { ManagedReferenceContract.HasValue: true } contract)
        {
            var fact = contract.ManagedReferenceContract.Value;
            var binding = TypeMetadataAttribute(value with { ManagedReference = new(fact.Owner.Value,
                fact.Declaration.HasValue ? 0 : null, fact.Slots.Value.ToImmutableArray(), 0, 0) });
            LinkRows(binding, fact.Declaration.HasValue ? [fact.SlotId.Value, fact.InvokerId.Value, fact.Declaration.Value]
                : [fact.SlotId.Value, fact.InvokerId.Value]);
            AppendHeader(type, binding);
            contract.ManagedReferenceContract = default;
        }
        else if (!value.IsEmpty)
        {
            var binding = TypeMetadataAttribute(value);
            if (storageKeys != null) LinkRows(binding, storageKeys);
            AppendHeader(type, binding);
        }
    }

    internal static bool IsConstructedDispatchView(IBirTypeDeclaration owner) =>
        owner?.RoundtripTypeFacts is { } facts && (facts.Flags & KotlinTypeFlags.ConstructedDispatch) != 0;

    static BirAttribute HeaderMarker(string name, string argumentType = null, int value = 0) => new() {
        Attr = new TypeNode.Fqn(name),
        LocalCtorIndex = CompilerCarrierCatalog.Find(name) != null
            ? OptionalField<int>.Of(CompilerCarrierConstructorIndex) : default,
        ArgTypes = argumentType == null ? Array.Empty<TypeNode>() : new TypeNode[] { new TypeNode.Fqn(argumentType) },
        Args = argumentType == null ? Array.Empty<IBirAttributeValue>() : new IBirAttributeValue[] {
            new BirAttributeLiteral { Type = new TypeNode.Fqn(argumentType), Value = new BirLiteral.IntegerLiteral(value) },
        },
    };

    static void StampTypeHeader(IBirTypeDeclaration type, PendingTypeVariance typeVariance)
    {
        // Preserve producer-owned ordinals before the CLR-enum early return;
        // downstream consumers must not infer them from FieldDef ordering.
        StampBasicEnumHeader(type);
        if (type.Kind.OrDefault() == "enum") return;

        var context = HeaderMarker(ANullableCtx, "System.Byte", 1);
        context.AttrExternal = true;
        context.AttrAssembly = "System.Runtime";
        type.Attrs = new[] { context }.Concat(type.Attrs.OrEmpty()).ToArray();
        var mods = type.Mods.OrDefault();
        var flags = KotlinTypeFlags.None;
        if (mods?.Value.OrDefault() == true)
        {
            flags |= KotlinTypeFlags.Value;
            var selectedFields = type.Fields.OrEmpty().Select(field => field.LocalFieldDefinition)
                .Where(identity => identity?.ValueStorage != null).ToArray();
            if (selectedFields is not [var identity] || identity.ValueStorage is not { } selection
                || identity.PublishedExecutableId is { } published && published != selection.FieldId)
                throw new InvalidOperationException($"Value class '{type.Name.OrDefault()}' has no exact emitted storage");
            identity.PublishedExecutableId = selection.FieldId;
        }
        if (mods?.Object.OrDefault() == true) flags |= KotlinTypeFlags.Object;
        AddTypeFlags(type, flags);
        if (mods?.Inner.OrDefault() == true)
            type.RoundtripTypeFacts = TypeRecord(type) with { InnerCaptured = type.CapturedTypeParams.OrEmpty().Length };
        if (type is BirClassDefinition { RichEnum.HasValue: true } rich)
        {
            StampRichEnumHeader(type, rich.RichEnum.Value);
            rich.RichEnum = default;
            rich.EnumRich = default;
        }
        if (type is BirClassDefinition { KotlinCompanion.HasValue: true })
            throw new InvalidOperationException("semantic companion reached metadata emission without representation lowering");
        if (type.CompanionCarrier.HasValue)
        {
            var companion = type.CompanionCarrier.Value;
            type.RoundtripTypeFacts = TypeRecord(type) with {
                // Source visibility belongs to T6, not also the ordinary TypeDef facet.
                Visibility = null,
                Companion = new(companion.Owner.Value, companion.Name.Value, companion.Visibility.Value),
            };
            type.CompanionCarrier = default;
        }
        if (type.StaticCarrier.HasValue)
        {
            var statics = type.StaticCarrier.Value;
            type.RoundtripTypeFacts = TypeRecord(type) with {
                Statics = new(statics.Owner.Value, statics.ProtectedNested.HasValue
                    ? statics.ProtectedNested.Value.ToImmutableArray() : default),
            };
            type.StaticCarrier = default;
        }
        var source = HeaderSupertypes(type);
        var frame = source?.NullableFrame;
        var offset = type.CapturedTypeParams.OrEmpty().Length;
        var parameters = type.TypeParams.OrEmpty();
        if (frame != null && offset + parameters.Length > frame.PhysicalArity)
            throw new InvalidOperationException($"Type '{type.Name.OrDefault()}' has {offset + parameters.Length} physical generic parameters "
                + $"but its declaration frame describes only {frame.PhysicalArity}");
        // Record authored variance by source-frame index. CLR classes cannot
        // express it. For interfaces and delegates, wait for the final flags.
        var variances = new Dictionary<int, string>();
        for (var index = 0; index < parameters.Length; index++)
            if (parameters[index].Variance.OrDefault() is "in" or "out" &&
                (frame == null ? (int?)(offset + index) : frame.SourceIndex(offset + index)) is int sourceIndex)
                variances[sourceIndex] = parameters[index].Variance.Value;
        if (variances.Count != 0) source = (source ?? SourceTypeFacts.Empty).MergeVariances(variances);
        if (source != null)
        {
            if (frame != null && frame.PhysicalArity != offset + parameters.Length)
                throw new InvalidOperationException("Nullable representation frame does not match emitted declaration arity");
            // Retain the pre-erasure facts as typed data. A type with late
            // variance keeps its whole record until the CLR flags are final.
            type.RoundtripTypeFacts = TypeRecord(type) with { Hierarchy = source.ToHierarchyMetadata() };
            typeVariance?.Defer(type);
            ClearHeaderSupertypes(type);
        }
        StampRepresentationTypeHeader(type);
    }

    static void StampRichEnumHeader(IBirTypeDeclaration type, BirRichEnumDeclaration fact)
    {
        type.RoundtripTypeFacts = TypeRecord(type) with {
            RichEntries = fact.Entries.Value.Select(entry => new RichEnumEntryMetadata(
                entry.Name.Value, entry.Field.Value == entry.Name.Value ? null : entry.Field.Value)).ToImmutableArray(),
        };
        // Runtime reflection needs only these four selected member names. Do not
        // introduce a runtime dependency on the compiler's BIR codec or inflater.
        var text = new TypeNode.Fqn("System.String");
        var values = EnumIntrinsicLowering.RichEnumMethod(type, fact.Values.Value);
        var parse = EnumIntrinsicLowering.RichEnumMethod(type, fact.ValueOf.Value);
        AppendHeader(type, new BirAttribute {
            Attr = new TypeNode.Fqn(AKEnumRuntimeApi),
            LocalCtorIndex = CompilerCarrierConstructorIndex,
            ArgTypes = new TypeNode[] { text, text, text, text },
            Args = new[] { fact.Name, fact.Ordinal, values.Name, parse.Name }.Select(s =>
                (IBirAttributeValue)new BirAttributeLiteral { Type = text, Value = new BirLiteral.TextLiteral(s.Value) }).ToArray(),
        });
    }

    static void StampBasicEnumHeader(IBirTypeDeclaration type)
    {
        if (type is not BirEnumDefinition { BasicEnum.HasValue: true } enumeration) return;
        var physical = enumeration.Entries.OrEmpty();
        var semantic = enumeration.BasicEnum.Value.Entries.OrEmpty();
        if (!enumeration.Entries.HasValue || !enumeration.BasicEnum.Value.Entries.HasValue || physical.Length != semantic.Length)
            throw new InvalidOperationException("basic-enum metadata does not match its physical entry declarations");
        for (var index = 0; index < physical.Length; index++)
        {
            if (physical[index].Name.OrDefault() != semantic[index].Name.OrDefault() || semantic[index].Ordinal.Value != index)
                throw new InvalidOperationException("basic-enum metadata entry does not match its physical declaration");
            physical[index].Attrs = physical[index].Attrs.OrEmpty().Append(HeaderMarker(AKBasicEnumOrdinal, "System.Int32", index)).ToArray();
        }
        // Names, integer storage and values are CLR FieldDef/Constant data. An explicit ordinal is the Kotlin delta.
        AppendHeader(type, HeaderMarker(AKBasicEnum));
        enumeration.BasicEnum = default;
    }

    static void StampRepresentationTypeHeader(IBirTypeDeclaration type)
    {
        if (type is not BirInterfaceDefinition { KotlinType.HasValue: true } representation) return;
        // This associates the physical declaration with its logical Kotlin
        // type without making its other type metadata an ABI ownership grant.
        type.RoundtripTypeFacts = TypeRecord(type) with { Representation = representation.KotlinType.Value };
        representation.KotlinType = default;
    }

    static void StripRuntimeTypeHeader(IBirTypeDeclaration type)
    {
        if (type.Attrs.HasValue)
        {
            var kept = type.Attrs.Value.Where(attribute => (attribute.Attr.OrDefault() as TypeNode.Fqn)?.Name is not string name
                || name == AKDeclarationIdentity || !IsRuntimeStrippable(name)).ToArray();
            type.Attrs = kept.Length == 0 ? default : OptionalField<BirAttribute[]>.Of(kept);
        }
        type.CompanionCarrier = default;
        type.StaticCarrier = default;
        if (type is BirClassDefinition value) value.KotlinCompanion = default;
        ClearHeaderSupertypes(type);
        StampRepresentationTypeHeader(type);
        if (type is BirInterfaceDefinition representation) representation.KotlinType = default;
        if (type is BirClassDefinition { RichEnum.HasValue: true } rich)
        {
            // Stamp the declaration and the selected reflection names together,
            // including for stdlib-owned enums in the runtime assembly.
            StampRichEnumHeader(type, rich.RichEnum.Value);
        }
        if (type is BirClassDefinition runtimeClass)
        {
            runtimeClass.RichEnum = default;
            runtimeClass.EnumRich = default;
        }
        StampBasicEnumHeader(type);
    }

    internal static bool HasRepresentationTypeAssociations(BirFileDeclaration file)
        => file.Types.OrEmpty().Any(type => type.RoundtripTypeFacts?.Representation != null || type.Attrs.OrEmpty()
            .Any(attribute => attribute.Attr.OrDefault() is TypeNode.Fqn { Name: RuntimeClassifierAttribute or RuntimeCompanionAttribute }));
}
