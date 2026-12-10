using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.InteropServices;
using DotKt.Bir;
using Kind = DotKt.Bir.NativePseudoAnnotation.Kind;

internal sealed partial class AssemblyScanner
{
    private SourceAnnotation ReadPseudoAnnotation(EntityHandle owner, SourceExternalAnnotationRow row, NativePseudoAnnotation pseudo)
    {
        if (row.PseudoResidualArgument is not null && pseudo.Storage != Kind.Marshal)
            throw new InvalidDataException("a pseudo-attribute residual does not match its selected native storage");
        if (row.Occurrence == 0 && AssemblyNameInfo.TryParse(row.Assembly, out var scope) &&
            NativePseudoAnnotation.IsFrameworkAssembly(scope.Name) &&
            _publicTypeCatalog.ResolveScopedDefinition(scope.Name, row.Type) is { } type)
        {
            var classifier = ExternalClassifier(type);
            if (row.PseudoParameterless == true)
            {
                if (row.PseudoArgumentOrder == null && pseudo.Storage == Kind.MethodImpl && ReadPseudoValue(owner, pseudo.Storage) == 0)
                    return new(classifier, []);
            }
            else if (pseudo.Storage is Kind.Flags or Kind.ImplFlags)
            {
                var flags = pseudo.Storage == Kind.ImplFlags
                    ? (uint)_md.GetMethodDefinition((MethodDefinitionHandle)owner).ImplAttributes
                    : DeclarationFlags(owner);
                if (row.PseudoArgumentOrder == null && (flags & pseudo.Mask) == pseudo.Mask) return new(classifier, []);
            }
            else if (ReadPseudoValue(owner, pseudo.Storage) is int value &&
                PseudoFixedArgument(type, pseudo, value) is { } argument)
            {
                if (row.PseudoArgumentOrder is not { } order)
                {
                    if (row.PseudoResidualArgument is null) return new(classifier, [argument]);
                    throw new InvalidDataException("a pseudo-attribute residual must select an explicit operand");
                }
                var fixedIndex = Array.IndexOf(order, argument.Name);
                if (fixedIndex >= 0 &&
                    ReadPseudoNamedArguments(owner, type, pseudo, value, [.. order[..fixedIndex], .. order[(fixedIndex + 1)..]],
                        row.PseudoResidualArgument) is { } named)
                    return new(classifier, [.. named.AsSpan(0, fixedIndex), argument, .. named.AsSpan(fixedIndex)]);
            }
        }
        throw new InvalidDataException($"cannot read CLR pseudo-attribute '{row.Type}' from its selected metadata owner");
    }

    private SourceAnnotationArgument[]? ReadPseudoNamedArguments(EntityHandle owner, ResolvedTypeDefinition type,
        NativePseudoAnnotation pseudo, int fixedValue, string[] names, SourceAnnotationArgument? residual)
    {
        var customMarshaler = pseudo.Storage == Kind.Marshal && fixedValue == (int)UnmanagedType.CustomMarshaler;
        if (residual is not null && (!customMarshaler ||
            residual is not { Name: "MarshalTypeRef", Value: SourceAnnotationValue.ClassValue } ||
            !names.Contains("MarshalType", StringComparer.Ordinal) || !names.Contains(residual.Name, StringComparer.Ordinal))) return null;
        var marshal = pseudo.Storage == Kind.Marshal && !customMarshaler ? ReadMarshalOperands(owner, fixedValue) : null;
        var strings = customMarshaler ? ReadCustomMarshalerStrings(owner) : null;
        var result = new SourceAnnotationArgument[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var name = names[i];
            if (pseudo.NamedOperand(fixedValue, name) is not { } slot) return null;
            if (slot.Code == NativeAnnotationValues.ClassToken)
            {
                if (residual?.Name == name)
                {
                    result[i] = residual;
                    continue;
                }
                var token = name == "MarshalTypeRef" ? strings?.Type : ReadSafeArrayTypeOperand(owner);
                if (token == null || NativeAnnotationTypeToken(token) is not { } literal) return null;
                result[i] = new(name, literal);
                continue;
            }
            if (slot.Code == SignatureTypeCode.String)
            {
                var text = name == "MarshalType" ? strings?.Type : strings?.Cookie;
                if (text == null) return null;
                result[i] = new(name, new SourceAnnotationValue.StringValue(false, text));
                continue;
            }
            if ((pseudo.Storage == Kind.Layout ? ReadLayoutOperand((TypeDefinitionHandle)owner, name)
                    : marshal?.GetValueOrDefault(name)) is not { } value ||
                !pseudo.ValidNamedIntegral(name, value)) return null;
            var argument = slot.Enum is { } enumName
                ? NamedAnnotationEnum(type, field: true, name, enumName, vector: false, pseudo: true)?.Value(value.ToString(CultureInfo.InvariantCulture))
                : NativeAnnotationValues.Scalar(slot.Code,
                    slot.Code == SignatureTypeCode.Int16 && value <= short.MaxValue ? (object)(short)value : value);
            if (argument == null) return null;
            result[i] = new(name, argument);
        }
        return result;
    }

