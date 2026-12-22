using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// ROUNDTRIP-METADATA GENERATION (#71 S2). bir2cir GENERATES every Kotlin round-trip metadata attribute — as ordinary
// CIR `attrs`/`retAttrs` entries {attr:fqn,args:[…]} + the embedded attribute-class DEFS — and ilemit only STAMPS them
// dumbly through its generic BuildCab/ConstArgValue path. This is the "ilemit knows NO Kotlin" endgame: the whole
// [Kotlin*]/[Nullable]/[NullableContext] generation block + EnsureKotlinAttrs + every Apply* was deleted from ilemit;
// the Kotlin-semantic DECISION (which modifier -> which attribute, the flags bit-pack, the scalar-vs-array Nullable
// collapse) now lives HERE, the Kotlin<->CLR layer.
//
// Runs in the ref (metadata) + app builds — the two that carry the round-trip surface — and is SKIPPED in the runtime
// build (`!SubstituteStdlibBuild`), except assembly-level alias declarations, which are encoded at the input
// boundary and survive in both stdlib twins. This gate REPLACES ilemit's deleted `_stripMetadata`. Reads the already-
// materialized facts (post-BirTypeLowering): mods(infix/operator/suspend/inline/fun/sealed), suspendBridge,
// retNullableFlags/nullableFlags (DeclNullableFlags), retSuspendFnType/suspendFnType (BirTypeLowering's suspend-fn-type
// erasure records the pre-erasure shape as this fact), readOnly, and the S1 `inlineBir` carrier string.
//
// The referenced DotKt.Runtime.CompilerServices.* carrier defs are emitted once per assembly in a synthetic CIR file.
// The standard NullableAttribute/NullableContextAttribute types are target-BCL declarations and each
// application is marked external; duplicating those TypeDefs in every output would create a second CLR authority.
//
// Attribute ordering and fact consumption belong to CompleteMetadata in Callables.Source.cs and StampTypeHeaders
// in TypeHeaders.Source.cs. Their direct tests cover the distinct slot-prefix orders and return-vector replacement.
static partial class RoundtripMetadata
{
    const string Ns = CompilerCarrierCatalog.Namespace;
    const string ClrNs = "System.Runtime.CompilerServices.";
    const string SourceLowPriority = "kotlin.internal.LowPriorityInOverloadResolution";
    const string AKEnumRuntimeApi = CompilerCarrierCatalog.EnumRuntimeApi;
    internal const string RuntimeClassifierAttribute = CompilerCarrierCatalog.ClassifierIdentity;
    internal const string RuntimeCompanionAttribute = CompilerCarrierCatalog.CompanionInstance;
    internal const string RuntimeAliasedCompanionAttribute = CompilerCarrierCatalog.AliasedCompanionInstance;
    const string AKBasicEnum = CompilerCarrierCatalog.BasicEnum;
    const string AKBasicEnumOrdinal = CompilerCarrierCatalog.BasicEnumOrdinal;
    internal static void PublishAssemblyOrigin(BirFileDeclaration file)
    {
        if (!file.KotlinMetadata.HasValue) return;
        // Only a Kotlin producer publishes a Kotlin declaration surface. Direct CIR
        // (e.g. a CLR signature fixture) is not a DotKt library just because ilemit wrote it.
        var text = new TypeNode.Fqn("System.String");
        file.AssemblyAttrs = Add(file.AssemblyAttrs, new BirAttribute {
            Attr = new TypeNode.Fqn("System.Reflection.AssemblyMetadataAttribute"),
            AttrExternal = true, AttrAssembly = "System.Runtime",
            ArgTypes = new TypeNode[] { text, text },
            Args = new IBirAttributeValue[] {
                new BirAttributeLiteral { Type = text, Value = new BirLiteral.TextLiteral("DotKt.Compiler") },
                new BirAttributeLiteral { Type = text, Value = new BirLiteral.TextLiteral("metadata-v1") },
            },
        });
    }

    internal static void FreezeSourceDeclarations(BirFileDeclaration file)
    {
        foreach (var field in file.Fields.OrEmpty().Concat(file.Types.OrEmpty().SelectMany(type => type.Fields.OrEmpty())))
        {
            field.AnnotationBackingGetter = default;
            field.AnnotationBackingRole = default;
        }
        file.DeclarationAssembly = default;
    }

