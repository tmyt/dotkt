using System.Collections.Concurrent;
using System.Reflection.Metadata;
using System.Reflection;
using System.Runtime.CompilerServices;
using DotKt.Bir;
using DotKt.Klib.Metadata;

internal sealed partial class AssemblyScanner
{
    private void ApplyNativeKotlinTypeAnnotations(TypeDefinitionHandle handle, NameTable names, Class target)
    {
        if (NativeAnnotationClassifier(handle) is not { } owner) return;
        var site = _sourceMetadata.ClassDeclarationSite(owner);
        if (site is { NativeOrder: null }) return;
        var native = ReadNativeAnnotationRows(handle, site);
        if (site == null)
            target.ClassAnnotation.Add(native.Select(annotation => KotlinSourceMetadata.ReadAnnotation(annotation, names)));
        else
            KotlinSourceMetadata.Add(target.ClassAnnotation,
                site with { Annotations = KotlinSourceMetadata.RestoreNativeOrder(site, native.ToArray()) }, names);
    }

    private Dictionary<string, MethodDefinitionHandle>? _nativeAnnotationMethods;
    private ILookup<(string Package, string Path), TypeDefinitionHandle>? _nativeAnnotationTypes;
    private readonly ConcurrentDictionary<TypeDefinitionHandle, NativeAnnotationValues.EnumDefinition?> _nativeAnnotationEnums = new();
    private static readonly ConditionalWeakTable<MetadataReader, ILookup<string, TypeDefinitionHandle>> AnnotationTypeDefinitions = new();
    private ILookup<string, TypeDefinitionHandle> ExactTypeDefinitions => TypesByExactName(_md);
    private static ILookup<string, TypeDefinitionHandle> TypesByExactName(MetadataReader reader) =>
        AnnotationTypeDefinitions.GetValue(reader, md => md.TypeDefinitions.ToLookup(
            handle => ExactMetadataTypeName(md, handle), StringComparer.Ordinal));

    private void ReadNativeFieldPropertyAnnotations(Property target, TypeDefinitionHandle owner, FieldDefinitionHandle field,
        NameTable names, bool facade = false)
    {
        if (!_sourceMetadata.HasNativeBackingFields) return;
        SourceClassifier key;
        var name = _md.GetString(_md.GetFieldDefinition(field).Name);
        if (facade)
            key = new(_md.GetString(_md.GetTypeDefinition(owner).Namespace), [], name);
        else if (NativeAnnotationClassifier(owner) is { } classifier)
            key = new(classifier.PackageName, classifier.OwnerPath.Append(classifier.Name).ToArray(), name);
        else return;
        if (_sourceMetadata.NativeBackingFieldSite(key) is not { } site) return;
        var annotations = KotlinSourceMetadata.RestoreNativeOrder(site, ReadNativeAnnotationRows(field, site).ToArray());
        target.PropertyBackingFieldAnnotation.Add(annotations.Select(annotation => KotlinSourceMetadata.ReadAnnotation(annotation, names)));
    }

    private SourceAnnotation[] NativeKotlinSiteAnnotations(SourceDeclarationAnnotations record, SourceAnnotationSite site, bool property)
    {
        if (record.Classifier is { } classifier)
        {
            var types = _nativeAnnotationTypes ??= _md.TypeDefinitions
                .Select(handle => (handle, classifier: NativeAnnotationClassifier(handle)))
                .Where(item => item.classifier != null)
                .ToLookup(item => NativeAnnotationValues.OwnerKey(item.classifier!), item => item.handle);
            var handle = types[NativeAnnotationValues.OwnerKey(classifier)].Single();
            var type = _md.GetTypeDefinition(handle);
            EntityHandle owner = site.Site switch
            {
                "typeParameter" => NativeTypeParameter(handle, site.Index!.Value),
                "enumEntry" when site.Name is { } name => type.GetFields().Single(handle =>
                {
                    var field = _md.GetFieldDefinition(handle);
                    return (field.Attributes & FieldAttributes.Literal) != 0 && _md.StringComparer.Equals(field.Name, name);
                }),
                _ => throw new InvalidDataException("no CLR row for this Kotlin type annotation site"),
            };
            return ReadNativeAnnotationRows(owner, site).ToArray();
        }
        return NativeKotlinCallableAnnotations(record.DeclarationId!, site, property);
    }

