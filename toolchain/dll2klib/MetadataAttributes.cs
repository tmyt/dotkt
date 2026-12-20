#nullable enable
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.Json;
using DotKt.Bir;
using DotKt.Toolchain;

internal sealed class MetadataAttributes
{
    internal const string DotKtNs = CompilerCarrierCatalog.Namespace;
    internal const string Nullable = "System.Runtime.CompilerServices.NullableAttribute";
    internal const string NullableContext = "System.Runtime.CompilerServices.NullableContextAttribute";
    internal const string MaybeNull = "System.Diagnostics.CodeAnalysis.MaybeNullAttribute";
    internal const string NotNull = "System.Diagnostics.CodeAnalysis.NotNullAttribute";
    internal const string KotlinBasicEnum = CompilerCarrierCatalog.BasicEnum;
    internal const string KotlinBasicEnumOrdinal = CompilerCarrierCatalog.BasicEnumOrdinal;
    internal const string KotlinEnumRuntimeApi = CompilerCarrierCatalog.EnumRuntimeApi;
    internal const string KotlinCompanionInstance = CompilerCarrierCatalog.CompanionInstance;

    private readonly MetadataReader _md;
    private readonly bool _dotKtAssembly;
    private readonly Lazy<bool> _standardLibrary;
    private sealed record TrustedCarriers(Dictionary<string, TypeDefinitionHandle> ByName,
        Dictionary<TypeDefinitionHandle, CompilerCarrier> ByDefinition);
    private readonly Lazy<TrustedCarriers> _trusted;
    private readonly ConcurrentDictionary<EntityHandle, CompilerCarrier?> _carrierConstructors = new();
    private readonly Lazy<bool> _carrierAdmissions;
    private readonly ConcurrentDictionary<EntityHandle, string> _attributeTypeNames = new();
    private readonly ConcurrentDictionary<EntityHandle, DeclarationIdentityMetadata?> _identities = new();
    private readonly ConcurrentDictionary<TypeDefinitionHandle, TypeMetadata?> _types = new();
    private readonly ConcurrentDictionary<EntityHandle, MemberMetadata?> _members = new();
    private readonly ConcurrentDictionary<EntityHandle, SlotMetadata?> _slots = new();
    private readonly ConcurrentDictionary<TypeDefinitionHandle, int> _sourceOwnerArities = new();
    private readonly Lazy<MethodDefinitionHandle[]> _slotParameterOwners;
    private readonly Lazy<IReadOnlyDictionary<TypeDefinitionHandle, CompanionAssociation>> _companions;
    private readonly Lazy<IReadOnlyDictionary<TypeDefinitionHandle, RichEnumAssociation>> _richEnums;

    public MetadataAttributes(MetadataReader md)
    {
        _md = md;
        _slotParameterOwners = new(IndexSlotParameterOwners);
        _companions = new(IndexCompanionAssociations);
        _richEnums = new(IndexRichEnums);
        _carrierAdmissions = new(CheckCarrierAdmissions);
        _dotKtAssembly = HasAssemblyMarker();
        _standardLibrary = new(() => HasStandardLibraryMarker());
        _trusted = new(IndexTrustedCarriers);
    }

    private TrustedCarriers IndexTrustedCarriers()
    {
        var byName = new Dictionary<string, TypeDefinitionHandle>(StringComparer.Ordinal);
        var byDefinition = new Dictionary<TypeDefinitionHandle, CompilerCarrier>();
        if (_dotKtAssembly)
        {
            foreach (var handle in _md.TypeDefinitions)
            {
                var def = _md.GetTypeDefinition(handle);
                var name = FullName(def.Namespace, def.Name);
                if (CompilerCarrierCatalog.Find(name) is { } carrier && def.GetDeclaringType().IsNil &&
                    _md.StringComparer.Equals(def.Namespace, DotKtNs[..^1]) &&
                    HasFrameworkCompilerGenerated(handle))
                {
                    if (!byName.TryAdd(name, handle))
                        throw new InvalidDataException($"duplicate trusted [{name}] TypeDef");
                    byDefinition.Add(handle, carrier);
                }
            }
        }
        return new(byName, byDefinition);
    }

    public bool IsDotKtAssembly => _dotKtAssembly;

    internal bool IsDotKtImplementationMethod(MethodDefinitionHandle method) => IsDotKtAssembly &&
        Has(method, "System.Runtime.CompilerServices.CompilerGeneratedAttribute", requireTrust: false);

    public bool IsStandardLibrary => _standardLibrary.Value;
    // The two CLR stdlib twins share the compiler-supplied KLIB authority.
    internal const string StdlibClassifierAssembly = "DotKt.Stdlib";
    internal string? ClassifierAssembly => !_md.IsAssembly ? null
        : IsStandardLibrary ? StdlibClassifierAssembly : _md.GetString(_md.GetAssemblyDefinition().Name);

    public bool OwnsKotlinAbi(TypeDefinitionHandle owner) => IsDotKtAssembly
        && TypeFacts(owner) is { } facts && (facts.Role is KotlinTypeRole.Authored or KotlinTypeRole.Implementation
            or KotlinTypeRole.FileFacade || facts.HasFlag(KotlinTypeFlags.ConstructedDispatch) ||
            facts.Representation is not null || facts.Companion is not null || facts.Statics is not null);

    public bool DefinesTrustedCarrier(string name) => _trusted.Value.ByName.ContainsKey(name);

    internal void ValidateCompilerCarriers() => _ = _carrierAdmissions.Value;

    private bool CheckCarrierAdmissions()
    {
        if (_trusted.Value.ByDefinition.Count == 0) return true;
        var seen = new HashSet<(EntityHandle, string)>();
        foreach (var handle in _md.CustomAttributes)
        {
            var row = _md.GetCustomAttribute(handle);
            if (CarrierConstructor(row.Constructor) is not { } carrier) continue;
            if (row.Parent.IsNil || !MetadataTokens.TryGetTableIndex(row.Parent.Kind, out var table) ||
                MetadataTokens.GetRowNumber(row.Parent) > _md.GetTableRowCount(table))
                throw new InvalidDataException($"trusted [{carrier.Name}] has a missing metadata target");
            var site = CarrierTarget(row.Parent);
            if ((carrier.Sites & site) == 0)
                throw new InvalidDataException($"trusted [{carrier.Name}] must annotate {carrier.Sites}, not {row.Parent.Kind}");
            if (!carrier.Repeated && !seen.Add((row.Parent, carrier.Name)))
                throw new InvalidDataException($"duplicate trusted [{carrier.Name}] carriers");
        }
        return true;
    }

    private CarrierSite CarrierTarget(EntityHandle site) => site.Kind switch
    {
        HandleKind.AssemblyDefinition => CarrierSite.Assembly,
        HandleKind.TypeDefinition => CarrierSite.Type,
        HandleKind.MethodDefinition => _md.GetString(_md.GetMethodDefinition((MethodDefinitionHandle)site).Name) switch {
            ".ctor" => CarrierSite.Constructor, ".cctor" => 0, _ => CarrierSite.Method,
        },
        HandleKind.Parameter => _md.GetParameter((ParameterHandle)site).SequenceNumber == 0
            ? CarrierSite.Return : CarrierSite.Parameter,
        HandleKind.FieldDefinition => (_md.GetFieldDefinition((FieldDefinitionHandle)site).Attributes & FieldAttributes.Literal) != 0
            ? CarrierSite.LiteralField : CarrierSite.Field,
        HandleKind.PropertyDefinition => CarrierSite.Property,
        _ => 0,
    };

    internal TypeMetadata? TypeFacts(TypeDefinitionHandle owner)
    {
        if (owner.IsNil || !DefinesTrustedCarrier(TypeMetadataCodec.AttributeName)) return null;
        return _types.GetOrAdd(owner, ReadTypeFacts);
    }

    internal IReadOnlyDictionary<int, TypeMetadata> ReadTypeTable()
    {
        ValidateTypeMetadata();
        return _types.Where(pair => pair.Value is not null)
            .ToDictionary(pair => MetadataTokens.GetToken(pair.Key), pair => pair.Value!);
    }

    internal sealed record CompanionAssociation(
        TypeDefinitionHandle Owner, FieldDefinitionHandle Singleton, CompanionTypeMetadata Facts);

    internal IReadOnlyDictionary<TypeDefinitionHandle, CompanionAssociation> CompanionAssociations => _companions.Value;

