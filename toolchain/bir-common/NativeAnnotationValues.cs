#nullable enable
using System.Globalization;
using System.Reflection.Metadata;

namespace DotKt.Bir;

// A fixed argument may be shared with Kotlin only when its CLR signature and
// value identify the same Kotlin constant without any other declaration facts.
internal static class NativeAnnotationValues
{
    internal static (string Package, string Path) OwnerKey(SourceClassifier owner) =>
        (owner.PackageName, string.Join('.', owner.OwnerPath.Append(owner.Name)));

    internal static string QualifiedClassifierName(SourceClassifier owner)
    {
        var (package, path) = OwnerKey(owner);
        return package.Length == 0 ? path : package + "." + path;
    }

    internal static (int Physical, int Source)? ClassTypeParameter(int ordinal, int physicalArity,
        int capturedPrefix, NullableRepresentationFrame? frame)
    {
        if (ordinal < 0) return null;
        if (frame == null)
        {
            var index = capturedPrefix + ordinal;
            return index < physicalArity ? (index, index) : null;
        }
        return Enumerable.Range(capturedPrefix, physicalArity - capturedPrefix)
            .Select(index => (Physical: index, Source: frame.SourceIndex(index)))
            .Where(slot => slot.Source != null).OrderBy(slot => slot.Source)
            .Select(slot => ((int Physical, int Source)?)(slot.Physical, slot.Source!.Value))
            .ElementAtOrDefault(ordinal);
    }

    internal static bool HasCustomAttributeRow(HandleKind owner, string name) =>
        NativePseudoAnnotation.Of(owner, name).Storage == NativePseudoAnnotation.Kind.CustomAttribute;

    internal sealed record EnumDefinition(SourceClassifier Classifier, SignatureTypeCode Storage,
        IReadOnlyDictionary<string, string> Entries)
    {
        internal SourceAnnotationValue? Value(string physical) => Entries.TryGetValue(physical, out var entry)
            ? new SourceAnnotationValue.EnumValue(false, Classifier, entry) : null;
    }

    // 0x50 is the ECMA custom-attribute encoding for a System.Type token.
    internal const SignatureTypeCode ClassToken = (SignatureTypeCode)0x50;

    internal readonly record struct Slot(SignatureTypeCode Element, bool Array = false, EnumDefinition? Enum = null)
    {
        internal bool Supported => Enum != null || Element is >= SignatureTypeCode.Boolean and <= SignatureTypeCode.String
            or SignatureTypeCode.Object or ClassToken;
    }

    internal static Slot PhysicalSlot(TypeNode? type, Func<TypeNode, EnumDefinition?> enumeration)
    {
        var vector = type is TypeNode.Array { Rank: 1, SzArray: true };
        var element = vector ? ((TypeNode.Array)type!).Elem : type;
        var code = ScalarCode(element);
        return new(code, vector, element != null && code == SignatureTypeCode.Invalid ? enumeration(element) : null);
    }

    internal static Slot ReadSlot(ref BlobReader signature, Func<EntityHandle, EnumDefinition?> enumeration,
        Func<EntityHandle, bool> isTypeToken, bool ignoreValueModifiers = false)
    {
        var vector = false;
        var code = ReadCode(ref signature, ignoreValueModifiers);
        if (code == SignatureTypeCode.SZArray)
        {
            vector = true;
            code = ReadCode(ref signature, ignoreValueModifiers);
        }
        if (code != SignatureTypeCode.TypeHandle) return new(code, vector);
        var handle = signature.ReadTypeHandle();
        return isTypeToken(handle) ? new(ClassToken, vector) : new(SignatureTypeCode.Invalid, vector, enumeration(handle));

        static SignatureTypeCode ReadCode(ref BlobReader blob, bool ignoreValueModifiers)
        {
            var code = blob.ReadSignatureTypeCode();
            // On an already selected member, custom modifiers are not part
            // of the blob encoding for its value.
            while (ignoreValueModifiers && code is SignatureTypeCode.RequiredModifier or SignatureTypeCode.OptionalModifier)
            {
                if (blob.ReadTypeHandle().IsNil) return SignatureTypeCode.Invalid;
                code = blob.ReadSignatureTypeCode();
            }
            return code;
        }
    }

    internal static SignatureTypeCode EnumStorage(string name) =>
        ScalarCode(new TypeNode.Fqn(name)) is >= SignatureTypeCode.SByte and <= SignatureTypeCode.UInt64 and var code
            ? code : SignatureTypeCode.Invalid;

    internal static string? PhysicalEnumValue(SignatureTypeCode storage, ref BlobReader blob) =>
        (ReadScalar(storage, ref blob) as IFormattable)?.ToString(null, CultureInfo.InvariantCulture);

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

    internal static SourceAnnotationValue.ClassValue? PrimitiveClassToken(string name, int dimensions)
    {
        var type = ScalarCode(new TypeNode.Fqn(name)) switch
        {
            SignatureTypeCode.Boolean => "Boolean",
            SignatureTypeCode.Char => "Char",
            SignatureTypeCode.SByte => "Byte",
            SignatureTypeCode.Byte => "UByte",
            SignatureTypeCode.Int16 => "Short",
            SignatureTypeCode.UInt16 => "UShort",
            SignatureTypeCode.Int32 => "Int",
            SignatureTypeCode.UInt32 => "UInt",
            SignatureTypeCode.Int64 => "Long",
            SignatureTypeCode.UInt64 => "ULong",
            SignatureTypeCode.Single => "Float",
            SignatureTypeCode.Double => "Double",
            SignatureTypeCode.String => "String",
            SignatureTypeCode.Object => "Any",
            _ => null,
        };
        if (type == null) return null;
        if (dimensions > 0 && type is not ("String" or "Any"))
        {
            // The innermost native primitive vector is projected as a Kotlin
            // primitive array; outer reference-vector layers stay dimensions.
            type += "Array";
            dimensions--;
        }
        return new(false, new("kotlin", [], type, "DotKt.Stdlib"), dimensions);
    }