    private int? ReadLayoutOperand(TypeDefinitionHandle owner, string name) => name switch
    {
        "Pack" => _md.GetTypeDefinition(owner).GetLayout().PackingSize,
        "Size" => _md.GetTypeDefinition(owner).GetLayout().Size,
        "CharSet" => ((TypeAttributes)DeclarationFlags(owner) & TypeAttributes.StringFormatMask) switch
        {
            TypeAttributes.AnsiClass => (int)CharSet.Ansi,
            TypeAttributes.UnicodeClass => (int)CharSet.Unicode,
            TypeAttributes.AutoClass => (int)CharSet.Auto,
            _ => null,
        },
        _ => null,
    };

    private uint DeclarationFlags(EntityHandle owner) => owner.Kind switch
    {
        HandleKind.TypeDefinition => (uint)_md.GetTypeDefinition((TypeDefinitionHandle)owner).Attributes,
        HandleKind.MethodDefinition => (uint)_md.GetMethodDefinition((MethodDefinitionHandle)owner).Attributes,
        HandleKind.PropertyDefinition => (uint)_md.GetPropertyDefinition((PropertyDefinitionHandle)owner).Attributes,
        HandleKind.FieldDefinition => (uint)_md.GetFieldDefinition((FieldDefinitionHandle)owner).Attributes,
        HandleKind.Parameter => (uint)_md.GetParameter((ParameterHandle)owner).Attributes,
        _ => 0,
    };

    private int? ReadPseudoValue(EntityHandle owner, Kind storage) => storage switch
    {
        Kind.FieldOffset => _md.GetFieldDefinition((FieldDefinitionHandle)owner).GetOffset() is var offset and >= 0 ? offset : null,
        Kind.Layout => ((TypeAttributes)DeclarationFlags(owner) & TypeAttributes.LayoutMask) switch
        {
            TypeAttributes.AutoLayout => (int)LayoutKind.Auto,
            TypeAttributes.ExplicitLayout => (int)LayoutKind.Explicit,
            TypeAttributes.SequentialLayout => (int)LayoutKind.Sequential,
            _ => null,
        },
        Kind.MethodImpl => (int)_md.GetMethodDefinition((MethodDefinitionHandle)owner).ImplAttributes,
        Kind.Marshal => ReadMarshalKind(owner),
        _ => null,
    };

    private int? ReadMarshalKind(EntityHandle owner)
    {
        var descriptor = MarshalDescriptor(owner);
        if (descriptor.IsNil) return null;
        var blob = _md.GetBlobReader(descriptor);
        var code = blob.ReadCompressedInteger();
        // This selection represents the positional-only source application.
        // A descriptor may still have default operands (e.g. the LPArray
        // element kind), which are not explicit source arguments.
        return NativePseudoAnnotation.ValidMarshalCode(code) ? code : null;
    }

    private BlobHandle MarshalDescriptor(EntityHandle owner) => owner.Kind == HandleKind.FieldDefinition
        ? _md.GetFieldDefinition((FieldDefinitionHandle)owner).GetMarshallingDescriptor()
        : _md.GetParameter((ParameterHandle)owner).GetMarshallingDescriptor();

    private (string Type, string Cookie)? ReadCustomMarshalerStrings(EntityHandle owner)
    {
        var descriptor = MarshalDescriptor(owner);
        if (descriptor.IsNil) return null;
        var blob = _md.GetBlobReader(descriptor);
        if (blob.ReadCompressedInteger() != (int)UnmanagedType.CustomMarshaler ||
            blob.ReadCompressedInteger() != 0 || blob.ReadCompressedInteger() != 0)
            return null;
        // The producer writes empty GUID and native-type slots, then
        // two length-prefixed UTF-8 strings. Argument-name selection, not
        // the encoded empty cookie, decides whether the user supplied it.
        var type = ReadMarshalText(ref blob);
        var cookie = ReadMarshalText(ref blob);
        return type is { Length: > 0 } && cookie != null && blob.RemainingBytes == 0
            ? (type, cookie) : null;
    }

