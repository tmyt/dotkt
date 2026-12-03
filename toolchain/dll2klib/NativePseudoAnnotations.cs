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
        if (row.Occurrence == 0 && AssemblyNameInfo.TryParse(row.Assembly, out var scope) &&
            NativePseudoAnnotation.IsFrameworkAssembly(scope.Name) &&
            _publicTypeCatalog.ResolveScopedDefinition(row.Assembly, row.Type) is { } type)
        {
            var classifier = ExternalClassifier(type);
            if (row.PseudoParameterless == true)
            {
                if (pseudo.Storage == Kind.MethodImpl && ReadPseudoValue(owner, pseudo.Storage) == 0)
                    return new(classifier, []);
            }
            else if (pseudo.Storage is Kind.Flags or Kind.ImplFlags)
            {
                var flags = pseudo.Storage == Kind.ImplFlags
                    ? (uint)_md.GetMethodDefinition((MethodDefinitionHandle)owner).ImplAttributes
                    : DeclarationFlags(owner);
                if ((flags & pseudo.Mask) == pseudo.Mask) return new(classifier, []);
            }
            else if (ReadPseudoValue(owner, pseudo.Storage) is int value &&
                PseudoFixedArgument(type, pseudo, value) is { } argument)
            {
                return new(classifier, [argument]);
            }
        }
        throw new InvalidDataException($"cannot read CLR pseudo-attribute '{row.Type}' from its selected metadata owner");
    }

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
        var descriptor = owner.Kind == HandleKind.FieldDefinition
            ? _md.GetFieldDefinition((FieldDefinitionHandle)owner).GetMarshallingDescriptor()
            : _md.GetParameter((ParameterHandle)owner).GetMarshallingDescriptor();
        if (descriptor.IsNil) return null;
        var blob = _md.GetBlobReader(descriptor);
        var code = blob.ReadCompressedInteger();
        // This selection represents the positional-only source application.
        // A descriptor may still have default operands (e.g. the LPArray
        // element kind), which are not explicit source arguments.
        return NativePseudoAnnotation.ValidMarshalCode(code) ? code : null;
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
