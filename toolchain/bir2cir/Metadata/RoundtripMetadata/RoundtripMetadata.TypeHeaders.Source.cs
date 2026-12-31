using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{


    internal static void StampStdlibImplementations(BirFileDeclaration file)
    {
        // The reference stdlib lacks the in-module FIR selection of native
        // types. Only otherwise unclassified implementation types need a role:
        // an explicit owner/representation edge already grants Kotlin ABI.
        foreach (var type in file.Types.OrEmpty().Where(type => type.Generated.OrDefault()))
        {
            var facts = TypeRecord(type);
            if (!facts.HasKotlinOwnerContract && !type.StaticCarrier.HasValue)
                type.RoundtripTypeFacts = facts with { Role = KotlinTypeRole.Implementation };
        }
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

    static void FinalizeTypeMetadata(IBirTypeDeclaration type, bool runtimeMode, FirLinks links = null)
    {
        // Collect each lowering decision independently. A generated TypeDef
        // can have a managed-reference contract and no source header at all.
        var value = TypeRecord(type);
        string[] definitionKeys = null;
        if (type is BirClassDefinition { RichEnum.HasValue: true } rich)
        {
            if (value.RichEnum != null)
            {
                var api = rich.RichEnum.Value;
                definitionKeys = [api.Name.Value, api.Ordinal.Value, api.Values.Value, api.ValueOf.Value,
                    .. api.Entries.Value.Select(entry => entry.Field.Value)];
            }
            rich.RichEnum = default;
        }
        if (type.Fields.OrEmpty().SingleOrDefault(field => field.ObjectSingleton.OrDefault()) is { } singleton)
        {
            value = value with { SingletonField = 0 };
            definitionKeys = [SingletonStorageId(singleton)];
        }
        else if (!runtimeMode && type.Fields.OrEmpty().Select(field => field.LocalFieldDefinition?.ValueStorage)
                    .SingleOrDefault(selected => selected != null) is { } selection)
        {
            var owner = type.DefinitionKey.OrDefault() is { } key ? links?.Owners.GetValueOrDefault(key) : null;
            var property = selection.Property == owner?.UnderlyingProperty ? null : selection.Property;
            value = value with { ValueStorage = new(property, 0, selection.GetterId != null ? 0 : null) };
            definitionKeys = selection.GetterId is { } getter ? [selection.FieldId, getter] : [selection.FieldId];
        }
        if (type.StaticCarrier.OrDefault() is { } statics)
        {
            var key = statics.OwnerDefinition.Value;
            var linked = links?.Owners.GetValueOrDefault(key)?.Name == statics.Owner.Value;
            value = value with { Statics = new(0, linked ? null : statics.Owner.Value) };
            definitionKeys = [key];
            type.StaticCarrier = default;
        }
        type.RoundtripTypeFacts = null;
        if (runtimeMode)
            value = new TypeMetadata(value.Role == KotlinTypeRole.Authored ? value.Role : KotlinTypeRole.None,
                Representation: value.Representation, RichEnum: value.RichEnum,
                SingletonField: value.SingletonField);
        if (!runtimeMode && type is BirInterfaceDefinition { ManagedReferenceContract.HasValue: true } contract)
        {
            var fact = contract.ManagedReferenceContract.Value;
            value = value with { ManagedReference = new(fact.Owner.Value,
                fact.Declaration.HasValue ? 0 : null, fact.Slots.Value.ToImmutableArray(), 0, 0) };
            definitionKeys = fact.Declaration.HasValue ? [fact.SlotId.Value, fact.InvokerId.Value, fact.Declaration.Value]
                : [fact.SlotId.Value, fact.InvokerId.Value];
            contract.ManagedReferenceContract = default;
        }
        if (!value.IsEmpty)
        {
            var binding = TypeMetadataAttribute(value);
            if (definitionKeys != null) LinkRows(binding, definitionKeys);
            AppendHeader(type, binding);
        }
    }

    internal static bool IsConstructedDispatchView(IBirTypeDeclaration owner) =>
        owner?.RoundtripTypeFacts is { } facts && (facts.Flags & KotlinTypeFlags.ConstructedDispatch) != 0;

    internal static BirAttribute TypeLink(ReferenceMetadataIndex references, string name, params TypeNode.Fqn[] types) => new() {
        Attr = new TypeNode.Fqn(name),
        LocalCtorIndex = RoundtripMetadata.CompilerCarrierConstructorIndex,
        ArgTypes = types.Select(_ => (TypeNode)references.PlatformTypeNode("System.Type")).ToArray(),
        Args = types.Select(type => (IBirAttributeValue)new BirClassReference {
            Type = type, DefinitionToken = true,
        }).ToArray(),
    };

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
        // Under NullableContext(1) an unannotated binder would imply notnull.
        // Only the physical declaration owns attributes. Use the selected
        // source binder, never the constraints of a representation companion.
        if (type.Kind.OrDefault() == "class" && !type.Generated.OrDefault())
            foreach (var parameter in type.TypeParams.OrEmpty())
                if (parameter.SlotBinderOrigin?.Unconstrained == true)
                    parameter.Attrs = Add(parameter.Attrs, NullableAttribute(new[] { 2 }));
        var mods = type.Mods.OrDefault();
        var flags = KotlinTypeFlags.None;
        if (mods?.Value.OrDefault() == true)
        {
            flags |= KotlinTypeFlags.Value;
            foreach (var field in type.Fields.OrEmpty())
            {
                var identity = field.LocalFieldDefinition;
                if (identity?.ValueStorage is not { } selection) continue;
                if (identity.PublishedExecutableId is { } published && published != selection.FieldId)
                    throw new InvalidOperationException($"Value class '{type.Name.OrDefault()}' has inconsistent emitted storage");
                identity.PublishedExecutableId = selection.FieldId;
            }
        }
        if (mods?.Object.OrDefault() == true) flags |= KotlinTypeFlags.Object;
        AddTypeFlags(type, flags);
        if (mods?.Inner.OrDefault() == true)
            type.RoundtripTypeFacts = TypeRecord(type) with { InnerCaptured = type.CapturedTypeParams.OrEmpty().Length };
        if (type is BirClassDefinition { RichEnum.HasValue: true } rich)
        {
            StampRichEnumHeader(type, rich.RichEnum.Value);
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
            RichEnum = new([.. fact.Entries.Value.Select(entry => entry.Name.Value)],
                new byte[(4 + fact.Entries.Value.Length) * sizeof(int)]),
        };
        // Runtime reflection needs only the two selected static methods. Do not
        // introduce a runtime dependency on the compiler's BIR codec or inflater.
        var text = new TypeNode.Fqn("System.String");
        var values = EnumIntrinsicLowering.RichEnumMethod(type, fact.Values.Value);
        var parse = EnumIntrinsicLowering.RichEnumMethod(type, fact.ValueOf.Value);
        AppendHeader(type, new BirAttribute {
            Attr = new TypeNode.Fqn(AKEnumRuntimeApi),
            LocalCtorIndex = CompilerCarrierConstructorIndex,
            ArgTypes = new TypeNode[] { text, text },
            Args = new[] { values.Name, parse.Name }.Select(s =>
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
                || !IsRuntimeStrippable(name)).ToArray();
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
            runtimeClass.EnumRich = default;
        }
        StampBasicEnumHeader(type);
    }

    internal static bool HasRepresentationTypeAssociations(BirFileDeclaration file)
        => file.Types.OrEmpty().Any(type => type.RoundtripTypeFacts?.Representation != null || type.Attrs.OrEmpty()
            .Any(attribute => attribute.Attr.OrDefault() is TypeNode.Fqn { Name: RuntimeClassifierAttribute or RuntimeCompanionAttribute }));
}
