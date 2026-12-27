using System.Collections.Concurrent;
using System.Reflection.Metadata;
using DotKt.Klib.Metadata;
using Value = DotKt.Klib.Metadata.Annotation.Types.Argument.Types.Value;

internal sealed partial class AssemblyScanner
{
    private const string TargetAnnotation = "kotlin.annotation.Target";
    private const string TargetEnum = "kotlin.annotation.AnnotationTarget";

    private const string OptInAnnotation = "kotlin.RequiresOptIn";
    private const string RestrictsSuspensionAnnotation = "kotlin.coroutines.RestrictsSuspension";
    private static readonly string[] MarkerMetaAnnotations = [TargetAnnotation, OptInAnnotation];

    // FIR-backed classes already carry source annotations. Only the CLR
    // projection needs to import this selected application from the PE.
    private Annotation? RestrictsSuspension(TypeDefinitionHandle owner, NameTable names)
    {
        foreach (var type in _attrs.AttributeTypes(owner, RestrictsSuspensionAnnotation))
            if (_publicTypeCatalog.TryResolveDefinition(_md, type, out var definition, _definitionPath, exactAssemblyIdentity: true)
                && SignatureDecoderSeeds.Attributes(definition.Reader).HasStandardLibraryMarker(marker =>
                    _publicTypeCatalog.IsCoreType(definition.Reader, marker, "System.Reflection.AssemblyMetadataAttribute")))
                return new Annotation { Id = names.Class(RestrictsSuspensionAnnotation, MetadataAttributes.StdlibClassifierAssembly) };
        return null;
    }

    private IEnumerable<Annotation> KotlinMarkerAnnotations(TypeDefinitionHandle owner, NameTable names)
    {
        foreach (var annotation in MarkerMetaAnnotations)
        foreach (var (type, ctor, value) in _attrs.Applications(owner, annotation))
        {
            if (!_publicTypeCatalog.TryResolveDefinition(_md, type, out var definition, _definitionPath, exactAssemblyIdentity: true))
                continue;
            var optIn = annotation == OptInAnnotation;
            var enumHandle = EnumParameter(_md, ctor, optIn);
            if (enumHandle.IsNil || !_publicTypeCatalog.TryResolveDefinition(_md, enumHandle, out var enumeration,
                    _definitionPath, exactAssemblyIdentity: true)
                || definition.DefinitionPath != enumeration.DefinitionPath) continue;
            var entries = _publicTypeCatalog.KotlinMetaEnumEntries(definition, enumeration, optIn);
            if (entries is null) continue;
            var authority = SignatureDecoderSeeds.ClassifierAssembly(definition.Reader);
            var blob = _md.GetBlobReader(value);
            if (blob.ReadUInt16() != 1) throw new BadImageFormatException($"Invalid {annotation} prolog");
            if (optIn)
            {
                var message = blob.ReadSerializedString();
                // CLR can supply null or an unnamed enum value. Neither is
                // a Kotlin annotation argument; other declarations remain importable.
                if (!entries.TryGetValue(blob.ReadInt32(), out var level) || message is null) continue;
                EnsureEnd(blob, annotation);
                yield return new Annotation { Id = names.Class(annotation, authority), Argument = {
                    new Annotation.Types.Argument { NameId = names.String("message"), Value = new Value {
                        Type = Value.Types.Type.String, StringValue = names.String(message) } },
                    new Annotation.Types.Argument { NameId = names.String("level"), Value = new Value {
                        Type = Value.Types.Type.Enum, ClassId = names.Class("kotlin", ["RequiresOptIn", "Level"], authority),
                        EnumValueId = names.String(level) } } } };
                continue;
            }
            var count = blob.ReadInt32();
            if (count < 0 || count > (blob.RemainingBytes - 2) / sizeof(int))
                throw new BadImageFormatException("Invalid Kotlin @Target array");
            var array = new Value { Type = Value.Types.Type.Array };
            for (var index = 0; index < count; ++index)
                array.ArrayElement.Add(new Value { Type = Value.Types.Type.Enum, ClassId = names.Class(TargetEnum, authority),
                    EnumValueId = names.String(entries[blob.ReadInt32()]) });
            EnsureEnd(blob, annotation);
            yield return new Annotation { Id = names.Class(TargetAnnotation, authority), Argument = {
                new Annotation.Types.Argument { NameId = names.String("allowedTargets"), Value = array } } };
        }
    }