    internal sealed record RichEnumAssociation(
        ImmutableArray<(RichEnumEntryMetadata Entry, FieldDefinitionHandle Field)> Entries,
        string Name, string Ordinal, string Values, string ValueOf,
        FieldDefinitionHandle NameField, FieldDefinitionHandle OrdinalField,
        MethodDefinitionHandle ValuesMethod, MethodDefinitionHandle ValueOfMethod);

    internal IReadOnlyDictionary<TypeDefinitionHandle, RichEnumAssociation> RichEnums => _richEnums.Value;

    private IReadOnlyDictionary<TypeDefinitionHandle, RichEnumAssociation> IndexRichEnums()
    {
        var result = new Dictionary<TypeDefinitionHandle, RichEnumAssociation>();
        if (!DefinesTrustedCarrier(TypeMetadataCodec.AttributeName) && !DefinesTrustedCarrier(KotlinEnumRuntimeApi))
            return result;
        ValidateTypeMetadata();
        var apis = new Dictionary<TypeDefinitionHandle, CustomAttribute>();
        foreach (var attributeHandle in _md.CustomAttributes)
        {
            var attribute = _md.GetCustomAttribute(attributeHandle);
            if (!IsExactTrustedCarrier(attribute, KotlinEnumRuntimeApi)) continue;
            apis.Add((TypeDefinitionHandle)attribute.Parent, attribute);
        }
        foreach (var (owner, facts) in _types)
        {
            if (facts is null || facts.RichEntries.IsDefault) continue;
            if (!apis.Remove(owner, out var api))
                throw MalformedRichEnum($"missing EnumRuntimeApi on '{DefinitionName(owner)}'");
            result.Add(owner, ResolveRichEnum(owner, facts.RichEntries, api));
        }
        if (apis.Count != 0)
            throw MalformedRichEnum($"EnumRuntimeApi without rich entries on '{DefinitionName(apis.Keys.First())}'");
        return result;
    }

    private RichEnumAssociation ResolveRichEnum(TypeDefinitionHandle owner, ImmutableArray<RichEnumEntryMetadata> entries,
        CustomAttribute api)
    {
        var definition = _md.GetTypeDefinition(owner);
        try
        {
            var baseType = definition.BaseType;
            if (definition.GetGenericParameters().Count != 0 || (definition.Attributes & TypeAttributes.Interface) != 0 ||
                baseType.IsNil || IsFrameworkType(baseType, "ValueType") || IsFrameworkType(baseType, "Enum") ||
                ExactBareMarkerCount(owner, KotlinBasicEnum) != 0)
                throw new BadImageFormatException("expected a non-generic reference class, not a basic enum");
            var blob = _md.GetBlobReader(api.Value);
            if (blob.ReadUInt16() != 1) throw new BadImageFormatException("EnumRuntimeApi prolog");
            var name = ReadName(ref blob);
            var ordinal = ReadName(ref blob);
            var values = ReadName(ref blob);
            var valueOf = ReadName(ref blob);
            if (blob.ReadUInt16() != 0 || blob.RemainingBytes != 0)
                throw new BadImageFormatException("EnumRuntimeApi named arguments");

            var fields = definition.GetFields().ToLookup(handle => _md.GetString(_md.GetFieldDefinition(handle).Name),
                StringComparer.Ordinal);
            FieldDefinitionHandle RequireField(string physical, string role, bool entry, SignatureTypeCode primitive = default)
            {
                if (fields[physical].Take(2).ToArray() is not [var handle])
                    throw new BadImageFormatException($"{role} field '{physical}' is missing or ambiguous");
                var field = _md.GetFieldDefinition(handle);
                var required = FieldAttributes.Public | FieldAttributes.InitOnly | (entry ? FieldAttributes.Static : 0);
                var signature = _md.GetBlobReader(field.Signature);
                if ((field.Attributes & (FieldAttributes.FieldAccessMask | FieldAttributes.InitOnly |
                        FieldAttributes.Static | FieldAttributes.Literal)) != required ||
                    signature.ReadSignatureHeader().RawValue != 0x06 ||
                    !(entry ? ReadSelf(ref signature) : ReadEnumScalar(ref signature, primitive)) ||
                    signature.RemainingBytes != 0)
                    throw new BadImageFormatException($"{role} field '{physical}' has the wrong CLR shape");
                return handle;
            }
            bool ReadSelf(ref BlobReader signature) =>
                signature.ReadByte() == 0x12 && signature.ReadTypeHandle() == (EntityHandle)owner;

            MethodDefinitionHandle RequireMethod(string physical, bool vector)
            {
                bool Matches(MethodDefinitionHandle handle)
                {
                    var method = _md.GetMethodDefinition(handle);
                    if (!_md.StringComparer.Equals(method.Name, physical) ||
                        (method.Attributes & (MethodAttributes.MemberAccessMask | MethodAttributes.Static)) !=
                            (MethodAttributes.Public | MethodAttributes.Static) ||
                        method.GetGenericParameters().Count != 0 ||
                        !HasFrameworkCompilerGenerated(handle))
                        return false;
                    var signature = _md.GetBlobReader(method.Signature);
                    return signature.ReadSignatureHeader().RawValue == 0 &&
                        signature.ReadCompressedInteger() == (vector ? 0 : 1) &&
                        (!vector || signature.ReadSignatureTypeCode() == SignatureTypeCode.SZArray) &&
                        ReadSelf(ref signature) &&
                        (vector || ReadEnumScalar(ref signature, SignatureTypeCode.String)) && signature.RemainingBytes == 0;
                }
                return definition.GetMethods().Where(Matches).Take(2).ToArray() is [var method] ? method :
                    throw new BadImageFormatException($"physical API '{physical}' is missing or ambiguous");
            }

            return new(entries.Select(entry => (entry, RequireField(entry.PhysicalField, "entry", entry: true))).ToImmutableArray(),
                name, ordinal, values, valueOf, RequireField(name, "name", entry: false, SignatureTypeCode.String),
                RequireField(ordinal, "ordinal", entry: false, SignatureTypeCode.Int32),
                RequireMethod(values, vector: true), RequireMethod(valueOf, vector: false));
        }
        catch (BadImageFormatException ex)
        {
            throw MalformedRichEnum($"'{DefinitionName(owner)}': {ex.Message}", ex);
        }

        static string ReadName(ref BlobReader blob) => blob.ReadSerializedString() is { Length: > 0 } name ? name :
            throw new BadImageFormatException("expected a non-empty name in EnumRuntimeApi");
    }

    private static InvalidDataException MalformedRichEnum(string cause, Exception? inner = null) =>
        new("malformed rich enum [KotlinTypeMetadata / KotlinEnumRuntimeApi]: " + cause, inner);

    private bool ReadEnumScalar(ref BlobReader signature, SignatureTypeCode primitive)
    {
        var code = signature.ReadByte();
        if (code == (byte)primitive) return true;
        // The stdlib reference image stores the Kotlin nominal scalar classes.
        // Its runtime twin and ordinary applications use substituted CLR scalars.
        if (!IsStandardLibrary || code != 0x12 ||
            signature.ReadTypeHandle() is not { Kind: HandleKind.TypeDefinition } handle)
            return false;
        var type = _md.GetTypeDefinition((TypeDefinitionHandle)handle);
        return type.GetDeclaringType().IsNil && _md.StringComparer.Equals(type.Namespace, "kotlin") &&
            _md.StringComparer.Equals(type.Name, primitive == SignatureTypeCode.String ? "String" : "Int");
    }

    internal bool HasCompanionInstanceLink(TypeDefinitionHandle owner) =>
        DefinesTrustedCarrier(KotlinCompanionInstance) && _md.GetCustomAttributes(owner)
            .Select(_md.GetCustomAttribute).Any(row => IsExactTrustedCarrier(row, KotlinCompanionInstance));