    internal static Dictionary<string, string> LocalDefinitions(IEnumerable<BirFileDeclaration> files)
    {
        var definitions = new Dictionary<string, string>(StringComparer.Ordinal);
        var events = new List<(string Source, string Adder)>();
        foreach (var file in files)
        {
            var types = file.Types.OrEmpty();
            foreach (var field in file.Fields.OrEmpty().Concat(types.SelectMany(t => t.Fields.OrEmpty())))
                if (FieldDefinitionKey(field, true) is { } fieldKey)
                    definitions.Add(fieldKey, fieldKey);
            foreach (var method in file.Methods.OrEmpty().Concat(types.SelectMany(t => t.Methods.OrEmpty())))
                if (method.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault() is { } key)
                {
                    definitions.Add(key, key);
                    if (method.LocalMethodDefinition?.EventDeclaration is { } source) events.Add((source, key));
                }
            foreach (var ctor in types.SelectMany(t => t.Ctors.OrEmpty()))
                if (ctor.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault() is { } key)
                    definitions.Add(key, key);
        }
        // A mixed event/property implements a real getter. Only a field-like
        // event needs its adder as the FIR property's physical operand.
        foreach (var (source, adder) in events) definitions.TryAdd(source, adder);
        return definitions;
    }

    internal sealed class FirLinks : HashSet<string>
    {
        internal readonly HashSet<BirFunctionDeclaration> NativeSlots = new(ReferenceEqualityComparer.Instance);
        internal readonly HashSet<string> Transformed = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, FirMethodTypes> Types = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, string> Names = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, TypeNode> SuspendResults = new(StringComparer.Ordinal);
        internal readonly List<string> Supplemental = [];
        internal readonly List<(BirFileDeclaration File, byte[] Payload, List<(int Offset, string Key)> References)> Modules = [];
        internal readonly Dictionary<IBirTypeDeclaration, FirOwner> Owners = new(ReferenceEqualityComparer.Instance);
    }

