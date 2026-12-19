#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace DotKt.Bir;

[Flags]
internal enum CarrierSite
{
    Assembly = 1, Type = 2, Method = 4, Constructor = 8, Parameter = 16,
    Return = 32, Field = 64, LiteralField = 128, Property = 256,
}

[Flags]
internal enum CarrierMode { Ordinary = 1, Runtime = 2, Both = Ordinary | Runtime }

internal enum CarrierArgument { String, Bytes, Int32, Type, Boolean }

internal sealed record CompilerCarrier(string Name, ImmutableArray<CarrierArgument> Arguments,
    CarrierSite Sites, CarrierMode Mode, int CodecSlot = -1, bool Repeated = false, int TrimInterfacesSlot = -1);

// The wire grammar only. Semantic payloads are interpreted by their owners;
// a descriptor never decodes BIR or grants an assembly Kotlin ABI ownership.
internal static class CompilerCarrierCatalog
{
    internal const string Namespace = "DotKt.Runtime.CompilerServices.";
    internal const string KotlinMetadata = Namespace + "KotlinMetadataAttribute";
    internal const string TypeAlias = Namespace + "KotlinTypeAliasAttribute";
    internal const string SourceCallable = Namespace + "KotlinSourceCallableAttribute";
    internal const string SourceAnnotations = Namespace + "KotlinSourceAnnotationsAttribute";
    internal const string ClassifierIdentity = Namespace + "KotlinClassifierIdentityAttribute";
    internal const string CompanionInstance = Namespace + "KotlinCompanionInstanceAttribute";
    internal const string AliasedCompanionInstance = Namespace + "KotlinAliasedCompanionInstanceAttribute";
    internal const string Inline = Namespace + "KotlinInlineAttribute";
    internal const string Default = Namespace + "KotlinDefaultAttribute";
    internal const string ConstructorAdapter = Namespace + "KotlinConstructorAdapterAttribute";
    internal const string BasicEnum = Namespace + "KotlinBasicEnumAttribute";
    internal const string BasicEnumOrdinal = Namespace + "KotlinBasicEnumOrdinalAttribute";
    internal const string EnumRuntimeApi = Namespace + "KotlinEnumRuntimeApiAttribute";

    private static readonly ImmutableArray<CarrierArgument> Payload = [CarrierArgument.String, CarrierArgument.Bytes];
    internal static readonly ImmutableArray<CompilerCarrier> Definitions = [
        new(KotlinMetadata, Payload, CarrierSite.Assembly, CarrierMode.Ordinary, CodecSlot: 0),
        new(TypeAlias, Payload, CarrierSite.Assembly, CarrierMode.Both, CodecSlot: 0, Repeated: true),
        new(SourceCallable, Payload, CarrierSite.Assembly, CarrierMode.Both, CodecSlot: 0, Repeated: true),
        new(SourceAnnotations, Payload, CarrierSite.Assembly, CarrierMode.Both, CodecSlot: 0, Repeated: true),
        new(MemberMetadataCodec.AttributeName, Payload, CarrierSite.Method | CarrierSite.Constructor |
            CarrierSite.Field | CarrierSite.LiteralField, CarrierMode.Ordinary, CodecSlot: 0),
        new(TypeMetadataCodec.AttributeName, Payload, CarrierSite.Type, CarrierMode.Both, CodecSlot: 0),
        new(ClassifierIdentity, [CarrierArgument.Type, CarrierArgument.Type, CarrierArgument.String, CarrierArgument.Boolean],
            CarrierSite.Type, CarrierMode.Both, TrimInterfacesSlot: 1),
        new(CompanionInstance, [CarrierArgument.Type], CarrierSite.Type, CarrierMode.Both),
        new(Inline, Payload, CarrierSite.Method, CarrierMode.Ordinary, CodecSlot: 0),
        new(Default, [CarrierArgument.Int32, CarrierArgument.String, CarrierArgument.Bytes],
            CarrierSite.Parameter, CarrierMode.Ordinary, CodecSlot: 1),
        new(EnumRuntimeApi, [CarrierArgument.String, CarrierArgument.String, CarrierArgument.String, CarrierArgument.String],
            CarrierSite.Type, CarrierMode.Both),
        new(BasicEnum, [], CarrierSite.Type, CarrierMode.Both),
        new(BasicEnumOrdinal, [CarrierArgument.Int32], CarrierSite.LiteralField, CarrierMode.Both),
        new(DeclarationIdentityCodec.AttributeName, Payload,
            CarrierSite.Type | CarrierSite.Method | CarrierSite.Constructor | CarrierSite.Field | CarrierSite.LiteralField,
            CarrierMode.Both, CodecSlot: DeclarationIdentityCodec.CodecArgument),
        new(ConstructorAdapter, Payload, CarrierSite.Constructor, CarrierMode.Ordinary, CodecSlot: 0),
        new(SlotMetadataCodec.AttributeName, Payload,
            CarrierSite.Parameter | CarrierSite.Return | CarrierSite.Field | CarrierSite.LiteralField | CarrierSite.Property,
            CarrierMode.Ordinary, CodecSlot: SlotMetadataCodec.CodecArgument),
        new(AliasedCompanionInstance, [CarrierArgument.Type, CarrierArgument.Type],
            CarrierSite.Assembly, CarrierMode.Runtime, Repeated: true),
    ];

    private static readonly IReadOnlyDictionary<string, CompilerCarrier> ByName =
        Definitions.ToDictionary(row => row.Name, StringComparer.Ordinal);

    internal static CompilerCarrier? Find(string? name) =>
        name is null ? null : ByName.GetValueOrDefault(name);
}