    private IReadOnlyDictionary<TypeDefinitionHandle, CompanionAssociation> IndexCompanionAssociations()
    {
        var result = new Dictionary<TypeDefinitionHandle, CompanionAssociation>();
        if (!DefinesTrustedCarrier(TypeMetadataCodec.AttributeName)) return result;
        ValidateTypeMetadata();
        var claims = _types.Where(pair => pair.Value?.Companion is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Value!.Companion!);
        if (claims.Count == 0) return result;

        // A forward link names an actual CLR TypeDef. Do not key this join by
        // the separately recorded Kotlin owner, or by a generated CLR suffix.
        var names = _md.TypeDefinitions.ToLookup(handle => NativeSignatureReader.NominalLeaf(_md, handle).Name,
            StringComparer.Ordinal);
        var ownersByCarrier = new Dictionary<TypeDefinitionHandle, TypeDefinitionHandle>();
        var physicalOwners = new HashSet<TypeDefinitionHandle>();
        var semanticOwners = new HashSet<string>(StringComparer.Ordinal);
        var linkCounts = new Dictionary<TypeDefinitionHandle, int>();
        foreach (var handle in _md.CustomAttributes)
        {
            var row = _md.GetCustomAttribute(handle);
            if (row.Parent.Kind != HandleKind.TypeDefinition || !IsExactTrustedCarrier(row, KotlinCompanionInstance))
                continue;
            var owner = (TypeDefinitionHandle)row.Parent;
            linkCounts[owner] = linkCounts.GetValueOrDefault(owner) + 1;
            var carrier = CompanionLinkTarget(row, names);
            if (!claims.TryGetValue(carrier, out var facts)) continue;
            if (!ownersByCarrier.TryAdd(carrier, owner) || !physicalOwners.Add(owner) || !semanticOwners.Add(facts.Owner))
                throw MalformedCompanion("multiple companion claims for the same owner or carrier");
        }

        // Projection interns source names in carrier TypeDef order, not the
        // order of the forward attributes on their owners.
        foreach (var (carrier, facts) in claims.OrderBy(pair => MetadataTokens.GetRowNumber(pair.Key)))
        {
            if (!ownersByCarrier.TryGetValue(carrier, out var owner))
                throw MalformedCompanion($"no exact local CompanionInstance link for '{facts.Owner}.{facts.Name}'");
            if (linkCounts[owner] != 1)
                throw MalformedCompanion($"multiple CompanionInstance links on owner '{facts.Owner}'");
            result.Add(carrier, new(owner, ValidateCompanionShape(carrier, owner), facts));
        }
        return result;
    }

    private TypeDefinitionHandle CompanionLinkTarget(CustomAttribute row, ILookup<string, TypeDefinitionHandle> names)
    {
        // An unrelated runtime-only record is not a source claim. A record
        // that cannot identify its exact local target does not satisfy T6.
        try
        {
            var value = _md.GetBlobReader(row.Value);
            if (value.ReadUInt16() != 1 || value.ReadSerializedString() is not { } serialized ||
                value.ReadUInt16() != 0 || value.RemainingBytes != 0)
                return default;
            // The producer writes the exact unqualified CLR name. Parsing a
            // reflection lookup string would discard leading whitespace even
            // though it is part of the TypeDef name. Assembly-qualified and
            // constructed spellings do not match the escaped local names.
            return names[serialized].Take(2).ToArray() is [var local] ? local : default;
        }
        catch (BadImageFormatException) { return default; }
    }

    private FieldDefinitionHandle ValidateCompanionShape(TypeDefinitionHandle carrier, TypeDefinitionHandle owner)
    {
        var definition = _md.GetTypeDefinition(carrier);
        var declaring = definition.GetDeclaringType();
        var visibility = definition.Attributes & TypeAttributes.VisibilityMask;
        if (_md.GetTypeDefinition(owner).GetGenericParameters().Count != 0)
        {
            if (!declaring.IsNil || visibility != TypeAttributes.Public)
                throw MalformedCompanion("companion of a generic owner must be a public top-level type");
        }
        else
        {
            if (declaring != owner)
                throw MalformedCompanion("companion of a non-generic owner must be an ordinary nested type of that owner");
            if (visibility != TypeAttributes.NestedPublic)
                throw MalformedCompanion("nested companion must have NestedPublic visibility");
        }
        if (definition.GetGenericParameters().Count != 0)
            throw MalformedCompanion("companion must declare no generic parameters");
        if (TypeFacts(carrier)?.HasFlag(KotlinTypeFlags.Object) != true)
            throw MalformedCompanion("companion requires the Kotlin object flag");
        return definition.GetFields().Where(IsInstance).Take(2).ToArray() is [var singleton] ? singleton
            : throw MalformedCompanion("companion requires one public static self-typed $INSTANCE field");

        bool IsInstance(FieldDefinitionHandle handle)
        {
            var field = _md.GetFieldDefinition(handle);
            if (!_md.StringComparer.Equals(field.Name, "$INSTANCE") ||
                (field.Attributes & (FieldAttributes.Static | FieldAttributes.FieldAccessMask)) !=
                    (FieldAttributes.Static | FieldAttributes.Public))
                return false;
            var signature = _md.GetBlobReader(field.Signature);
            return signature.ReadSignatureHeader().RawValue == 0x06 && signature.ReadByte() == 0x12 &&
                signature.ReadTypeHandle() == (EntityHandle)carrier && signature.RemainingBytes == 0;
        }
    }

    private static InvalidDataException MalformedCompanion(string cause) =>
        new("malformed [KotlinTypeMetadata] companion: " + cause);

    internal void ValidateTypeMetadata()
    {
        const string name = TypeMetadataCodec.AttributeName;
        ValidateCompilerCarriers();
        if (!DefinesTrustedCarrier(name)) return;
        foreach (var handle in _md.CustomAttributes)
        {
            var row = _md.GetCustomAttribute(handle);
            if (row.Parent.Kind != HandleKind.TypeDefinition || !IsExactTrustedCarrier(row, name)) continue;
            _ = TypeFacts((TypeDefinitionHandle)row.Parent);
        }
    }

    private TypeMetadata? ReadTypeFacts(TypeDefinitionHandle owner)
    {
        try
        {
            if (ReadStructuralPayload(owner, TypeMetadataCodec.AttributeName) is not { } payload) return null;
            var definition = _md.GetTypeDefinition(owner);
            var parameters = definition.GetGenericParameters();
            var facts = TypeMetadataCodec.Decode(payload.Codec, payload.Content, parameters.Count);
            if (facts.ManagedReference is { } contract &&
                ((definition.Attributes & TypeAttributes.Interface) == 0 ||
                 !Has(owner, "System.Runtime.CompilerServices.CompilerGeneratedAttribute", requireTrust: false) ||
                 parameters.Any(handle => (_md.GetGenericParameter(handle).Attributes & GenericParameterAttributes.VarianceMask) != 0) ||
                 !HasExactManagedReferenceMethods(owner, contract)))
                throw new BadImageFormatException("managed-reference contract requires its selected methods on a generated invariant interface");
            return facts;
        }
        catch (BadImageFormatException ex)
        {
            throw new InvalidDataException("malformed [KotlinTypeMetadata] carrier: " + ex.Message, ex);
        }
    }