    private string? ReadSafeArrayTypeOperand(EntityHandle owner)
    {
        var descriptor = MarshalDescriptor(owner);
        if (descriptor.IsNil) return null;
        var blob = _md.GetBlobReader(descriptor);
        if (blob.ReadCompressedInteger() != (int)UnmanagedType.SafeArray ||
            !blob.TryReadCompressedInteger(out var subtype) || !NativePseudoAnnotation.ValidMarshalCode(subtype)) return null;
        return ReadMarshalText(ref blob) is { Length: > 0 } token && blob.RemainingBytes == 0 ? token : null;
    }

    private static string? ReadMarshalText(ref BlobReader blob) =>
        blob.TryReadCompressedInteger(out var length) && length <= blob.RemainingBytes ? blob.ReadUTF8(length) : null;

    private Dictionary<string, int?>? ReadMarshalOperands(EntityHandle owner, int expected)
    {
        var descriptor = MarshalDescriptor(owner);
        if (descriptor.IsNil) return null;
        var blob = _md.GetBlobReader(descriptor);
        if (blob.ReadCompressedInteger() != expected) return null;
        var result = new Dictionary<string, int?>(StringComparer.Ordinal);
        switch ((UnmanagedType)expected)
        {
            case UnmanagedType.LPArray:
                result["ArraySubType"] = blob.ReadCompressedInteger();
                if (blob.RemainingBytes == 0) break;
                var parameter = blob.ReadCompressedInteger();
                if (blob.RemainingBytes == 0) { result["SizeParamIndex"] = parameter; break; }
                result["SizeConst"] = blob.ReadCompressedInteger();
                if (blob.RemainingBytes != 1) return null;
                // PAB also writes a zero index as a placeholder when only
                // SizeConst was supplied. Its descriptor flag distinguishes it.
                var flags = blob.ReadByte();
                if (flags == 1) result["SizeParamIndex"] = parameter;
                else if (flags != 0 || parameter != 0) return null;
                break;
            case UnmanagedType.ByValArray:
                result["SizeConst"] = blob.ReadCompressedInteger();
                if (blob.RemainingBytes != 0) result["ArraySubType"] = blob.ReadCompressedInteger();
                break;
            case UnmanagedType.ByValTStr:
                result["SizeConst"] = blob.ReadCompressedInteger();
                break;
            case UnmanagedType.IUnknown:
            case UnmanagedType.IDispatch:
            case UnmanagedType.Interface:
                if (blob.RemainingBytes != 0) result["IidParameterIndex"] = blob.ReadCompressedInteger();
                break;
            case UnmanagedType.SafeArray:
                if (blob.RemainingBytes != 0) result["SafeArraySubType"] = blob.ReadCompressedInteger();
                // The remaining serialized type token describes a different
                // operand; the Type operand has its own reader.
                return result;
        }
        return blob.RemainingBytes == 0 ? result : null;
    }

    private SourceAnnotationArgument? PseudoFixedArgument(ResolvedTypeDefinition type, NativePseudoAnnotation pseudo, int value)
    {
        var reader = type.Reader;
        var matching = new List<SourceAnnotationArgument>(1);
        foreach (var handle in reader.GetTypeDefinition(type.Handle).GetMethods())
        {
            var constructor = reader.GetMethodDefinition(handle);
            if (!reader.StringComparer.Equals(constructor.Name, ".ctor") ||
                NativeAnnotationSlots(reader, constructor.Signature, external: true) is not [var slot] || slot.Array) continue;
            SourceAnnotationValue? argument = null;
            if (pseudo.Storage == Kind.FieldOffset && slot.Element == SignatureTypeCode.Int32)
                argument = new SourceAnnotationValue.IntValue(false, value);
            else if (slot.Enum is { } enumeration && enumeration.Classifier.OwnerPath.Length == 0 &&
                enumeration.Classifier.PackageName + "." + enumeration.Classifier.Name == pseudo.FixedEnum)
                argument = enumeration.Value(value.ToString(CultureInfo.InvariantCulture));
            if (argument == null) continue;
            var parameter = constructor.GetParameters().Select(reader.GetParameter).Single(row => row.SequenceNumber == 1);
            matching.Add(new(reader.GetString(parameter.Name), argument));
        }
        return matching is [var selected] ? selected : null;
    }
}
