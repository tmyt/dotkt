#nullable enable
using System.Reflection.Metadata;

namespace DotKt.Bir;

// Shared CLR attribute signature and Kotlin default-constant helpers.
internal static class NativeAnnotationValues
{
    internal static string QualifiedClassifierName(SourceClassifier owner)
    {
        var path = string.Join('.', owner.OwnerPath.Append(owner.Name));
        return owner.PackageName.Length == 0 ? path : owner.PackageName + "." + path;
    }

    // 0x50 is the ECMA custom-attribute encoding for a System.Type token.
    internal const SignatureTypeCode ClassToken = (SignatureTypeCode)0x50;

    internal readonly record struct Slot(SignatureTypeCode Element, bool Array = false, bool Enum = false)
    {
        internal bool Supported => Enum || Element is >= SignatureTypeCode.Boolean and <= SignatureTypeCode.String
            or SignatureTypeCode.Object or ClassToken;
    }

    internal static Slot PhysicalSlot(TypeNode? type)
    {
        var vector = type is TypeNode.Array { Rank: 1, SzArray: true };
        var element = vector ? ((TypeNode.Array)type!).Elem : type;
        return new(ScalarCode(element), vector);
    }

    internal static Slot ReadSlot(ref BlobReader signature, Func<EntityHandle, bool> isEnum,
        Func<EntityHandle, bool> isTypeToken)
    {
        var vector = false;
        var code = ReadCode(ref signature);
        if (code == SignatureTypeCode.SZArray)
        {
            vector = true;
            code = ReadCode(ref signature);
        }
        if (code != SignatureTypeCode.TypeHandle) return new(code, vector);
        var handle = signature.ReadTypeHandle();
        return isTypeToken(handle) ? new(ClassToken, vector) : new(SignatureTypeCode.Invalid, vector, isEnum(handle));

        static SignatureTypeCode ReadCode(ref BlobReader blob)
        {
            var code = blob.ReadSignatureTypeCode();
            // Member identity retains the custom modifiers; the annotation
            // argument view only needs the underlying slot type.
            while (code is SignatureTypeCode.RequiredModifier or SignatureTypeCode.OptionalModifier)
            {
                if (blob.ReadTypeHandle().IsNil) return SignatureTypeCode.Invalid;
                code = blob.ReadSignatureTypeCode();
            }
            return code;
        }
    }

    private static SignatureTypeCode ScalarCode(TypeNode? type) => type is TypeNode.Fqn { Args: null or { Length: 0 } } nominal
        ? nominal.Name switch
        {
            "bool" or "System.Boolean" => SignatureTypeCode.Boolean,
            "char" or "System.Char" => SignatureTypeCode.Char,
            "sbyte" or "System.SByte" => SignatureTypeCode.SByte,
            "byte" or "System.Byte" => SignatureTypeCode.Byte,
            "short" or "System.Int16" => SignatureTypeCode.Int16,
            "ushort" or "System.UInt16" => SignatureTypeCode.UInt16,
            "int" or "System.Int32" => SignatureTypeCode.Int32,
            "uint" or "System.UInt32" => SignatureTypeCode.UInt32,
            "long" or "System.Int64" => SignatureTypeCode.Int64,
            "ulong" or "System.UInt64" => SignatureTypeCode.UInt64,
            "float" or "System.Single" => SignatureTypeCode.Single,
            "double" or "System.Double" => SignatureTypeCode.Double,
            "string" or "System.String" => SignatureTypeCode.String,
            "object" or "System.Object" => SignatureTypeCode.Object,
            "System.Type" => ClassToken,
            _ => SignatureTypeCode.Invalid,
        } : SignatureTypeCode.Invalid;

    internal static SourceAnnotationValue? Scalar(SignatureTypeCode code, object? value) => (code, value) switch
    {
        (SignatureTypeCode.Boolean, bool item) => new SourceAnnotationValue.BooleanValue(false, item ? 1 : 0),
        (SignatureTypeCode.Char, char item) => new SourceAnnotationValue.CharValue(false, item),
        (SignatureTypeCode.SByte, sbyte item) => new SourceAnnotationValue.ByteValue(false, item),
        (SignatureTypeCode.Byte, byte item) => new SourceAnnotationValue.ByteValue(true, unchecked((sbyte)item)),
        (SignatureTypeCode.Int16, short item) => new SourceAnnotationValue.ShortValue(false, item),
        (SignatureTypeCode.UInt16, ushort item) => new SourceAnnotationValue.ShortValue(true, unchecked((short)item)),
        (SignatureTypeCode.Int32, int item) => new SourceAnnotationValue.IntValue(false, item),
        (SignatureTypeCode.UInt32, uint item) => new SourceAnnotationValue.IntValue(true, unchecked((int)item)),
        (SignatureTypeCode.Int64, long item) => new SourceAnnotationValue.LongValue(false, item),
        (SignatureTypeCode.UInt64, ulong item) => new SourceAnnotationValue.LongValue(true, unchecked((long)item)),
        (SignatureTypeCode.Single, float item) => new SourceAnnotationValue.FloatValue(false, BitConverter.SingleToInt32Bits(item)),
        (SignatureTypeCode.Double, double item) => new SourceAnnotationValue.DoubleValue(false, BitConverter.DoubleToInt64Bits(item)),
        (SignatureTypeCode.String, string item) => new SourceAnnotationValue.StringValue(false, item),
        _ => null,
    };

    internal static bool IsPrimitiveAssembly(string? name) =>
        name is "System.Runtime" or "System.Private.CoreLib" or "mscorlib" or "netstandard";
}
