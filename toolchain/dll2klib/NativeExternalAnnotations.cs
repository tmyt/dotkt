using System.Reflection;
using System.Reflection.Metadata;
using DotKt.Bir;

internal sealed partial class AssemblyScanner
{
    private SourceAnnotation ReadExternalAnnotation(CustomAttributeHandleCollection attributes, SourceExternalAnnotationRow row)
    {
        var occurrence = 0;
        foreach (var handle in attributes)
        {
            var attribute = _md.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
            var member = _md.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (member.Parent.Kind != HandleKind.TypeReference || !_md.StringComparer.Equals(member.Name, ".ctor")) continue;
            var (assembly, name) = NativeSignatureReader.NominalLeaf(_md, member.Parent);
            if (assembly != row.Assembly || name != row.Type || occurrence++ != row.Occurrence) continue;
            if (!_publicTypeCatalog.TryResolveDefinition(_md, member.Parent, out var type, _definitionPath) ||
                NativeSignatureReader.NominalLeaf(type.Reader, type.Handle) != (assembly, name) ||
                NativeAnnotationSlots(_md, member.Signature, external: true) is not { } slots)
                break;

            // The supported slots represent an exact CLR signature here:
            // primitives, scoped enums, vectors, and System.Type. No Kotlin conversion is
            // used to pick an overload or its Param names.
            var definition = type.Reader.GetTypeDefinition(type.Handle);
            var selected = definition.GetMethods().Select(type.Reader.GetMethodDefinition).Where(candidate =>
                type.Reader.StringComparer.Equals(candidate.Name, ".ctor") &&
                NativeAnnotationSlots(type.Reader, candidate.Signature, external: true) is { } parameters &&
                slots.SequenceEqual(parameters)).Take(2).ToArray();
            if (selected is [var constructor] &&
                ReadNativeAnnotation(attribute, type.Reader, constructor, ExternalClassifier(type), slots, named: true) is { } decoded)
                return decoded;
            break;
        }
        throw new InvalidDataException($"cannot read selected CustomAttribute row {row.Occurrence} for '{row.Type}' in '{row.Assembly}'");
    }

    private readonly Dictionary<(MetadataReader, TypeDefinitionHandle), NativeAnnotationValues.EnumDefinition?> _externalAnnotationEnums = new();

    private NativeAnnotationValues.EnumDefinition? ExternalAnnotationEnum(MetadataReader reader, EntityHandle handle)
    {
        if (handle.Kind is not (HandleKind.TypeDefinition or HandleKind.TypeReference) ||
            !_publicTypeCatalog.TryResolveDefinition(reader, handle, out var type)) return null;
        var key = (type.Reader, type.Handle);
        if (_externalAnnotationEnums.TryGetValue(key, out var cached)) return cached;
        return _externalAnnotationEnums[key] = ReadExternalAnnotationEnum(type);
    }

    private static NativeAnnotationValues.EnumDefinition? ReadExternalAnnotationEnum(ResolvedTypeDefinition type)
    {
        var reader = type.Reader;
        var definition = reader.GetTypeDefinition(type.Handle);
        if (definition.BaseType.Kind is not (HandleKind.TypeDefinition or HandleKind.TypeReference)) return null;
        var (scope, name) = NativeSignatureReader.NominalLeaf(reader, definition.BaseType);
        if (name != "System.Enum" || !AssemblyNameInfo.TryParse(scope, out var assembly) ||
            !NativeAnnotationValues.IsPrimitiveAssembly(assembly.Name)) return null;
        var fields = definition.GetFields().Select(reader.GetFieldDefinition).ToArray();
        var storage = fields.Where(field => reader.StringComparer.Equals(field.Name, "value__") &&
            (field.Attributes & FieldAttributes.Static) == 0).Take(2).ToArray();
        if (storage is not [var value] || reader.GetBlobBytes(value.Signature) is not [0x06, var width] ||
            (SignatureTypeCode)width is not (>= SignatureTypeCode.SByte and <= SignatureTypeCode.UInt64)) return null;
        var entries = new Dictionary<string, string?>(StringComparer.Ordinal);
        const FieldAttributes literal = FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal;
        foreach (var field in fields.Where(field =>
            (field.Attributes & (FieldAttributes.FieldAccessMask | FieldAttributes.Static | FieldAttributes.Literal)) == literal))
        {
            var row = field.GetDefaultValue();
            if (row.IsNil) return null;
            var constant = reader.GetConstant(row);
            var blob = reader.GetBlobReader(constant.Value);
            if ((byte)constant.TypeCode != width ||
                NativeAnnotationValues.PhysicalEnumValue((SignatureTypeCode)width, ref blob) is not { } bits ||
                blob.RemainingBytes != 0) return null;
            if (!entries.TryAdd(bits, reader.GetString(field.Name))) entries[bits] = null;
        }
        return new(ExternalClassifier(type), (SignatureTypeCode)width, entries.Where(entry => entry.Value != null)
            .ToDictionary(entry => entry.Key, entry => entry.Value!, StringComparer.Ordinal));
    }

    private static SourceClassifier ExternalClassifier(ResolvedTypeDefinition type)
    {
        var reader = type.Reader;
        var definition = reader.GetTypeDefinition(type.Handle);
        var name = reader.GetString(definition.Name);
        var chain = new Stack<string>();
        for (var parent = definition.GetDeclaringType(); !parent.IsNil; parent = definition.GetDeclaringType())
        {
            definition = reader.GetTypeDefinition(parent);
            chain.Push(reader.GetString(definition.Name));
        }
        return new(reader.GetString(definition.Namespace), chain.ToArray(), name);
    }
}
