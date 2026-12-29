using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Metadata;
using DotKt.Bir;

internal sealed partial class AssemblyScanner
{
    private NativeAnnotationValues.Slot[]? NativeAnnotationSlots(MetadataReader reader, BlobHandle signatureHandle)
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
                type => IsAnnotationEnum(reader, type), type => IsAnnotationTypeToken(reader, type));
            if (!result[index].Supported) return null;
        }
        return signature.RemainingBytes == 0 ? result : null;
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

    private readonly ConcurrentDictionary<(MetadataReader, TypeDefinitionHandle), bool> _annotationEnums = new();

    private bool IsAnnotationEnum(MetadataReader reader, EntityHandle handle) =>
        handle.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference &&
        _publicTypeCatalog.TryResolveDefinition(reader, handle, out var type) &&
        _annotationEnums.GetOrAdd((type.Reader, type.Handle), static (_, definition) => ValidAnnotationEnum(definition), type);

    private static bool ValidAnnotationEnum(ResolvedTypeDefinition type)
    {
        var reader = type.Reader;
        var definition = reader.GetTypeDefinition(type.Handle);
        if (definition.BaseType.Kind is not (HandleKind.TypeDefinition or HandleKind.TypeReference)) return false;
        var (scope, name) = NativeSignatureReader.NominalLeaf(reader, definition.BaseType);
        if (name != "System.Enum" || !AssemblyNameInfo.TryParse(scope, out var assembly) ||
            !NativeAnnotationValues.IsPrimitiveAssembly(assembly.Name)) return false;
        var fields = definition.GetFields().Select(reader.GetFieldDefinition).ToArray();
        var storage = fields.Where(field => reader.StringComparer.Equals(field.Name, "value__") &&
            (field.Attributes & FieldAttributes.Static) == 0).Take(2).ToArray();
        if (storage is not [var value] || reader.GetBlobBytes(value.Signature) is not [0x06, var code]) return false;
        var byteCount = (SignatureTypeCode)code switch
        {
            SignatureTypeCode.SByte or SignatureTypeCode.Byte => 1,
            SignatureTypeCode.Int16 or SignatureTypeCode.UInt16 => 2,
            SignatureTypeCode.Int32 or SignatureTypeCode.UInt32 => 4,
            SignatureTypeCode.Int64 or SignatureTypeCode.UInt64 => 8,
            _ => 0,
        };
        if (byteCount == 0) return false;
        const FieldAttributes literal = FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal;
        foreach (var field in fields.Where(field =>
            (field.Attributes & (FieldAttributes.FieldAccessMask | FieldAttributes.Static | FieldAttributes.Literal)) == literal))
        {
            var row = field.GetDefaultValue();
            if (row.IsNil) return false;
            var constant = reader.GetConstant(row);
            if ((byte)constant.TypeCode != code || reader.GetBlobReader(constant.Value).Length != byteCount) return false;
        }
        return true;
    }
}
