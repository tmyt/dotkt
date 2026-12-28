using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DotKt.Build;

// Translate the embedded TypeDefOrRefOrSpec indices of an already selected
// signature. Keep the physical encoding (including modifiers and varargs);
// no lookup of a method or reconstruction of a Kotlin type is involved.
internal sealed class SignatureRelocation(BlobReader input, Func<EntityHandle, EntityHandle> translate)
{
    readonly BlobBuilder output = new();
    BlobReader reader = input;

    internal byte[] Rewrite(bool typeSpecification)
    {
        if (typeSpecification) Type();
        else Signature();
        if (reader.RemainingBytes != 0) throw BadSignature();
        return output.ToArray();
    }

    int Number()
    {
        int value = reader.ReadCompressedInteger();
        output.WriteCompressedInteger(value);
        return value;
    }

    void TypeHandle()
    {
        var live = translate(reader.ReadTypeHandle());
        output.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(live));
    }

    void Signature()
    {
        var header = reader.ReadSignatureHeader();
        output.WriteByte(header.RawValue);
        if (header.IsGeneric) Number();
        if (header.Kind == SignatureKind.Field) { Type(); return; }
        int arguments = Number();
        if (header.Kind is SignatureKind.Method or SignatureKind.Property) Type();
        else if (header.Kind is not (SignatureKind.LocalVariables or SignatureKind.MethodSpecification))
            throw BadSignature();
        for (int i = 0; i < arguments; i++) Type();
    }

    void Type()
    {
        while (true)
        {
            byte raw = reader.ReadByte();
            output.WriteByte(raw);
            if (raw is (byte)SignatureTypeKind.Class or (byte)SignatureTypeKind.ValueType)
            {
                TypeHandle();
                return;
            }
            switch ((SignatureTypeCode)raw)
            {
                case SignatureTypeCode.RequiredModifier:
                case SignatureTypeCode.OptionalModifier:
                    TypeHandle();
                    continue;
                case SignatureTypeCode.Pointer:
                case SignatureTypeCode.ByReference:
                case SignatureTypeCode.Pinned:
                case SignatureTypeCode.SZArray:
                case SignatureTypeCode.Sentinel:
                    continue;
                case SignatureTypeCode.GenericTypeParameter:
                case SignatureTypeCode.GenericMethodParameter:
                    Number();
                    return;
                case SignatureTypeCode.GenericTypeInstance:
                    Type();
                    int count = Number();
                    for (int i = 0; i < count; i++) Type();
                    return;
                case SignatureTypeCode.Array:
                    Type();
                    Number();
                    int sizes = Number();
                    for (int i = 0; i < sizes; i++) Number();
                    int bounds = Number();
                    for (int i = 0; i < bounds; i++)
                        output.WriteCompressedSignedInteger(reader.ReadCompressedSignedInteger());
                    return;
                case SignatureTypeCode.FunctionPointer:
                    Signature();
                    return;
                case >= SignatureTypeCode.Void and <= SignatureTypeCode.String:
                case SignatureTypeCode.IntPtr:
                case SignatureTypeCode.UIntPtr:
                case SignatureTypeCode.Object:
                case SignatureTypeCode.TypedReference:
                    return;
                default:
                    throw BadSignature();
            }
        }
    }

    static UnsupportedEdit BadSignature() => new("The physical signature cannot be relocated.");
}