    private EntityHandle NativeTypeParameter(TypeDefinitionHandle owner, int ordinal)
    {
        var parameters = _md.GetTypeDefinition(owner).GetGenericParameters();
        var captured = _attrs.TypeFacts(owner)?.InnerCaptured ?? 0;
        var frame = NullableFrameMetadata.TypeFrame(_attrs, owner);
        if (NativeAnnotationValues.ClassTypeParameter(ordinal, parameters.Count, captured, frame) is not { } slot)
            throw new InvalidDataException("no CLR GenericParam row for Kotlin annotation site");
        return parameters.Single(parameter => _md.GetGenericParameter(parameter).Index == slot.Physical);
    }

    private SourceAnnotation[] NativeKotlinCallableAnnotations(string id, SourceAnnotationSite site, bool property)
    {
        var methods = _nativeAnnotationMethods ??= IndexNativeAnnotationMethods();
        if (!methods.TryGetValue(id, out var method) || method.IsNil)
            throw new InvalidDataException($"no unambiguous CLR MethodDef for annotation site '{id}'");
        EntityHandle owner = method;
        if (property && site.Site is "field" or "delegate")
        {
            if (site.NativeField is { } storage)
            {
                var definition = _md.GetTypeDefinition(_md.GetMethodDefinition(method).GetDeclaringType());
                owner = definition.GetFields().Single(field => _md.StringComparer.Equals(_md.GetFieldDefinition(field).Name, storage));
            }
            else owner = CSharp14PropertyStorageField(method);
        }
        else if (property && site.Site is "declaration" or "setter" or "setterParameter")
        {
            var definition = _md.GetTypeDefinition(_md.GetMethodDefinition(method).GetDeclaringType());
            var rows = definition.GetProperties().Where(row => _md.GetPropertyDefinition(row).GetAccessors().Getter == method)
                .Take(2).ToArray();
            if (rows.Length != 1) throw new InvalidDataException($"no unambiguous CLR Property row for annotation site '{id}'");
            owner = site.Site == "declaration" ? rows[0] : _md.GetPropertyDefinition(rows[0]).GetAccessors().Setter;
        }
        if (site.Site == "typeParameter")
            owner = SourceMethodParameters(method).Single(handle => _md.GetGenericParameter(handle).Index == site.Index);
        else if (site.Site is "valueParameter" or "contextParameter" or "receiver" or "setterParameter")
        {
            var parameterMethod = (MethodDefinitionHandle)owner;
            var definition = _md.GetMethodDefinition(parameterMethod);
            var parameters = SemanticPhysicalParameters(parameterMethod, definition).AsEnumerable();
            if (_md.StringComparer.Equals(definition.Name, ".ctor") &&
                _attrs.TypeFacts(definition.GetDeclaringType())?.InnerCaptured != null)
                parameters = parameters.Skip(1);
            if (site.Site == "setterParameter")
                owner = parameters.Last().Handle;
            else
                owner = parameters.Where(parameter => site.Site switch {
                    "receiver" => _attrs.SlotRole(parameter.Handle) == DeclarationSlotRole.ExtensionReceiver,
                    "contextParameter" => _attrs.SlotRole(parameter.Handle) == DeclarationSlotRole.ContextParameter,
                    _ => _attrs.SlotRole(parameter.Handle) == DeclarationSlotRole.Ordinary,
                }).ElementAt(site.Index ?? 0).Handle;
        }
        if (owner.IsNil) throw new InvalidDataException($"missing CLR owner for annotation site '{id}'");
        return ReadNativeAnnotationRows(owner, site).ToArray();
    }

    private Dictionary<string, MethodDefinitionHandle> IndexNativeAnnotationMethods()
    {
        var wanted = _sourceMetadata.NativeCallableIds.ToHashSet(StringComparer.Ordinal);
        var result = new Dictionary<string, MethodDefinitionHandle>(StringComparer.Ordinal);
        foreach (var method in _md.MethodDefinitions)
        {
            var identity = KotlinDeclarationIdentityCarrier(method);
            if (identity == null || !wanted.Contains(identity.Id)) continue;
            if (!result.TryAdd(identity.Id, method)) result[identity.Id] = default;
        }
        return result;
    }

