#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace DotKt.Bir;

[Flags]
internal enum CarrierSite
{
    Assembly = 1, Type = 2, Method = 4, Constructor = 8, Parameter = 16,
    Return = 32, Field = 64, LiteralField = 128, Property = 256,
}

[Flags]
internal enum CarrierMode { Ordinary = 1, Runtime = 2, StdlibReference = 4, Both = Ordinary | Runtime }

internal enum CarrierArgument { String, Bytes, Int32, Type, Boolean }

internal sealed record CompilerCarrier(string Name, ImmutableArray<CarrierArgument> Arguments,
    CarrierSite Sites, CarrierMode Mode, int CodecSlot = -1, bool Repeated = false,
    (int Slot, DynamicallyAccessedMemberTypes Members)? Retain = null);

// The wire grammar only. Semantic payloads are interpreted by their owners;
// a descriptor never decodes BIR or grants an assembly Kotlin ABI ownership.
internal static class CompilerCarrierCatalog
{
    internal const string Namespace = "DotKt.Runtime.CompilerServices.";
    // Stores only DotKt-specific ABI facts that cannot be obtained from Kotlin metadata or ECMA-335 metadata.
    // "Obtained" means following explicit links, not inferring relationships from names or signatures.
    // Document the consumer, missing fact and avoided inference in design-kotlin-metadata-attributes.md.
    internal const string DotKtAbi = Namespace + "KotlinDotKtAbiAttribute";
    internal const string StdlibCallable = Namespace + "KotlinStdlibCallableAttribute";
    internal const string ClassifierIdentity = Namespace + "KotlinClassifierIdentityAttribute";
    internal const string CompanionInstance = Namespace + "KotlinCompanionInstanceAttribute";
    internal const string AliasedCompanionInstance = Namespace + "KotlinAliasedCompanionInstanceAttribute";
    internal const string Body = Namespace + "KotlinBodyAttribute";
    internal const string BasicEnum = Namespace + "KotlinBasicEnumAttribute";
    internal const string BasicEnumOrdinal = Namespace + "KotlinBasicEnumOrdinalAttribute";
    internal const string EnumRuntimeApi = Namespace + "KotlinEnumRuntimeApiAttribute";

    private static readonly ImmutableArray<CarrierArgument> Payload = [CarrierArgument.String, CarrierArgument.Bytes];
    internal static readonly ImmutableArray<CompilerCarrier> Definitions = [
        new(StdlibCallable, [], CarrierSite.Method | CarrierSite.Constructor, CarrierMode.StdlibReference),
        // The CLR row determines the schema. A field owns one member record including its slot.
        new(DotKtAbi, Payload, CarrierSite.Type | CarrierSite.Method | CarrierSite.Constructor |
            CarrierSite.Field | CarrierSite.LiteralField | CarrierSite.Parameter | CarrierSite.Return, CarrierMode.Both, CodecSlot: 0),
        new(ClassifierIdentity, [CarrierArgument.Type, CarrierArgument.Type, CarrierArgument.String, CarrierArgument.Boolean],
            CarrierSite.Type, CarrierMode.Both, Retain: (1, DynamicallyAccessedMemberTypes.Interfaces)),
        new(CompanionInstance, [CarrierArgument.Type], CarrierSite.Type, CarrierMode.Both,
            Retain: (0, DynamicallyAccessedMemberTypes.PublicFields)),
        new(Body, [CarrierArgument.Int32, CarrierArgument.String, CarrierArgument.Bytes],
            CarrierSite.Method | CarrierSite.Constructor | CarrierSite.Parameter, CarrierMode.Ordinary, CodecSlot: 1),
        new(EnumRuntimeApi, [CarrierArgument.String, CarrierArgument.String],
            CarrierSite.Type, CarrierMode.Both),
        new(BasicEnum, [CarrierArgument.Type], CarrierSite.Type, CarrierMode.Both,
            Retain: (0, DynamicallyAccessedMemberTypes.PublicFields)),
        new(BasicEnumOrdinal, [CarrierArgument.Int32], CarrierSite.LiteralField, CarrierMode.Both),
        new(AliasedCompanionInstance, [CarrierArgument.Type, CarrierArgument.Type],
            CarrierSite.Assembly, CarrierMode.Runtime, Repeated: true, Retain: (1, DynamicallyAccessedMemberTypes.PublicFields)),
    ];

    private static readonly IReadOnlyDictionary<string, CompilerCarrier> ByName =
        Definitions.ToDictionary(row => row.Name, StringComparer.Ordinal);

    internal static CompilerCarrier? Find(string? name) =>
        name is null ? null : ByName.GetValueOrDefault(name);
}