    private bool HasExactManagedReferenceMethods(TypeDefinitionHandle owner, ManagedReferenceTypeMetadata contract)
    {
        var slotMethod = _md.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(contract.SlotMethod));
        var invokerMethod = _md.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(contract.InvokerMethod));
        if (slotMethod.GetDeclaringType() != owner || invokerMethod.GetDeclaringType() != owner) return false;

        // Compare in the same declaring PE, including class/value kind,
        // exact nominal scope, custom modifiers and separate !/!! binders.
        var shape = new RawSignatureTypeProvider<object?>((reader, handle) =>
            handle.Kind == HandleKind.TypeReference
                ? RawSignatureTypeProvider<object?>.ScopedReferenceIdentity(reader, (TypeReferenceHandle)handle)
                : MetadataTokens.GetToken(handle).ToString(CultureInfo.InvariantCulture));
        var slot = slotMethod.DecodeSignature(shape, genericContext: null);
        var invoke = invokerMethod.DecodeSignature(shape, genericContext: null);
        return slot.Header.IsInstance && !invoke.Header.IsInstance &&
            (slot.Header.RawValue & ~0x20) == invoke.Header.RawValue &&
            slot.GenericParameterCount == invoke.GenericParameterCount &&
            invoke.RequiredParameterCount == slot.RequiredParameterCount + 1 &&
            invoke.ReturnType == slot.ReturnType &&
            invoke.ParameterTypes.Length == slot.ParameterTypes.Length + 1 &&
            invoke.ParameterTypes[0] == shape.GetPrimitiveType(PrimitiveTypeCode.Object) &&
            invoke.ParameterTypes.Skip(1).SequenceEqual(slot.ParameterTypes, StringComparer.Ordinal);
    }

    public string? SourceTypeVisibility(TypeDefinitionHandle handle)
    {
        var facts = TypeFacts(handle);
        if (facts?.Visibility is { } visibility) return visibility;
        var definition = _md.GetTypeDefinition(handle);
        return facts?.Role == KotlinTypeRole.Authored &&
            (definition.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.NestedAssembly ? "internal" : null;
    }

    public bool Has(EntityHandle owner, string name, bool requireTrust = true) =>
        Find(owner, name, requireTrust) is not null;

    // Exact trusted bare markers are structural contracts, not optional decoration. Unlike Has/All, this path keeps
    // duplicates and malformed blobs visible so a corrupted current-format carrier cannot silently become "absent".
    public int ExactBareMarkerCount(EntityHandle owner, string name)
    {
        if (owner.IsNil || !DefinesTrustedCarrier(name)) return 0;
        var count = 0;
        foreach (var handle in _md.GetCustomAttributes(owner))
        {
            var attribute = _md.GetCustomAttribute(handle);
            if (!IsExactTrustedCarrier(attribute, name)) continue;
            count++;
            try
            {
                var reader = _md.GetBlobReader(attribute.Value);
                if (reader.ReadUInt16() != 1 || reader.ReadUInt16() != 0 || reader.RemainingBytes != 0)
                    throw new BadImageFormatException("expected a bare marker with no named arguments");
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"malformed [{name}] carrier: {ex.Message}", ex);
            }
        }
        return count;
    }

    public Attr? Find(EntityHandle owner, string name, bool requireTrust = true)
    {
        if (owner.IsNil || (requireTrust && name.StartsWith(DotKtNs, StringComparison.Ordinal) &&
            !DefinesTrustedCarrier(name))) return null;
        return All(_md.GetCustomAttributes(owner), name, requireTrust).FirstOrDefault();
    }

    // The native enum metadata is the authority for its storage and constants.
    // Do not use FieldDef row order as the Kotlin declaration order.
    public (string Underlying, (string Name, int Ordinal, string PhysicalValue)[] Entries)? ReadBasicEnum(TypeDefinitionHandle handle)
    {
        var markers = ExactBareMarkerCount(handle, KotlinBasicEnum);
        if (markers == 0) return null;
        if (markers != 1) throw new InvalidDataException("duplicate trusted [KotlinBasicEnum] markers");
        try
        {
            return ReadMarkedBasicEnum(handle);
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or ArgumentException)
        {
            // The reference reader must not treat a malformed authenticated enum as a foreign CLR enum.
            throw new InvalidDataException("malformed native metadata for [KotlinBasicEnum]", ex);
        }
    }

    private (string Underlying, (string Name, int Ordinal, string PhysicalValue)[] Entries) ReadMarkedBasicEnum(TypeDefinitionHandle handle)
    {
        var type = _md.GetTypeDefinition(handle);
        var fields = type.GetFields().ToArray();
        var value = fields.SingleOrDefault(fieldHandle =>
        {
            var field = _md.GetFieldDefinition(fieldHandle);
            return _md.StringComparer.Equals(field.Name, "value__") && (field.Attributes & FieldAttributes.Static) == 0;
        });
        if (type.GetGenericParameters().Count != 0 || value.IsNil ||
            _md.GetBlobBytes(_md.GetFieldDefinition(value).Signature) is not [0x06, var code])
            throw new InvalidDataException("[KotlinBasicEnum] requires native integer enum storage");
        var underlying = (ConstantTypeCode)code switch
        {
            ConstantTypeCode.SByte => "System.SByte",
            ConstantTypeCode.Byte => "System.Byte",
            ConstantTypeCode.Int16 => "System.Int16",
            ConstantTypeCode.UInt16 => "System.UInt16",
            ConstantTypeCode.Int32 => "System.Int32",
            ConstantTypeCode.UInt32 => "System.UInt32",
            ConstantTypeCode.Int64 => "System.Int64",
            ConstantTypeCode.UInt64 => "System.UInt64",
            _ => throw new InvalidDataException("[KotlinBasicEnum] requires native integer enum storage"),
        };
        var entries = new List<(string Name, int Ordinal, string PhysicalValue)>();
        foreach (var fieldHandle in fields)
        {
            var field = _md.GetFieldDefinition(fieldHandle);
            if ((field.Attributes & (FieldAttributes.Literal | FieldAttributes.Static)) !=
                (FieldAttributes.Literal | FieldAttributes.Static)) continue;
            var ordinals = _md.GetCustomAttributes(fieldHandle).Select(_md.GetCustomAttribute)
                .Where(attribute => IsExactTrustedCarrier(attribute, KotlinBasicEnumOrdinal)).ToArray();
            if (ordinals.Length != 1)
                throw new InvalidDataException("each [KotlinBasicEnum] literal requires exactly one trusted ordinal");
            var position = _md.GetBlobReader(ordinals[0].Value);
            if (position.ReadUInt16() != 1) throw new BadImageFormatException("Invalid Kotlin enum ordinal prolog");
            var index = position.ReadInt32();
            if (position.ReadUInt16() != 0 || position.RemainingBytes != 0)
                throw new BadImageFormatException("Invalid Kotlin enum ordinal arguments");
            var defaultValue = field.GetDefaultValue();
            if (defaultValue.IsNil) throw new InvalidDataException("Kotlin enum literal has no CLR constant");
            var constant = _md.GetConstant(defaultValue);
            if (constant.TypeCode != (ConstantTypeCode)code)
                throw new InvalidDataException("Kotlin enum constant and value__ storage disagree");
            var payload = _md.GetBlobReader(constant.Value);
            var physical = constant.TypeCode switch
            {
                ConstantTypeCode.SByte => payload.ReadSByte().ToString(CultureInfo.InvariantCulture),
                ConstantTypeCode.Byte => payload.ReadByte().ToString(CultureInfo.InvariantCulture),
                ConstantTypeCode.Int16 => payload.ReadInt16().ToString(CultureInfo.InvariantCulture),
                ConstantTypeCode.UInt16 => payload.ReadUInt16().ToString(CultureInfo.InvariantCulture),
                ConstantTypeCode.Int32 => payload.ReadInt32().ToString(CultureInfo.InvariantCulture),
                ConstantTypeCode.UInt32 => payload.ReadUInt32().ToString(CultureInfo.InvariantCulture),
                ConstantTypeCode.Int64 => payload.ReadInt64().ToString(CultureInfo.InvariantCulture),
                ConstantTypeCode.UInt64 => payload.ReadUInt64().ToString(CultureInfo.InvariantCulture),
                _ => throw new InvalidDataException("Invalid Kotlin enum literal type"),
            };
            if (payload.RemainingBytes != 0) throw new BadImageFormatException("Invalid Kotlin enum constant");
            entries.Add((_md.GetString(field.Name), index, physical));
        }
        var ordered = entries.OrderBy(entry => entry.Ordinal).ToArray();
        if (!ordered.Select(entry => entry.Ordinal).SequenceEqual(Enumerable.Range(0, ordered.Length)) ||
            ordered.Select(entry => entry.Name).Distinct(StringComparer.Ordinal).Count() != ordered.Length ||
            ordered.Select(entry => entry.PhysicalValue).Distinct(StringComparer.Ordinal).Count() != ordered.Length)
            throw new InvalidDataException("Kotlin enum entries must have unique names, ordinal positions, and values");
        return (underlying, ordered);
    }

    // Return the exact metadata type handles behind matching custom-attribute applications. A name alone is not
    // enough for contracts such as [System.Flags]: an input assembly may define a same-FQN lookalike. The projection
    // layer resolves these handles through the selected reference universe before trusting the attribute.
    public IReadOnlyList<EntityHandle> AttributeTypes(EntityHandle owner, string name)
        => Applications(owner, name).Select(application => application.Type).ToArray();

    public IEnumerable<(EntityHandle Type, EntityHandle Constructor, BlobHandle Value)> Applications(EntityHandle owner, string name)
    {
        if (owner.IsNil) yield break;
        foreach (var handle in _md.GetCustomAttributes(owner))
        {
            var attribute = _md.GetCustomAttribute(handle);
            if (AttributeTypeName(attribute.Constructor) != name) continue;
            var type = AttributeType(attribute.Constructor);
            if (!type.IsNil) yield return (type, attribute.Constructor, attribute.Value);
        }
    }

    public byte? Byte(EntityHandle owner, string name, bool requireTrust = true) =>
        Find(owner, name, requireTrust)?.ByteValue;

    // Standard metadata contracts occasionally use a string-bearing attribute as a graph edge rather than as
    // optional decoration. Return every occurrence without the forgiving All(...) path so malformed blobs and
    // duplicate edges remain visible to the graph validator instead of being silently treated as absent.
    public IReadOnlyList<(EntityHandle Parent, string Value)> StringAttributes(string name)
    {
        var result = new List<(EntityHandle, string)>();
        foreach (var handle in _md.CustomAttributes)
        {
            var attribute = _md.GetCustomAttribute(handle);
            if (AttributeTypeName(attribute.Constructor) != name) continue;
            var decoded = Decode(name, attribute.Value);
            if (decoded.StringValue is not { } value)
                throw new InvalidDataException($"[{name}] must have one string constructor argument");
            result.Add((attribute.Parent, value));
        }
        return result;
    }

    internal DeclarationIdentityMetadata? DeclarationIdentity(EntityHandle owner)
    {
        if (owner.IsNil) return null;
        if (owner.Kind == HandleKind.MethodDefinition && !IsStandardLibrary) return Member(owner)?.Callable;
        return PhysicalIdentity(owner);
    }

    private DeclarationIdentityMetadata? PhysicalIdentity(EntityHandle owner) =>
        DefinesTrustedCarrier(DeclarationIdentityCodec.AttributeName) ? _identities.GetOrAdd(owner, ReadIdentity) : null;

    // KLIB and the reference reader must use the same selected MethodDef. The
    // declaration key is opaque to kotc; the token includes the ECMA table tag.
    internal string MethodReference(MethodDefinitionHandle method) =>
        $"{_md.GetGuid(_md.GetModuleDefinition().Mvid):N}:{MetadataTokens.GetToken(method):X8}";

    internal DeclarationIdentityMetadata? SelectedCallable(MethodDefinitionHandle method)
    {
        var declaration = DeclarationIdentity(method);
        return declaration is { PhysicalOnly: false } && (!IsStandardLibrary || Member(method)?.Link != null)
            ? declaration with { Id = MethodReference(method) } : declaration;
    }

    internal FieldDefinitionHandle SelectedValueField(TypeDefinitionHandle owner, ValueStorageMetadata storage)
    {
        var field = (FieldDefinitionHandle)MetadataTokens.EntityHandle(storage.FieldToken);
        if (_md.GetFieldDefinition(field).GetDeclaringType() != owner || (_md.GetFieldDefinition(field).Attributes & FieldAttributes.Static) != 0)
            throw new InvalidDataException("The Kotlin value-class storage has no exact instance FieldDef");
        if (storage.GetterToken is { } getterToken)
        {
            var getter = (MethodDefinitionHandle)MetadataTokens.EntityHandle(getterToken);
            if (_md.GetMethodDefinition(getter).GetDeclaringType() != owner || PhysicalMemberFrame(getter) is not { Static: false, MethodArity: 0, OperandCount: 0 })
                throw new InvalidDataException("The Kotlin value-class storage has no exact instance getter MethodDef");
            var accessor = Member(getter)?.Accessor;
            var association = NativePropertyAccessor(getter);
            if ((accessor?.Kind ?? association?.Kind) != "get" || (accessor?.Name ?? association?.Name) != storage.Property)
                throw new InvalidDataException("The selected value-class getter does not belong to the underlying Kotlin property");
        }
        return field;
    }

    // A base or interface edge may supply a nullability context, but its
    // TypeDef or InterfaceImpl is not a value slot in the shared binding.
    private static bool IsSlot(EntityHandle owner) =>
        owner.Kind is HandleKind.Parameter or HandleKind.PropertyDefinition or HandleKind.FieldDefinition;

    internal SlotMetadata? Slot(EntityHandle owner)
    {
        if (owner.IsNil || !IsSlot(owner) || !DefinesTrustedCarrier(SlotMetadataCodec.AttributeName)) return null;
        return _slots.GetOrAdd(owner, ReadSlot);
    }

    internal MemberMetadata? Member(EntityHandle owner)
    {
        if (owner.IsNil || !DefinesTrustedCarrier(MemberMetadataCodec.AttributeName)) return null;
        return _members.GetOrAdd(owner, ReadMember);
    }

    internal IReadOnlyDictionary<int, MemberMetadata> ReadMemberTable()
    {
        ValidateMembers();
        return _members.Where(pair => pair.Value is not null)
            .ToDictionary(pair => MetadataTokens.GetToken(pair.Key), pair => pair.Value!);
    }

    internal void ValidateMembers()
    {
        ValidateCompilerCarriers();
        if (!DefinesTrustedCarrier(MemberMetadataCodec.AttributeName)) return;
        foreach (var handle in _md.CustomAttributes)
        {
            var row = _md.GetCustomAttribute(handle);
            if (row.Parent.Kind is HandleKind.MethodDefinition or HandleKind.FieldDefinition &&
                IsExactTrustedCarrier(row, MemberMetadataCodec.AttributeName)) _ = Member(row.Parent);
        }
    }

    private readonly ConcurrentDictionary<TypeDefinitionHandle,
        Dictionary<MethodDefinitionHandle, (PropertyDefinitionHandle Row, string Name, string Kind)?>> _nativePropertyAccessors = new();

    internal (PropertyDefinitionHandle Row, string Name, string Kind)? NativePropertyAccessor(MethodDefinitionHandle method)
    {
        if (method.IsNil) return null;
        var owner = _md.GetMethodDefinition(method).GetDeclaringType();
        if (owner.IsNil) return null;
        return _nativePropertyAccessors.GetOrAdd(owner, IndexNativePropertyAccessors).GetValueOrDefault(method);
    }

    private Dictionary<MethodDefinitionHandle, (PropertyDefinitionHandle Row, string Name, string Kind)?>
        IndexNativePropertyAccessors(TypeDefinitionHandle owner)
    {
        var result = new Dictionary<MethodDefinitionHandle, (PropertyDefinitionHandle, string, string)?>();
        foreach (var handle in _md.GetTypeDefinition(owner).GetProperties())
        {
            var property = _md.GetPropertyDefinition(handle);
            var accessors = property.GetAccessors();
            var name = _md.GetString(property.Name);
            Add(accessors.Getter, handle, name, "get");
            Add(accessors.Setter, handle, name, "set");
        }
        return result;

        void Add(MethodDefinitionHandle accessor, PropertyDefinitionHandle property, string name, string kind)
        {
            if (accessor.IsNil || _md.GetMethodDefinition(accessor).GetDeclaringType() != owner) return;
            if (!result.TryAdd(accessor, (property, name, kind))) result[accessor] = null;
        }
    }

    private MemberMetadata? ReadMember(EntityHandle owner)
    {
        const string name = MemberMetadataCodec.AttributeName;
        try
        {
            if (ReadStructuralPayload(owner, name) is not { } payload) return null;
            if (owner.Kind == HandleKind.FieldDefinition)
                return MemberMetadataCodec.Decode(payload.Codec, payload.Content, MemberMetadataTarget.Field);
            if (owner.Kind != HandleKind.MethodDefinition)
                throw new BadImageFormatException("expected a MethodDef or FieldDef");

            var handle = (MethodDefinitionHandle)owner;
            var method = _md.GetMethodDefinition(handle);
            var physicalName = _md.GetString(method.Name);
            if (physicalName == ".cctor") throw new BadImageFormatException("no Kotlin member facts on a type initializer");
            var identity = PhysicalIdentity(handle);
            var arity = identity?.NullableFrame?.SourceArity ?? method.GetGenericParameters().Count;
            var target = physicalName == ".ctor" ? MemberMetadataTarget.Constructor : MemberMetadataTarget.Method;
            var facts = MemberMetadataCodec.Decode(payload.Codec, payload.Content, target, arity, PhysicalMemberFrame(handle),
                _md.GetGuid(_md.GetModuleDefinition().Mvid), MetadataTokens.GetToken(handle));
            if (facts.Callable != null)
            {
                identity = facts.Callable;
                arity = identity.NullableFrame?.SourceArity ?? arity;
            }
            if (facts.InvocationPlan is MemberInvocationPlan.Method { Addresses.Length: > 0 } plan)
                MemberInvocationCodec.ValidateAddressOperands(plan, NativeSignatureReader.Declaration(_md, handle).ParameterTypes);

            // Keep source association and logical result as the resolved facts of
            // this MethodDef; neither selects another CLR member or its binder.
            var origin = facts.Origin;
            if (origin is not null)
                origin = origin with { Name = origin.ResolveName(physicalName, identity), UseOwnName = false };
            var result = facts.SuspendResult?.Resolve(identity);
            // Only a reference claims the binder of the owning source identity.
            // Literal lowering facts may use a generated method's realized frame.
            if (facts.SuspendResult is MemberSuspendResult.SourceReturn)
                DeclarationIdentityCodec.CheckSignatureVariables(result, arity, SourceOwnerArity(method.GetDeclaringType()));
            if (facts.Bounds is { } bounds)
            {
                var ownerArity = SourceOwnerArity(method.GetDeclaringType());
                foreach (var row in bounds.Values)
                    foreach (var bound in row)
                        DeclarationIdentityCodec.CheckSignatureVariables(bound, arity, ownerArity);
            }
            var accessor = facts.Accessor;
            if (accessor is not null)
            {
                var native = NativePropertyAccessor(handle);
                accessor = accessor.Resolve(native?.Name, native?.Kind);
            }
            return facts with { Origin = origin, SuspendResult = result is null ? null : new MemberSuspendResult.Literal(result),
                Accessor = accessor };
        }
        catch (Exception ex) when (ex is BadImageFormatException or FormatException)
        {
            throw new InvalidDataException($"malformed [{name}] carrier: {ex.Message}", ex);
        }
    }

    internal MemberPhysicalFrame PhysicalMemberFrame(MethodDefinitionHandle handle)
    {
        var method = _md.GetMethodDefinition(handle);
        var signature = _md.GetBlobReader(method.Signature);
        if (signature.ReadSignatureHeader().IsGeneric) _ = signature.ReadCompressedInteger();
        return new(method.GetGenericParameters().Count, signature.ReadCompressedInteger(),
            _md.GetTypeDefinition(method.GetDeclaringType()).GetGenericParameters().Count,
            method.Attributes.HasFlag(MethodAttributes.Static));
    }

    internal DeclarationSlotRole SlotRole(EntityHandle owner) =>
        Slot(owner)?.Role ?? DeclarationSlotRole.Ordinary;

    internal void ValidateSlots()
    {
        ValidateCompilerCarriers();
        if (!DefinesTrustedCarrier(SlotMetadataCodec.AttributeName)) return;
        foreach (var handle in _md.CustomAttributes)
        {
            var row = _md.GetCustomAttribute(handle);
            if (!IsSlot(row.Parent)
                || !IsExactTrustedCarrier(row, SlotMetadataCodec.AttributeName)) continue;
            _ = Slot(row.Parent);
        }
    }

    internal IReadOnlyDictionary<int, SlotMetadata> ReadSlotTable()
    {
        ValidateSlots();
        return _slots.Where(pair => pair.Value is not null)
            .ToDictionary(pair => MetadataTokens.GetToken(pair.Key), pair => pair.Value!);
    }

    private SlotMetadata? ReadSlot(EntityHandle owner)
    {
        if (owner.Kind == HandleKind.FieldDefinition) return Member(owner)?.FieldSlot;
        const string name = SlotMetadataCodec.AttributeName;
        try
        {
            if (ReadStructuralPayload(owner, name) is not { } payload) return null;
            var sequence = owner.Kind == HandleKind.Parameter ? _md.GetParameter((ParameterHandle)owner).SequenceNumber : 0;
            return SlotMetadataCodec.Decode(payload.Codec, payload.Content, SlotMetadataCodec.Target(owner.Kind, sequence),
                owner.Kind == HandleKind.Parameter
                    ? occurrence => ResolveSlotSignature((ParameterHandle)owner, sequence, occurrence) : null);
        }
        catch (BadImageFormatException ex)
        {
            throw new InvalidDataException("malformed [KotlinSlotMetadata] carrier: " + ex.Message, ex);
        }
    }

    private (string Codec, byte[] Content)? ReadStructuralPayload(EntityHandle owner, string name)
    {
        var rows = _md.GetCustomAttributes(owner).Select(_md.GetCustomAttribute)
            .Where(row => IsExactTrustedCarrier(row, name)).Take(2).ToArray();
        if (rows.Length == 0) return null;
        if (rows.Length != 1) throw new InvalidDataException($"duplicate trusted [{name}] carriers");
        var payload = Decode(name, rows[0].Value);
        return (payload.StringValue!, payload.BytesValue!);
    }

    private TypeNode ResolveSlotSignature(ParameterHandle parameter, int sequence, SlotSourceOccurrence occurrence)
    {
        // Param rows have no declaring-method pointer. Index the ownership
        // lists once, only if a slot actually references a source signature.
        var handle = _slotParameterOwners.Value[MetadataTokens.GetRowNumber(parameter)];
        if (handle.IsNil) throw new FormatException("signature reference has no owning MethodDef");
        var method = _md.GetMethodDefinition(handle);
        if (_md.GetString(method.Name) is ".ctor" or ".cctor")
            throw new FormatException("constructor slot cannot reference a source method signature");
        if (Has(handle, "System.Runtime.CompilerServices.CompilerGeneratedAttribute", requireTrust: false))
            throw new FormatException("generated method slot cannot reference a source method signature");

        var physical = _md.GetBlobReader(method.Signature);
        if (physical.ReadSignatureHeader().IsGeneric) _ = physical.ReadCompressedInteger();
        var identity = DeclarationIdentity(handle);
        var type = occurrence.Resolve(identity, physical.ReadCompressedInteger(), sequence);
        DeclarationIdentityCodec.CheckSignatureVariables(type,
            identity!.NullableFrame?.SourceArity ?? method.GetGenericParameters().Count,
            SourceOwnerArity(method.GetDeclaringType()));
        return type;
    }

    private int SourceOwnerArity(TypeDefinitionHandle handle) => _sourceOwnerArities.GetOrAdd(handle, owner =>
        NullableFrameMetadata.TypeFrame(this, owner)?.SourceArity
        ?? _md.GetTypeDefinition(owner).GetGenericParameters().Count);

    private MethodDefinitionHandle[] IndexSlotParameterOwners()
    {
        var owners = new MethodDefinitionHandle[_md.GetTableRowCount(TableIndex.Param) + 1];
        foreach (var method in _md.MethodDefinitions)
            foreach (var parameter in _md.GetMethodDefinition(method).GetParameters())
                owners[MetadataTokens.GetRowNumber(parameter)] = method;
        return owners;
    }

    internal void ValidateDeclarationIdentities()
    {
        const string name = DeclarationIdentityCodec.AttributeName;
        ValidateCompilerCarriers();
        if (!DefinesTrustedCarrier(name)) return;
        foreach (var handle in _md.CustomAttributes)
        {
            var row = _md.GetCustomAttribute(handle);
            if (!IsExactTrustedCarrier(row, name)) continue;
            _ = PhysicalIdentity(row.Parent);
        }
    }

    internal IReadOnlyDictionary<int, DeclarationIdentityMetadata> ReadIdentityTable()
    {
        ValidateDeclarationIdentities();
        var identities = _identities.Where(pair => pair.Value is not null)
            .ToDictionary(pair => MetadataTokens.GetToken(pair.Key), pair => IsStandardLibrary && pair.Key.Kind == HandleKind.MethodDefinition
                ? SelectedCallable((MethodDefinitionHandle)pair.Key)! : pair.Value!);
        foreach (var (row, member) in ReadMemberTable())
            if (member.Callable != null) identities.Add(row, member.Callable);
        return identities;
    }

    private DeclarationIdentityMetadata? ReadIdentity(EntityHandle owner)
    {
        const string name = DeclarationIdentityCodec.AttributeName;
        var rows = _md.GetCustomAttributes(owner).Select(_md.GetCustomAttribute)
            .Where(row => IsExactTrustedCarrier(row, name)).Take(2).ToArray();
        if (rows.Length == 0) return null;
        if (rows.Length != 1) throw new InvalidDataException($"duplicate trusted [{name}] carriers");
        var attribute = rows[0];
        try
        {
            var payload = Decode(name, attribute.Value);
            if (owner.Kind is HandleKind.FieldDefinition or HandleKind.TypeDefinition)
            {
                var definition = DeclarationIdentityCodec.Decode(payload.StringValue!, payload.BytesValue!, 0, constructor: false);
                return definition == new DeclarationIdentityMetadata(definition.Id, PhysicalOnly: true) ? definition
                    : throw new InvalidDataException($"[{name}] on {owner.Kind} must carry only its physical identity");
            }
            var declaration = _md.GetMethodDefinition((MethodDefinitionHandle)owner);
            return DeclarationIdentityCodec.Decode(payload.StringValue!, payload.BytesValue!,
                declaration.GetGenericParameters().Count, _md.GetString(declaration.Name) == ".ctor");
        }
        catch (BadImageFormatException e)
        {
            throw new InvalidDataException($"malformed [{name}] carrier: {e.Message}", e);
        }
    }

    internal string? KotlinSourceMethodName(MethodDefinitionHandle method) => Member(method)?.Origin?.Name;

    internal int KotlinMemberFlags(MethodDefinitionHandle method) => (int)(Member(method)?.Flags ?? MemberFlags.None);

    internal TypeNode? KotlinSuspendResult(MethodDefinitionHandle method) =>
        (Member(method)?.SuspendResult as MemberSuspendResult.Literal)?.Type;

    // Assembly alias metadata intentionally permits multiple applications: one exact carrier per declaration.
    public IReadOnlyList<(string Codec, byte[] Content)> CarrierPayloads(EntityHandle owner, string name)
    {
        var result = new List<(string, byte[])>();
        foreach (var handle in _md.GetCustomAttributes(owner))
        {
            var attribute = _md.GetCustomAttribute(handle);
            if (!IsExactTrustedCarrier(attribute, name)) continue;
            var decoded = Decode(name, attribute.Value);
            if (decoded.StringValue is not { } version || decoded.BytesValue is not { } bytes)
                throw new InvalidDataException($"[{name}] requires (version, byte[]) arguments");
            result.Add((version, bytes));
        }
        return result;
    }

    // Copy only admitted carrier envelopes while the PE is open. The
    // executable payload is decoded at its existing consumption point.
    internal IReadOnlyDictionary<(int Token, string Name), Attr> ReadExecutableCarrierTable()
    {
        ValidateCompilerCarriers();
        var result = new Dictionary<(int, string), Attr>();
        if (!DefinesTrustedCarrier(CompilerCarrierCatalog.Body)) return result;
        foreach (var handle in _md.CustomAttributes)
        {
            var row = _md.GetCustomAttribute(handle);
            var name = CarrierConstructor(row.Constructor)?.Name;
            if (name == CompilerCarrierCatalog.Body)
            {
                try { result.Add((MetadataTokens.GetToken(row.Parent), name), Decode(name, row.Value)); }
                catch (BadImageFormatException ex)
                { throw new InvalidDataException($"malformed [{name}] carrier: {ex.Message}", ex); }
            }
        }
        return result;
    }

    internal (string Token, string Declaration, string Name)? ClassifierIdentity(TypeDefinitionHandle owner)
    {
        const string name = CompilerCarrierCatalog.ClassifierIdentity;
        if (!DefinesTrustedCarrier(name)) return null;
        var links = _md.GetCustomAttributes(owner).Select(_md.GetCustomAttribute)
            .Where(row => IsExactTrustedCarrier(row, name)).Take(2).ToArray();
        if (links is not [var link]) return null;
        try
        {
            var blob = _md.GetBlobReader(link.Value);
            if (blob.ReadUInt16() != 1 ||
                blob.ReadSerializedString() is not { } token ||
                blob.ReadSerializedString() is not { } declaration ||
                blob.ReadSerializedString() is not { } sourceName ||
                blob.ReadByte() != 0 || blob.ReadUInt16() != 0 || blob.RemainingBytes != 0)
                return null;
            return (token, declaration, sourceName);
        }
        catch (BadImageFormatException) { return null; }
    }

    public byte[]? Nullability(EntityHandle owner)
    {
        var attr = Find(owner, Nullable, requireTrust: false);
        return attr?.BytesValue ?? (attr?.ByteValue is byte b ? [b] : null);
    }

    private Attr Decode(string name, BlobHandle valueHandle)
    {
        var reader = _md.GetBlobReader(valueHandle);
        if (reader.ReadUInt16() != 1) throw new BadImageFormatException("custom attribute prolog");

        if (name == Nullable)
        {
            // The scalar form is exactly prolog + byte + named-count. The array
            // form is prolog + int32 length + bytes + named-count.
            if (reader.RemainingBytes == 3)
            {
                var b = reader.ReadByte();
                return new(name, ByteValue: b);
            }
            var count = reader.ReadInt32();
            if (count < 0 || count > reader.RemainingBytes - 2) throw new BadImageFormatException("Nullable byte array");
            return new(name, BytesValue: reader.ReadBytes(count));
        }
        if (name == NullableContext)
            return new(name, ByteValue: reader.ReadByte());
        if (name == "System.Reflection.AssemblyMetadataAttribute")
            return new(name, StringValue: reader.ReadSerializedString(), StringValue2: reader.ReadSerializedString());
        if (name == "kotlin.clr.ClrTypeAlias")
            return new(name, StringValue: reader.ReadSerializedString(), StringValue2: reader.ReadSerializedString());
        if (name == "System.Runtime.CompilerServices.ExtensionMarkerAttribute")
        {
            var marker = reader.ReadSerializedString()
                ?? throw new BadImageFormatException("ExtensionMarker string");
            if (reader.ReadUInt16() != 0 || reader.RemainingBytes != 0)
                throw new BadImageFormatException("ExtensionMarker named arguments");
            return new(name, StringValue: marker);
        }
        if (CompilerCarrierCatalog.Find(name) is { CodecSlot: >= 0 } carrier)
        {
            int? parameterIndex = carrier.CodecSlot == 1 ? reader.ReadInt32() : null;
            var version = reader.ReadSerializedString();
            var count = reader.ReadInt32();
            if (version is null || count < 0 || count > reader.RemainingBytes - 2)
                throw new BadImageFormatException("carrier");
            var bytes = reader.ReadBytes(count);
            if (reader.ReadUInt16() != 0 || reader.RemainingBytes != 0)
                throw new BadImageFormatException("carrier named arguments");
            return new(name, Int32Value: parameterIndex, StringValue: version, BytesValue: bytes);
        }
        return new(name);
    }

    private bool HasAssemblyMarker() =>
        HasAssemblyMetadata("DotKt.Compiler", "metadata-v1", type =>
            type.Kind == HandleKind.TypeReference &&
            _md.GetTypeReference((TypeReferenceHandle)type).ResolutionScope is { Kind: HandleKind.AssemblyReference } scope &&
            IsAssemblyMarkerScope(_md.GetAssemblyReference((AssemblyReferenceHandle)scope).GetAssemblyName()));

    // AssemblyMetadataAttribute may resolve through a reference facade or to
    // CoreLib. A same-named assembly with a different identity defines a different attribute.
    internal static bool IsAssemblyMarkerScope(AssemblyName assembly)
    {
        ReadOnlySpan<byte> token = assembly.GetPublicKeyToken();
        return assembly.Name switch
        {
            "System.Runtime" => token is [0xb0, 0x3f, 0x5f, 0x7f, 0x11, 0xd5, 0x0a, 0x3a],
            "System.Private.CoreLib" => token is [0x7c, 0xec, 0x85, 0xd7, 0xbe, 0xa7, 0x79, 0x8e],
            "netstandard" => token is [0xcc, 0x7b, 0x13, 0xff, 0xcd, 0x2d, 0xdd, 0x51],
            "mscorlib" => token is [0xb7, 0x7a, 0x5c, 0x56, 0x19, 0x34, 0xe0, 0x89],
            _ => false,
        };
    }

    internal bool HasStandardLibraryMarker(Func<EntityHandle, bool>? markerType = null) =>
        HasAssemblyMetadata("DotKt.LibraryKind", "stdlib", markerType);

    private bool HasAssemblyMetadata(string key, string value, Func<EntityHandle, bool>? markerType = null)
    {
        if (!_md.IsAssembly) return false;
        return All(_md.GetAssemblyDefinition().GetCustomAttributes(), "System.Reflection.AssemblyMetadataAttribute", markerType: markerType)
            .Any(a => a.StringValue == key && a.StringValue2 == value);
    }

    private IEnumerable<Attr> All(CustomAttributeHandleCollection handles, string expectedName, bool requireTrust = false,
        Func<EntityHandle, bool>? markerType = null)
    {
        foreach (var handle in handles)
        {
            var ca = _md.GetCustomAttribute(handle);
            if (AttributeTypeName(ca.Constructor) != expectedName) continue;
            if (markerType != null && !markerType(AttributeType(ca.Constructor))) continue;
            if (requireTrust && expectedName.StartsWith(DotKtNs, StringComparison.Ordinal) &&
                !IsExactTrustedCarrier(ca, expectedName)) continue;
            Attr? decoded = null;
            try { decoded = Decode(expectedName, ca.Value); }
            catch { /* malformed attributes never hide usable metadata siblings */ }
            if (decoded is not null) yield return decoded;
        }
    }

    private string? AttributeTypeName(EntityHandle constructor)
    {
        if (_attributeTypeNames.TryGetValue(constructor, out var name)) return name;
        name = constructor.Kind switch
        {
            HandleKind.MemberReference => ParentTypeName(_md.GetMemberReference((MemberReferenceHandle)constructor).Parent),
            HandleKind.MethodDefinition => DefinitionName(_md.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType()),
            _ => null,
        };
        if (name is not null) _attributeTypeNames.TryAdd(constructor, name);
        return name;
    }

    private bool IsExactTrustedCarrier(CustomAttribute attribute, string expectedName)
    {
        if (!DefinesTrustedCarrier(expectedName)) return false;
        return CarrierConstructor(attribute.Constructor)?.Name == expectedName;
    }

    private CompilerCarrier? CarrierConstructor(EntityHandle handle) =>
        _trusted.Value.ByDefinition.Count != 0 ? _carrierConstructors.GetOrAdd(handle, ResolveCarrierConstructor) : null;

    private CompilerCarrier? ResolveCarrierConstructor(EntityHandle handle)
    {
        if (handle.Kind == HandleKind.MethodDefinition)
        {
            var method = _md.GetMethodDefinition((MethodDefinitionHandle)handle);
            if (!_trusted.Value.ByDefinition.TryGetValue(method.GetDeclaringType(), out var carrier)) return null;
            return IsConstructor(method, carrier) ? carrier :
                throw new InvalidDataException($"malformed [{carrier.Name}] constructor");
        }
        if (handle.Kind != HandleKind.MemberReference) return null;
        var reference = _md.GetMemberReference((MemberReferenceHandle)handle);
        var owner = LocalCarrierType(reference.Parent);
        if (!_trusted.Value.ByDefinition.TryGetValue(owner, out var descriptor)) return null;
        if (!_md.StringComparer.Equals(reference.Name, ".ctor") || !MatchesSignature(reference.Signature, descriptor) ||
            _md.GetTypeDefinition(owner).GetMethods().Where(method => IsConstructor(_md.GetMethodDefinition(method), descriptor))
                .Take(2).Count() != 1)
            throw new InvalidDataException($"malformed [{descriptor.Name}] constructor reference: expected one exact local .ctor");
        return descriptor;
    }

    private TypeDefinitionHandle LocalCarrierType(EntityHandle handle)
    {
        if (handle.Kind == HandleKind.TypeDefinition) return (TypeDefinitionHandle)handle;
        if (handle.Kind != HandleKind.TypeReference) return default;
        var reference = _md.GetTypeReference((TypeReferenceHandle)handle);
        if (reference.ResolutionScope.Kind != HandleKind.ModuleDefinition ||
            !_md.StringComparer.Equals(reference.Namespace, DotKtNs[..^1]) ||
            !_trusted.Value.ByName.TryGetValue(FullName(reference.Namespace, reference.Name), out var local))
            return default;
        if (MetadataTokens.GetRowNumber(reference.ResolutionScope) != 1)
            throw new InvalidDataException($"malformed [{DefinitionName(local)}] constructor reference: missing local ModuleDef");
        return local;
    }

    private bool IsConstructor(MethodDefinition method, CompilerCarrier descriptor) =>
        _md.StringComparer.Equals(method.Name, ".ctor") && (method.Attributes & MethodAttributes.Static) == 0 &&
        MatchesSignature(method.Signature, descriptor);

    private bool MatchesSignature(BlobHandle handle, CompilerCarrier descriptor)
    {
        var signature = _md.GetBlobReader(handle);
        if (signature.ReadSignatureHeader().RawValue != 0x20 ||
            signature.ReadCompressedInteger() != descriptor.Arguments.Length ||
            signature.ReadSignatureTypeCode() != SignatureTypeCode.Void) return false;
        foreach (var argument in descriptor.Arguments)
        {
            var matches = argument switch
            {
                CarrierArgument.String => signature.ReadSignatureTypeCode() == SignatureTypeCode.String,
                CarrierArgument.Bytes => signature.ReadSignatureTypeCode() == SignatureTypeCode.SZArray &&
                                         signature.ReadSignatureTypeCode() == SignatureTypeCode.Byte,
                CarrierArgument.Boolean => signature.ReadSignatureTypeCode() == SignatureTypeCode.Boolean,
                CarrierArgument.Int32 => signature.ReadSignatureTypeCode() == SignatureTypeCode.Int32,
                CarrierArgument.Type => signature.ReadByte() == 0x12 &&
                                        IsFrameworkType(signature.ReadTypeHandle(), "Type"),
                _ => false,
            };
            if (!matches) return false;
        }
        return signature.RemainingBytes == 0;
    }

    private bool HasFrameworkCompilerGenerated(EntityHandle owner)
    {
        foreach (var handle in _md.GetCustomAttributes(owner))
        {
            var row = _md.GetCustomAttribute(handle);
            if (row.Constructor.Kind != HandleKind.MemberReference) continue;
            var ctor = _md.GetMemberReference((MemberReferenceHandle)row.Constructor);
            if (!IsFrameworkType(ctor.Parent, "CompilerGeneratedAttribute", "System.Runtime.CompilerServices") ||
                !_md.StringComparer.Equals(ctor.Name, ".ctor")) continue;
            if (_md.GetBlobContent(ctor.Signature).AsSpan() is [0x20, 0, 1] &&
                _md.GetBlobContent(row.Value).AsSpan() is [1, 0, 0, 0]) return true;
        }
        return false;
    }

    private bool IsFrameworkType(EntityHandle handle, string name, string ns = "System")
    {
        if (handle.Kind != HandleKind.TypeReference) return false;
        var reference = _md.GetTypeReference((TypeReferenceHandle)handle);
        return _md.StringComparer.Equals(reference.Namespace, ns) && _md.StringComparer.Equals(reference.Name, name) &&
            reference.ResolutionScope is { Kind: HandleKind.AssemblyReference } scope &&
            IsAssemblyMarkerScope(_md.GetAssemblyReference((AssemblyReferenceHandle)scope).GetAssemblyName());
    }

    private EntityHandle AttributeType(EntityHandle constructor)
    {
        if (constructor.Kind == HandleKind.MethodDefinition)
            return _md.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType();
        if (constructor.Kind != HandleKind.MemberReference) return default;
        return _md.GetMemberReference((MemberReferenceHandle)constructor).Parent;
    }

    private string? ParentTypeName(EntityHandle parent) => parent.Kind switch
    {
        HandleKind.TypeReference => ReferenceName((TypeReferenceHandle)parent),
        HandleKind.TypeDefinition => DefinitionName((TypeDefinitionHandle)parent),
        _ => null,
    };

    private string ReferenceName(TypeReferenceHandle handle)
    {
        var type = _md.GetTypeReference(handle);
        return FullName(type.Namespace, type.Name);
    }

    private string DefinitionName(TypeDefinitionHandle handle)
    {
        var type = _md.GetTypeDefinition(handle);
        return FullName(type.Namespace, type.Name);
    }

    private string FullName(StringHandle ns, StringHandle name)
    {
        var n = _md.GetString(name);
        var p = ns.IsNil ? "" : _md.GetString(ns);
        return string.IsNullOrEmpty(p) ? n : p + "." + n;
    }

    internal sealed record Attr(
        string Name,
        byte? ByteValue = null,
        int? Int32Value = null,
        string? StringValue = null,
        string? StringValue2 = null,
        byte[]? BytesValue = null);
}