    internal static FirLinks IndexSourceDeclarations(IEnumerable<BirFileDeclaration> files,
        IReadOnlyDictionary<string, string> definitions, bool ordinary)
    {
        var linked = new FirLinks();
        var roles = new Dictionary<string, (bool Receiver, int Contexts)>(StringComparer.Ordinal);
        var topLevel = new HashSet<string>(StringComparer.Ordinal);
        var members = new Dictionary<string, FirOwner>(StringComparer.Ordinal);
        foreach (var file in files.Where(file => file.KotlinMetadata.HasValue))
        {
            var reader = new MessagePack.MessagePackReader(Convert.FromBase64String(file.KotlinMetadata.Value));
            reader.ReadArrayHeader();
            var payload = reader.ReadBytes().Value.ToArray();
            var references = new List<(int Offset, string Key)>();
            for (int i = reader.ReadMapHeader(); i > 0; --i)
            {
                var offset = reader.ReadInt32();
                var key = reader.ReadString();
                // A source-only declaration has no physical operand.
                if (!definitions.TryGetValue(key, out var selected)) continue;
                references.Add((offset, selected));
                linked.Add(key);
            }
            for (int i = reader.ReadArrayHeader(); i > 0; i--)
                linked.Transformed.Add(reader.ReadString());
            if (ordinary)
            {
                // Patch the selected operands with temporary row indexes for this
                // comparison only. ilemit later fills the same offsets with tokens.
                for (int i = 0; i < references.Count; i++)
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(references[i].Offset), i + 1);
                var module = new MessagePack.MessagePackReader(payload);
                var count = module.ReadArrayHeader();
                module.Skip(); // header
                for (int i = 1; i < count; i++)
                {
                    var part = DotKt.Klib.Metadata.PackageFragment.Parser.ParseFrom(
                        System.Buffers.BuffersExtensions.ToArray(module.ReadBytes().Value));
                    KlibStringTables.RestoreIndexedTable(part.Strings);
                    foreach (var link in new FirCallableTypes(part).Links())
                    {
                        var selected = references[link.Operand - 1].Key;
                        roles[selected] = (link.Receiver, link.Contexts);
                        // An indirect operand (event property -> adder) selects
                        // the Event row, not a Kotlin declaration of the method.
                        if (link.Name != null && linked.Contains(selected)) linked.Names[selected] = link.Name;
                        if (link.TopLevel) topLevel.Add(selected);
                        else members.Add(selected, link.Owner);
                        if (link.Types != null && !linked.Transformed.Contains(selected))
                            linked.Types.Add(selected, link.Types);
                    }
                }
                foreach (var (offset, _) in references) payload.AsSpan(offset, sizeof(int)).Clear();
            }
            linked.Modules.Add((file, payload, references));
            file.KotlinMetadata = default;
        }
        if (ordinary)
        {
            PreferFirOwners(files, topLevel, members, linked);
            foreach (var file in files)
                foreach (var method in file.Methods.OrEmpty().Concat(file.Types.OrEmpty().SelectMany(t => t.Methods.OrEmpty())))
                    if (method.RoundtripDeclarationIdentity.OrDefault() is { } identity &&
                        identity.DeclarationId.OrDefault() is { } key)
                    {
                        // A generated entry can share a selected callable's
                        // logical name, or just the CLI spelling of a helper.
                        linked.Names.TryAdd(key, identity.DeclarationSourceName.OrDefault() ?? method.Name.Value);
                        if (roles.TryGetValue(key, out var layout))
                            PreferFirRoles(method, layout.Receiver, layout.Contexts);
                    }
        }
        return linked;
    }

    // Use selected MethodDefs (including the adder selected for a field-like
    // event), not source callable IDs. A facade can span multiple files.
    static void PreferFirOwners(IEnumerable<BirFileDeclaration> files, HashSet<string> topLevel,
        Dictionary<string, FirOwner> members, FirLinks linked)
    {
        static bool Linked(BirRoundtripDeclarationIdentity source, HashSet<string> selected) =>
            source?.DeclarationId.OrDefault() is { } key && selected.Contains(key);
        var facades = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (file.Methods.OrEmpty().Any(m => Linked(m.RoundtripDeclarationIdentity.OrDefault(), topLevel)))
                facades.Add(file.FileClass.Value);
            foreach (var type in file.Types.OrEmpty())
            {
                var sources = type.Ctors.OrEmpty().Select(c => c.RoundtripDeclarationIdentity.OrDefault())
                    .Concat(type.Methods.OrEmpty().Where(m => !m.Static.OrDefault()).Select(m => m.RoundtripDeclarationIdentity.OrDefault()))
                    .Select(d => d?.DeclarationId.OrDefault() is string key ? members.GetValueOrDefault(key) : null)
                    .Where(o => o != null).Distinct().Take(2).ToArray();
                bool ownsTopLevel = type.Methods.OrEmpty().Any(m => Linked(m.RoundtripDeclarationIdentity.OrDefault(), topLevel));
                if (type.RoundtripTypeFacts is { Role: KotlinTypeRole.Authored } &&
                    // A moved top-level declaration would identify a facade on
                    // import. Keep an explicit role for its actual class instead.
                    !ownsTopLevel && sources is [var source])
                    linked.Owners.Add(type, source);
                // CLR already carries CompilerGenerated. An explicit exception is
                // needed only if this owner also hosts a source declaration.
                if (type.RoundtripTypeFacts is { Role: KotlinTypeRole.Implementation } implementation &&
                    type.Generated.OrDefault() && type is not BirEnumDefinition && sources.Length == 0 && !ownsTopLevel)
                    type.RoundtripTypeFacts = implementation with { Role = KotlinTypeRole.None };
            }
        }
        foreach (var file in files)
            if (file.RoundtripMetadataPending.OrDefault() && facades.Contains(file.FileClass.Value))
                file.RoundtripMetadataPending = default;
    }

    // Record actual callable entries, not a prediction made before their
    // final physical links and signature deltas have been selected.
    internal static void PublishSourceDeclarations(FirLinks linked)
    {
        var entries = linked.Supplemental;
        foreach (var (file, payload, references) in linked.Modules)
        {
            var envelope = BirCarrier.EncodeMetadata(payload, (ref MessagePack.MessagePackWriter writer, byte[] module) => {
                writer.WriteArrayHeader(2);
                writer.WriteRaw(module);
                writer.Write(new byte[sizeof(int) * entries.Count]);
            });
            var carrier = PlacementCarrier(CompilerCarrierCatalog.KotlinMetadata, envelope, BirCarrier.KlibV1);
            if (references.Count != 0 || entries.Count != 0)
            {
                // The original module immediately follows the fixarray(2) header.
                for (int i = 0; i < references.Count; i++)
                    references[i] = (references[i].Offset + 1, references[i].Key);
                for (int i = 0; i < entries.Count; i++)
                    references.Add((envelope.Length - sizeof(int) * (entries.Count - i), entries[i]));
                var bytes = (BirOpaqueBytes)carrier.Args.Value[1];
                bytes.TokenOffsets = references.Select(r => r.Offset).ToArray();
                bytes.TokenKeys = references.Select(r => r.Key).ToArray();
            }
            file.AssemblyAttrs = Add(file.AssemblyAttrs, carrier);
        }
    }

    const string ANullable      = ClrNs + "NullableAttribute";
    const string ANullableCtx   = ClrNs + "NullableContextAttribute";

    // Copy this source resolution fact independently of unrelated declaration attributes.
    public static void CopySourceOverloadPriority(JsonObject source, JsonObject target)
    {
        if (source["attrs"] is not JsonArray attributes) return;
        foreach (var attribute in attributes.OfType<JsonObject>())
            if (TypeJson.OwnerName(attribute["attr"]) == SourceLowPriority)
                Append(target, (JsonObject)attribute.DeepClone());
    }

    // A compile-time-only carrier (round-trip surface / @Clr* binding / NRT) — dropped from the shipping runtime dll.
    // A retained Kotlin annotation is not a compile-time-only CLR binding. The same frontend retention
    // policy applies in app, ref and runtime builds.
    static bool IsRuntimeStrippable(string fqn) =>
        (fqn.StartsWith(Ns, StringComparison.Ordinal) && fqn is not (RuntimeClassifierAttribute or RuntimeCompanionAttribute or RuntimeAliasedCompanionAttribute))
        || fqn.StartsWith("kotlin.clr.", StringComparison.Ordinal)  // @Clr* binding surface (ref-side only)
        || fqn == ANullable || fqn == ANullableCtx;           // NRT [Nullable]/[NullableContext]

    // ---------------------------------------------------------------------------------------------------------------
    // ATTRIBUTE-INSTANCE builders (a CIR `attrs` entry {attr, args:[…]} routed through ilemit's generic BuildCab).
    // ---------------------------------------------------------------------------------------------------------------

    static JsonObject Marker(string attr, params JsonObject[] args)
    {
        var arr = new JsonArray();
        var argTypes = new JsonArray();
        foreach (var a in args)
        {
            arr.Add(a);
            argTypes.Add(a["bytes"] != null
                ? new JsonObject { ["t"] = "array", ["elem"] = Fqn("System.Byte") }
                : a["type"]?.DeepClone());
        }
        var marker = new JsonObject { ["attr"] = TypeJson.Fqn(attr), ["argTypes"] = argTypes, ["args"] = arr };
        if (attr is ANullable or ANullableCtx)
        {
            marker["attrExternal"] = true;
            // A compile-reference set can contain private compiler-synthesized Nullable* lookalikes in arbitrary
            // libraries. Carry the physical declaration owner so ilemit links the target BCL constructor rather than
            // re-resolving a name that is not globally unique.
            marker["attrAssembly"] = "System.Runtime";
        }
        return marker;   // `attr` is a structured `{t:fqn}` node (#48)
    }

    static JsonObject StringArg(string s) => new() { ["value"] = s, ["type"] = Fqn("System.String") };
    // A `bytes` arg-value kind (base64): ilemit's ConstArgValue decodes it to a real byte[] (mutually exclusive with
    // `value`/`type`). Used for the carrier payloads AND the nested NullableAttribute(byte[]) form.
    static JsonObject BytesArg(string base64) => new() { ["bytes"] = base64 };

    static JsonObject Fqn(string name) => new() { ["t"] = "fqn", ["name"] = name };

    // ---------------------------------------------------------------------------------------------------------------
    // attrs-array mutation helpers (create on first use).
    // ---------------------------------------------------------------------------------------------------------------
    static void Append(JsonObject decl, JsonObject attr)
    {
        if (decl["attrs"] is not JsonArray a) { a = new JsonArray(); decl["attrs"] = a; }
        a.Add(attr);
    }

    static bool ModFlag(JsonObject obj, string name) =>
        obj["mods"] is JsonObject m && (m[name] as JsonValue)?.GetValue<bool>() == true;

    // ---------------------------------------------------------------------------------------------------------------
    // The embedded attribute-class defs, emitted ONCE as a dedicated synthetic CIR file. Each is `internal sealed :
    // System.Attribute` with the constructor signatures defined by the compiler-metadata carrier ABI. `final:true`
    // maps to TypeAttributes.Sealed; `generated:true` makes ilemit stamp the
    // STANDARD [CompilerGenerated] trust marker. dll2klib accepts DotKt metadata only from carrier definitions bearing
    // that marker in an explicitly marked DotKt assembly, so a C# lookalike with the same full name is inert. Ctor params carry
    // NO name (a named ctor param would mint Param rows the embedded attrs never had); the empty body chains to
    // Attribute()'s protected ctor.
    // ---------------------------------------------------------------------------------------------------------------
    // The catalog emits each carrier with exactly its one authored constructor.
    internal const int CompilerCarrierConstructorIndex = 0;

    public static CirFileDeclaration SynthDefsFile(ReferenceMetadataIndex refs, bool runtimeOnly = false)
    {
        // Resolve the shared base delegation BEFORE any ctor is built, so every synthesized class states the
        // member it delegates to rather than describing it.
        var baseConstructor = ClrMemberResolution.ParameterlessBaseCtorRef(null, refs, "System.Attribute");
        CirConstructor Ctor(params CirParameter[] parameters) => new() {
            Vis = "public", Params = parameters, BaseArgs = Array.Empty<ICirExpression>(),
            BaseCtorRef = baseConstructor, Body = [],
        };
        // The runtime checks assignability to the emitted classifier interface
        // for erased array stores. The declaration token must retain its actual
        // interface implementations even if no static cast demands them.
        var interfaces = ClrMemberResolution.BindFrameworkAttribute(new AttributeApplication(
            new TypeNode.Fqn("System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembersAttribute"),
            [new TypeNode.Fqn("System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes")],
            [new AttributeArgument.Int32Value((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.Interfaces)],
            AttrExternal: true, AttrAssembly: "System.Runtime"), refs);
        var mode = runtimeOnly ? CarrierMode.Runtime : CarrierMode.Ordinary;
        var types = CompilerCarrierCatalog.Definitions.Where(definition => (definition.Mode & mode) != 0).Select(definition =>
        {
            var parameters = definition.Arguments.Select(argument => argument switch {
                CarrierArgument.String => Param("System.String"),
                CarrierArgument.Bytes => Param(ByteArrayType()),
                CarrierArgument.Int32 => Param("System.Int32"),
                CarrierArgument.Type => Param(refs.PlatformTypeNode("System.Type")),
                CarrierArgument.Boolean => Param("System.Boolean"),
                _ => throw new InvalidOperationException("Unknown compiler carrier parameter"),
            }).ToArray();
            if (definition.TrimInterfacesSlot >= 0)
                parameters[definition.TrimInterfacesSlot] = parameters[definition.TrimInterfacesSlot] with { Attrs = new[] { interfaces } };
            var constructor = Ctor(parameters);
            return definition.Sites == CarrierSite.Assembly
                ? SourceAttributeDefinition(definition, refs, constructor)
                : AttrClass(definition.Name, refs, constructor);
        }).ToArray();
        return new CirFileDeclaration
        {
            FileClass = "", Methods = [], Fields = [], Types = types,
        };
    }

    static CirTypeDeclaration SourceAttributeDefinition(CompilerCarrier definition, ReferenceMetadataIndex refs, CirConstructor constructor)
    {
        var usage = new AttributeApplication(new TypeNode.Fqn("System.AttributeUsageAttribute"),
            [new TypeNode.Fqn("System.AttributeTargets")], [new AttributeArgument.Int32Value(1)],
            AttrExternal: true, AttrAssembly: "System.Runtime", NamedArgs: [
                new NamedAttributeArgument("property", "AllowMultiple", new TypeNode.Fqn("System.Boolean"), new AttributeArgument.BooleanValue(definition.Repeated)),
                new NamedAttributeArgument("property", "Inherited", new TypeNode.Fqn("System.Boolean"), new AttributeArgument.BooleanValue(false)),
            ]);
        return AttrClass(definition.Name, refs, constructor) with {
            Attrs = new[] { ClrMemberResolution.BindFrameworkAttribute(usage, refs) },
        };
    }

    static CirTypeDeclaration AttrClass(string fqn, ReferenceMetadataIndex refs, params CirConstructor[] ctors) => new() {
        Name = fqn, Kind = CirTypeKind.Class, Vis = "internal", Final = true, Generated = true,
        Base = refs.PlatformTypeNode("System.Attribute"), Interfaces = Array.Empty<TypeNode>(),
        Fields = Array.Empty<CirField>(), Methods = Array.Empty<CirMethod>(), Ctors = ctors,
    };

    // A ctor param with a bare CLR type and NO name; omitting the name means no Param metadata row is required.
    static CirParameter Param(string fqn) => new() { Type = new TypeNode.Fqn(fqn) };
    static CirParameter Param(TypeNode type) => new() { Type = type };

    static TypeNode ByteArrayType() => new TypeNode.Array(new TypeNode.Fqn("System.Byte"));
}
