using System.Reflection;
using System.Reflection.Metadata;

namespace DotKt.Build;

// The producer selected the getter and its storage. Only verify the existing
// CLR owner and obtain the actual Property through its accessor relation.
internal sealed record GeneratedCache(TypeDefinitionHandle Owner, FieldDefinitionHandle Field,
    MethodDefinitionHandle Getter, PropertyDefinitionHandle Property)
{
    internal static GeneratedCache Require(MetadataReader reader, MethodDefinitionHandle getter, FieldDefinitionHandle field)
    {
        var method = reader.GetMethodDefinition(getter);
        var storage = reader.GetFieldDefinition(field);
        var owner = method.GetDeclaringType();
        var type = reader.GetTypeDefinition(owner);
        if (owner != storage.GetDeclaringType() || type.GetGenericParameters().Count != 0 ||
            (type.Attributes & (TypeAttributes.LayoutMask | TypeAttributes.Interface)) != TypeAttributes.AutoLayout ||
            !type.GetLayout().IsDefault) throw Reject();

        if ((method.Attributes & MethodAttributes.MemberAccessMask) is not (MethodAttributes.Private or MethodAttributes.Assembly) ||
            (method.Attributes & (MethodAttributes.Static | MethodAttributes.Virtual | MethodAttributes.Abstract |
                MethodAttributes.RTSpecialName)) != 0 ||
            (storage.Attributes & FieldAttributes.FieldAccessMask) != FieldAttributes.Private ||
            (storage.Attributes & (FieldAttributes.Static | FieldAttributes.InitOnly | FieldAttributes.Literal |
                FieldAttributes.HasDefault | FieldAttributes.HasFieldRVA | FieldAttributes.HasFieldMarshal)) != 0)
            throw Reject();

        var matches = type.GetProperties().Where(p => reader.GetPropertyDefinition(p).GetAccessors().Getter == getter).ToArray();
        if (matches.Length != 1) throw Reject();
        var property = reader.GetPropertyDefinition(matches[0]);
        if (!OnlyGetter(property.GetAccessors()) || !property.GetDefaultValue().IsNil) throw Reject();

        var fieldSignature = reader.GetBlobReader(storage.Signature);
        var getterSignature = reader.GetBlobReader(method.Signature);
        var propertySignature = reader.GetBlobReader(property.Signature);
        // Field; default instance method; instance property. Both callable
        // signatures have zero parameters, and all three use one cache type.
        if (fieldSignature.ReadSignatureHeader().RawValue != 0x06 ||
            getterSignature.ReadSignatureHeader().RawValue != 0x20 || getterSignature.ReadCompressedInteger() != 0 ||
            propertySignature.ReadSignatureHeader().RawValue != 0x28 || propertySignature.ReadCompressedInteger() != 0)
            throw Reject();
        var fieldType = fieldSignature.ReadBytes(fieldSignature.RemainingBytes).AsSpan();
        if (!IsReference(fieldType) || !fieldType.SequenceEqual(getterSignature.ReadBytes(getterSignature.RemainingBytes)) ||
            !fieldType.SequenceEqual(propertySignature.ReadBytes(propertySignature.RemainingBytes))) throw Reject();
        return new(owner, field, getter, matches[0]);
    }

    internal static bool OnlyGetter(PropertyAccessors accessors) =>
        !accessors.Getter.IsNil && accessors.Setter.IsNil && accessors.Others.IsEmpty;

    static bool IsReference(ReadOnlySpan<byte> type) => type.Length > 0 &&
        (type[0] is (byte)SignatureTypeKind.Class or (byte)SignatureTypeCode.Object or (byte)SignatureTypeCode.String or
            (byte)SignatureTypeCode.SZArray or (byte)SignatureTypeCode.Array ||
            type.Length > 1 && type[0] == (byte)SignatureTypeCode.GenericTypeInstance && type[1] == (byte)SignatureTypeKind.Class);

    internal static UnsupportedEdit Reject() => new("The added storage is not a supported generated instance cache.");
}