    private IEnumerable<SourceAnnotation> ReadNativeAnnotationRows(EntityHandle owner, SourceAnnotationSite? site = null)
    {
        var attributes = _md.GetCustomAttributes(owner);
        foreach (var application in attributes)
        {
            var attribute = _md.GetCustomAttribute(application);
            // Its constructor handle, not the attribute's name, identifies the
            // same-module Kotlin annotation declaration and its parameter rows.
            if (attribute.Constructor.Kind != HandleKind.MethodDefinition) continue;
            var ctor = _md.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor);
            var definition = ctor.GetDeclaringType();
            var annotationType = _md.GetTypeDefinition(definition);
            if (NativeAnnotationClassifier(definition) is not { } classifier ||
                annotationType.GetGenericParameters().Count != 0 ||
                !NativeAnnotationValues.HasCustomAttributeRow(owner.Kind, ExactMetadataTypeName(definition)) ||
                !IsSystemType(annotationType.BaseType, "System", "Attribute") ||
                !_md.StringComparer.Equals(ctor.Name, ".ctor") ||
                annotationType.GetMethods().Count(method =>
                    _md.StringComparer.Equals(_md.GetMethodDefinition(method).Name, ".ctor")) != 1) continue;
            if (NativeAnnotationSlots(_md, ctor.Signature) is { } slots &&
                ReadNativeAnnotation(attribute, _md, ctor,
                    classifier with { DeclaringAssembly = SignatureDecoderSeeds.ClassifierAssembly(_md) }, slots) is { } annotation)
                yield return annotation;
        }