    private static void EnsureEnd(BlobReader blob, string annotation)
    {
        if (blob.ReadUInt16() != 0 || blob.RemainingBytes != 0)
            throw new BadImageFormatException($"Unexpected {annotation} arguments");
    }

    // The blob has no parameter tags. Verify .ctor(enum[]) or .ctor(string, enum)
    // and resolve the actual enum in the same stdlib as the applied attribute.
    private static EntityHandle EnumParameter(MetadataReader reader, EntityHandle constructor, bool optIn)
    {
        var (name, signature) = constructor.Kind switch {
            HandleKind.MethodDefinition => (reader.GetMethodDefinition((MethodDefinitionHandle)constructor).Name,
                reader.GetMethodDefinition((MethodDefinitionHandle)constructor).Signature),
            HandleKind.MemberReference => (reader.GetMemberReference((MemberReferenceHandle)constructor).Name,
                reader.GetMemberReference((MemberReferenceHandle)constructor).Signature),
            _ => default,
        };
        if (!reader.StringComparer.Equals(name, ".ctor")) return default;
        var blob = reader.GetBlobReader(signature);
        var header = blob.ReadSignatureHeader();
        if (!header.IsInstance || header.IsGeneric || header.CallingConvention != SignatureCallingConvention.Default
            || blob.ReadCompressedInteger() != (optIn ? 2 : 1) || blob.ReadSignatureTypeCode() != SignatureTypeCode.Void
            || blob.ReadSignatureTypeCode() != (optIn ? SignatureTypeCode.String : SignatureTypeCode.SZArray)
            || blob.ReadByte() != (byte)SignatureTypeKind.ValueType) return default;
        var element = blob.ReadTypeHandle();
        return blob.RemainingBytes == 0 ? element : default;
    }
}

internal sealed partial class PublicTypeCatalog
{
    // One cache for the entire resolved reference universe, shared by package
    // workers and input assemblies. Cache enum definitions, not applications.
    private readonly ConcurrentDictionary<(MetadataReader, TypeDefinitionHandle, TypeDefinitionHandle),
        Lazy<Dictionary<int, string>?>> _kotlinMetaEnums = new();

    internal Dictionary<int, string>? KotlinMetaEnumEntries(ResolvedTypeDefinition target, ResolvedTypeDefinition enumeration, bool optIn)
        => _kotlinMetaEnums.GetOrAdd((target.Reader, target.Handle, enumeration.Handle),
            _ => new(() => ReadMetaEntries(target, enumeration, optIn))).Value;

    private Dictionary<int, string>? ReadMetaEntries(ResolvedTypeDefinition target, ResolvedTypeDefinition enumeration, bool optIn)
    {
        var reader = target.Reader;
        var definition = reader.GetTypeDefinition(enumeration.Handle);
        if (optIn
            ? definition.GetDeclaringType() != target.Handle || !reader.StringComparer.Equals(definition.Name, "Level")
            : !reader.StringComparer.Equals(definition.Namespace, "kotlin.annotation")
            || !reader.StringComparer.Equals(definition.Name, "AnnotationTarget") || !definition.GetDeclaringType().IsNil)
            return null;
        var metadata = new MetadataAttributes(reader);
        if (!TryResolveDefinition(reader, reader.GetTypeDefinition(target.Handle).BaseType,
                out var attributeBase, target.DefinitionPath)) return null;
        // The library marker must come from the framework that declares System.Attribute.
        var baseDef = attributeBase.Reader.GetTypeDefinition(attributeBase.Handle);
        if (!attributeBase.Reader.StringComparer.Equals(baseDef.Namespace, "System")
            || !attributeBase.Reader.StringComparer.Equals(baseDef.Name, "Attribute")) return null;
        if (!metadata.HasStandardLibraryMarker(type => TryResolveDefinition(reader, type, out var marker, target.DefinitionPath)
                && marker.DefinitionPath == attributeBase.DefinitionPath))
            return null;
        return definition.GetFields().Select(reader.GetFieldDefinition)
            .Where(field => !field.GetDefaultValue().IsNil)
            .ToDictionary(field => reader.GetBlobReader(reader.GetConstant(field.GetDefaultValue()).Value).ReadInt32(),
                field => reader.GetString(field.Name));
    }

}
