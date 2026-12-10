using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Metadata;
using DotKt.Bir;

internal sealed partial class AssemblyScanner
{
    private SourceAnnotation ReadExternalAnnotation(CustomAttributeHandleCollection attributes, SourceExternalAnnotationRow row)
    {
        if (row.PseudoResidualArgument is not null)
            throw new InvalidDataException("a CustomAttribute row cannot carry a pseudo-attribute residual");
        var occurrence = 0;
        foreach (var handle in attributes)
        {
            var attribute = _md.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
            var member = _md.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (member.Parent.Kind != HandleKind.TypeReference || !_md.StringComparer.Equals(member.Name, ".ctor")) continue;
            var (assembly, name) = NativeSignatureReader.NominalLeaf(_md, member.Parent);
            if (assembly != row.Assembly || name != row.Type || occurrence++ != row.Occurrence) continue;
            // The stored scope selected the actual CustomAttribute's original
            // reference. The resolved reference set owns assembly upgrades
            // and type forwarding; they do not change which PE row was selected.
            if (!_publicTypeCatalog.TryResolveDefinition(_md, member.Parent, out var type, _definitionPath, exactAssemblyIdentity: true))
                break;

            // Select the MethodDef before reading value slots. Two CLR
            // constructors can encode identical blobs but differ by a modifier.
            var signatures = SlotIdentity(_definitionPath, exactAssemblyIdentity: true);
            var signature = signatures.ConstructorSignatureKey(_md, attribute.Constructor);
            var definition = type.Reader.GetTypeDefinition(type.Handle);
            var selected = definition.GetMethods().Where(candidate =>
                type.Reader.StringComparer.Equals(type.Reader.GetMethodDefinition(candidate).Name, ".ctor") &&
                signatures.ConstructorSignatureKey(type.Reader, candidate) == signature).Take(2).ToArray();
            if (selected is [var constructor] &&
                NativeAnnotationSlots(_md, member.Signature, external: true, ignoreValueModifiers: true) is { } slots &&
                ReadNativeAnnotation(attribute, type.Reader, type.Reader.GetMethodDefinition(constructor),
                    ExternalClassifier(type), slots, namedOwner: type) is { } decoded)
                return decoded;
            break;
        }
        throw new InvalidDataException($"cannot read selected CustomAttribute row {row.Occurrence} for '{row.Type}' in '{row.Assembly}'");
    }

    private NativeAnnotationValues.EnumDefinition? NamedAnnotationEnum(ResolvedTypeDefinition owner,
        bool field, string name, string encodedType, bool vector, bool pseudo = false)
    {
        // The projected named operand belongs to the selected attribute's
        // TypeDef. Its base declarations cannot replace or veto that operand.
        if (!TypeName.TryParse(encodedType, out var token) || !token.IsSimple) return null;
        var reader = owner.Reader;
        var definition = reader.GetTypeDefinition(owner.Handle);
        var candidates = field
            ? definition.GetFields().Select(reader.GetFieldDefinition).Where(member =>
                reader.StringComparer.Equals(member.Name, name) &&
                (member.Attributes & (FieldAttributes.FieldAccessMask | FieldAttributes.Static |
                    FieldAttributes.InitOnly | FieldAttributes.Literal)) == FieldAttributes.Public)
                .Select(member => member.Signature)
            : definition.GetProperties().Select(reader.GetPropertyDefinition).Where(member =>
                reader.StringComparer.Equals(member.Name, name) && member.GetAccessors().Setter is { IsNil: false } setter &&
                (reader.GetMethodDefinition(setter).Attributes & (MethodAttributes.MemberAccessMask | MethodAttributes.Static)) ==
                    MethodAttributes.Public && IsNamedProperty(reader.GetBlobReader(member.Signature)))
                .Select(member => member.Signature);
        if (candidates.Take(2).ToArray() is not [var signature]) return null;
        var blob = reader.GetBlobReader(signature);
        var header = blob.ReadSignatureHeader();
        if (field ? header.Kind != SignatureKind.Field : header.Kind != SignatureKind.Property || blob.ReadCompressedInteger() != 0)
            return null;
        var slot = NativeAnnotationValues.ReadSlot(ref blob, EnumForSlot, static _ => false, ignoreValueModifiers: true);
        return slot.Array == vector && blob.RemainingBytes == 0 ? slot.Enum : null;

        NativeAnnotationValues.EnumDefinition? EnumForSlot(EntityHandle handle)
        {
            if (NativeSignatureReader.NominalLeaf(reader, handle).Name != token.FullName ||
                !_publicTypeCatalog.TryResolveDefinition(reader, handle, out var selected, exactAssemblyIdentity: true))
                return null;
            // Pseudo-attributes read a named integer from a dedicated CLR
            // metadata row; only actual CustomAttribute blobs have a Type string.
            if (token.AssemblyName is { } assembly
                ? !MatchesSelectedTypeTokenAssembly(assembly, selected.Reader.GetAssemblyDefinition().GetAssemblyName())
                : !pseudo && selected.Reader != _md)
                return null;
            return ExternalAnnotationEnum(reader, handle);
        }

        static bool IsNamedProperty(BlobReader signature) =>
            signature.ReadSignatureHeader() is { Kind: SignatureKind.Property, IsInstance: true } &&
            signature.ReadCompressedInteger() == 0;
    }

    private readonly ConcurrentDictionary<(MetadataReader, TypeDefinitionHandle), NativeAnnotationValues.EnumDefinition?> _externalAnnotationEnums = new();

    private NativeAnnotationValues.EnumDefinition? ExternalAnnotationEnum(MetadataReader reader, EntityHandle handle)
    {
        if (handle.Kind is not (HandleKind.TypeDefinition or HandleKind.TypeReference) ||
            !_publicTypeCatalog.TryResolveDefinition(reader, handle, out var type)) return null;
        return _externalAnnotationEnums.GetOrAdd((type.Reader, type.Handle),
            static (_, definition) => ReadExternalAnnotationEnum(definition), type);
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
        return new(reader.GetString(definition.Namespace), chain.ToArray(), name, SignatureDecoderSeeds.ClassifierAssembly(reader));
    }
}