        if (site?.NativeExternal is not { } selected) yield break;
        foreach (var row in selected)
        {
            var pseudo = NativePseudoAnnotation.Of(owner.Kind, row.Type);
            yield return pseudo.Storage == NativePseudoAnnotation.Kind.CustomAttribute
                ? ReadExternalAnnotation(attributes, row)
                : ReadPseudoAnnotation(owner, row, pseudo);
        }
    }

    private SourceClassifier? NativeAnnotationClassifier(TypeDefinitionHandle handle) => NativeAnnotationClassifier(_md, _attrs, handle);

    private static SourceClassifier? NativeAnnotationClassifier(MetadataReader reader, MetadataAttributes attrs,
        TypeDefinitionHandle handle, bool followStaticOwner = false)
    {
        var definition = reader.GetTypeDefinition(handle);
        if (attrs.TypeFacts(handle) is not { Role: KotlinTypeRole.Authored, Companion: null, Statics: null } facts ||
            attrs.HasCompanionInstanceLink(handle)) return null;
        // Use the actual DeclaringType row, not the display names after the
        // consumer has applied arity disambiguation.
        var name = reader.GetString(definition.Name);
        var arity = definition.GetGenericParameters().Count -
            (facts.InnerCaptured ?? 0);
        if (arity != 0)
        {
            var suffix = FormattableString.Invariant($"`{arity}");
            if (!name.EndsWith(suffix, StringComparison.Ordinal)) return null;
            name = name[..^suffix.Length];
        }
        var parent = definition.GetDeclaringType();
        if (parent.IsNil) return new(reader.GetString(definition.Namespace), [], name);
        if (followStaticOwner && SignatureDecoderSeeds.StaticTypeSourceOwner(reader, parent) is { IsNil: false } semantic)
            parent = semantic;
        return NativeAnnotationClassifier(reader, attrs, parent, followStaticOwner) is { } enclosing
            ? new(enclosing.PackageName, enclosing.OwnerPath.Append(enclosing.Name).ToArray(), name)
            : null;
    }

    private NativeAnnotationValues.Slot[]? NativeAnnotationSlots(MetadataReader reader, BlobHandle signatureHandle,
        bool external = false, bool ignoreValueModifiers = false)
    {
        var signature = reader.GetBlobReader(signatureHandle);
        var header = signature.ReadSignatureHeader();
        var count = signature.ReadCompressedInteger();
        if (!header.IsInstance || header.IsGeneric || header.CallingConvention != SignatureCallingConvention.Default ||
            signature.ReadSignatureTypeCode() != SignatureTypeCode.Void || count < 0 || count > signature.RemainingBytes) return null;
        var result = new NativeAnnotationValues.Slot[count];
        for (var index = 0; index < count; index++)
        {
            result[index] = NativeAnnotationValues.ReadSlot(ref signature,
                external ? type => ExternalAnnotationEnum(reader, type) : NativeAnnotationEnum,
                type => IsAnnotationTypeToken(reader, type), ignoreValueModifiers);
            if (!result[index].Supported) return null;
        }
        return signature.RemainingBytes == 0 ? result : null;
    }

    private SourceAnnotation? ReadNativeAnnotation(CustomAttribute attribute, MetadataReader declaringReader,
        MethodDefinition constructor, SourceClassifier classifier, NativeAnnotationValues.Slot[] slots,
        ResolvedTypeDefinition? namedOwner = null)
    {
        var parameterNames = new string[slots.Length];
        foreach (var row in constructor.GetParameters())
        {
            var parameter = declaringReader.GetParameter(row);
            if (parameter.SequenceNumber <= 0 || parameter.SequenceNumber > slots.Length) continue;
            parameterNames[parameter.SequenceNumber - 1] = declaringReader.GetString(parameter.Name);
        }
        var blob = _md.GetBlobReader(attribute.Value);
        if (blob.ReadUInt16() != 1) throw new BadImageFormatException("Invalid CLR custom-attribute prolog");
        var arguments = new SourceAnnotationArgument[slots.Length];
        for (var i = 0; i < slots.Length; i++)
        {
            if (string.IsNullOrEmpty(parameterNames[i]) ||
                NativeAnnotationValues.Read(slots[i], ref blob, NativeAnnotationTypeToken) is not { } value) return null;
            arguments[i] = new(parameterNames[i], value);
        }
        var count = blob.ReadUInt16();
        if (namedOwner == null && count != 0) return null;
        if (count != 0) Array.Resize(ref arguments, slots.Length + count);
        for (var i = 0; i < count; i++)
        {
            if (NativeAnnotationValues.ReadNamed(ref blob, NativeAnnotationTypeToken,
                (field, name, enumName, vector) => NamedAnnotationEnum(namedOwner!, field, name, enumName, vector)) is not { } argument)
                return null;
            arguments[slots.Length + i] = argument;
        }
        return blob.RemainingBytes == 0 ? new(classifier, arguments) : null;
    }

    private bool IsAnnotationTypeToken(MetadataReader reader, EntityHandle type)
    {
        if (type.Kind == HandleKind.TypeDefinition)
        {
            var definition = reader.GetTypeDefinition((TypeDefinitionHandle)type);
            return reader.IsAssembly && NativeAnnotationValues.IsPrimitiveAssembly(reader.GetString(reader.GetAssemblyDefinition().Name)) &&
                definition.GetDeclaringType().IsNil && reader.StringComparer.Equals(definition.Namespace, "System") &&
                reader.StringComparer.Equals(definition.Name, "Type");
        }
        if (type.Kind != HandleKind.TypeReference) return false;
        var reference = reader.GetTypeReference((TypeReferenceHandle)type);
        if (!reader.StringComparer.Equals(reference.Namespace, "System") || !reader.StringComparer.Equals(reference.Name, "Type") ||
            reference.ResolutionScope is not { Kind: HandleKind.AssemblyReference } scope) return false;
        return NativeAnnotationValues.IsPrimitiveAssembly(reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)scope).Name)) ||
            _publicTypeCatalog.TryResolveDefinition(reader, type, out var resolved, exactAssemblyIdentity: true) &&
            IsAnnotationTypeToken(resolved.Reader, resolved.Handle);
    }

    private SourceAnnotationValue.ClassValue? NativeAnnotationTypeToken(string value)
    {
        if (!TypeName.TryParse(value, out var type)) return null;
        var dimensions = 0;
        var assembly = type.AssemblyName;
        while (type.IsSZArray)
        {
            dimensions++;
            type = type.GetElementType();
        }
        if (!type.IsSimple) return null;
        SourceClassifier? classifier = null;
        string? authority;
        if (assembly == null || _md.IsAssembly &&
            MatchesLocalTypeTokenAssembly(assembly, _md.GetAssemblyDefinition().GetAssemblyName()))
        {
            authority = SignatureDecoderSeeds.ClassifierAssembly(_md);
            if (LocalAnnotationType(_md, type) is { IsNil: false } local)
                classifier = NativeAnnotationClassifier(local) ?? LinkedNativeAnnotationClassifier(_md, _attrs, local);
        }
        else
        {
            // The serialized Type identifies its defining assembly even when
            // that assembly is not the module containing the CustomAttribute.
            authority = assembly.Name;
            if (_publicTypeCatalog.ResolveScopedDefinition(assembly.Name, type.FullName) is { } external &&
                MatchesSelectedTypeTokenAssembly(assembly, external.Reader.GetAssemblyDefinition().GetAssemblyName()))
            {
                authority = SignatureDecoderSeeds.ClassifierAssembly(external.Reader);
                classifier = LinkedNativeAnnotationClassifier(external.Reader,
                    SignatureDecoderSeeds.Attributes(external.Reader), external.Handle);
            }
            if (classifier == null) return (NativeAnnotationValues.IsPrimitiveAssembly(assembly.Name)
                ? NativeAnnotationValues.PrimitiveClassToken(type.FullName, dimensions) : null)
                ?? NativeAnnotationValues.NominalClassToken(type, dimensions, authority);
        }
        return classifier != null && NativeAnnotationValues.IsSimpleMetadataPath(classifier)
            ? new(false, classifier with { DeclaringAssembly = authority }, dimensions) : null;
    }

    private static TypeDefinitionHandle LocalAnnotationType(MetadataReader reader, TypeName type) =>
        type.IsSimple && (type.AssemblyName == null || reader.IsAssembly &&
            MatchesLocalTypeTokenAssembly(type.AssemblyName, reader.GetAssemblyDefinition().GetAssemblyName())) &&
        TypesByExactName(reader)[type.FullName].Take(2).ToArray() is [var local] ? local : default;

    private static SourceClassifier? LinkedNativeAnnotationClassifier(MetadataReader reader, MetadataAttributes attrs, TypeDefinitionHandle physical)
    {
        if (attrs.TypeFacts(physical)?.Role != KotlinTypeRole.Implementation ||
            attrs.ClassifierIdentity(physical) is not { } link ||
            !TypeName.TryParse(link.Token, out var token) || LocalAnnotationType(reader, token) != physical ||
            !TypeName.TryParse(link.Declaration, out var declaration) ||
            LocalAnnotationType(reader, declaration) is not { IsNil: false } source ||
            NativeAnnotationClassifier(reader, attrs, source, followStaticOwner: true) is not { } path)
            return null;
        return NativeAnnotationValues.QualifiedClassifierName(path) == link.Name ? path : null;
    }

    private static bool MatchesLocalTypeTokenAssembly(AssemblyNameInfo token, AssemblyName owner)
    {
        // PersistedAssemblyBuilder can put only name and version on a local
        // array Type token. The AssemblyDef display name spells out the
        // neutral culture and null token; those are not different identities.
        if (!StringComparer.OrdinalIgnoreCase.Equals(token.Name, owner.Name) ||
            token.Version != null && token.Version != owner.Version ||
            !StringComparer.OrdinalIgnoreCase.Equals(token.CultureName ?? "", owner.CultureName ?? ""))
            return false;
        var expectedKey = (token.Flags & AssemblyNameFlags.PublicKey) != 0
            ? owner.GetPublicKey() : owner.GetPublicKeyToken();
        return token.PublicKeyOrToken.AsSpan().SequenceEqual(expectedKey.AsSpan());
    }

    private static bool MatchesSelectedTypeTokenAssembly(AssemblyNameInfo token, AssemblyName selected)
    {
        // The compile reference set can select another AssemblyVersion of
        // the same assembly. It cannot select another signing identity.
        var requested = new AssemblyName(token.FullName) { Version = selected.Version };
        return StringComparer.OrdinalIgnoreCase.Equals(requested.FullName, selected.FullName);
    }

    private NativeAnnotationValues.EnumDefinition? NativeAnnotationEnum(EntityHandle type)
    {
        return type.Kind == HandleKind.TypeDefinition
            ? _nativeAnnotationEnums.GetOrAdd((TypeDefinitionHandle)type, ReadNativeAnnotationEnum) : null;
    }

    private NativeAnnotationValues.EnumDefinition? ReadNativeAnnotationEnum(TypeDefinitionHandle handle)
    {
        if (NativeAnnotationClassifier(handle) is { } classifier &&
            IsSystemType(_md.GetTypeDefinition(handle).BaseType, "System", "Enum") &&
            _attrs.ReadBasicEnum(handle) is { } @enum)
            return new(classifier with { DeclaringAssembly = SignatureDecoderSeeds.ClassifierAssembly(_md) },
                NativeAnnotationValues.EnumStorage(@enum.Underlying),
                @enum.Entries.ToDictionary(entry => entry.PhysicalValue, entry => entry.Name, StringComparer.Ordinal));
        return null;
    }
}