    internal static bool IsSimpleMetadataPath(SourceClassifier classifier) =>
        classifier.OwnerPath.Append(classifier.Name).Prepend(classifier.PackageName)
            .All(segment => segment.IndexOfAny(['[', ']', '+', ',', '&', '*', '\\']) < 0);

    internal static SourceAnnotationValue.ClassValue? NominalClassToken(TypeName type, int dimensions, string? assembly)
    {
        // The serialized CLR Type grammar owns namespace and nesting. No
        // reference-DLL lookup is needed to recover an unchanged classifier.
        if (!type.IsSimple) return null;
        var enclosing = new Stack<string>();
        var root = type;
        while (root.IsNested)
        {
            root = root.DeclaringType;
            enclosing.Push(root.Name);
        }
        var classifier = new SourceClassifier(root.Namespace ?? "", enclosing.ToArray(), type.Name, assembly);
        return IsSimpleMetadataPath(classifier) &&
            classifier.OwnerPath.Append(classifier.Name).All(segment => !segment.Contains('`'))
            ? new(false, classifier, dimensions) : null;
    }

    internal static bool IsPrimitiveAssembly(string? name) =>
        name is "System.Runtime" or "System.Private.CoreLib" or "mscorlib" or "netstandard";

    internal static SourceAnnotationValue? Read(Slot slot, ref BlobReader blob,
        Func<string, SourceAnnotationValue.ClassValue?> typeToken)
    {
        if (!slot.Supported) return null;
        if (!slot.Array) return ReadElement(slot, ref blob, typeToken);
        var count = blob.ReadInt32();
        // Every element consumes at least one byte. The enclosing grammar
        // reads its own trailer; a final named vector has no trailer at all.
        if (count < 0 || count > blob.RemainingBytes) return null;
        var values = new SourceAnnotationValue[count];
        for (var index = 0; index < values.Length; index++)
        {
            if (ReadElement(slot, ref blob, typeToken) is not { } value) return null;
            values[index] = value;
        }
        return new SourceAnnotationValue.ArrayValue(false, values);
    }

    internal static SourceAnnotationArgument? ReadNamed(ref BlobReader blob,
        Func<string, SourceAnnotationValue.ClassValue?> typeToken,
        Func<bool, string, string, bool, EnumDefinition?> namedEnum)
    {
        var kind = blob.ReadByte();
        if (kind is not (0x53 or 0x54)) return null; // field or property
        var code = blob.ReadByte();
        var vector = code == (byte)SignatureTypeCode.SZArray;
        if (vector) code = blob.ReadByte();
        var enumName = code == 0x55 ? blob.ReadSerializedString() : null;
        if (blob.ReadSerializedString() is not { Length: > 0 } name) return null;
        var slot = new Slot(code == 0x51 ? SignatureTypeCode.Object : (SignatureTypeCode)code, vector,
            enumName == null ? null : namedEnum(kind == 0x53, name, enumName, vector));
        if (!slot.Supported || Read(slot, ref blob, typeToken) is not { } value) return null;
        return new(name, value);
    }

    private static SourceAnnotationValue? ReadElement(Slot slot, ref BlobReader blob,
        Func<string, SourceAnnotationValue.ClassValue?> typeToken)
    {
        if (slot.Element == SignatureTypeCode.Object && blob.ReadByte() != (byte)ClassToken) return null;
        if (slot.Element is SignatureTypeCode.Object or ClassToken)
            return blob.ReadSerializedString() is { } name ? typeToken(name) : null;
        return slot.Enum is { } enumeration
            ? PhysicalEnumValue(enumeration.Storage, ref blob) is { } physical ? enumeration.Value(physical) : null
            : Scalar(slot.Element, ReadScalar(slot.Element, ref blob));
    }

    private static object? ReadScalar(SignatureTypeCode code, ref BlobReader blob)
    {
        return code switch
        {
            SignatureTypeCode.Boolean => blob.ReadBoolean(),
            SignatureTypeCode.Char => blob.ReadChar(),
            SignatureTypeCode.SByte => blob.ReadSByte(),
            SignatureTypeCode.Byte => blob.ReadByte(),
            SignatureTypeCode.Int16 => blob.ReadInt16(),
            SignatureTypeCode.UInt16 => blob.ReadUInt16(),
            SignatureTypeCode.Int32 => blob.ReadInt32(),
            SignatureTypeCode.UInt32 => blob.ReadUInt32(),
            SignatureTypeCode.Int64 => blob.ReadInt64(),
            SignatureTypeCode.UInt64 => blob.ReadUInt64(),
            SignatureTypeCode.Single => blob.ReadSingle(),
            SignatureTypeCode.Double => blob.ReadDouble(),
            SignatureTypeCode.String => blob.ReadSerializedString(),
            _ => null,
        };
    }
}
