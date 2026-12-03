using System.Reflection.Metadata;
using DotKt.Bir;
using DotKt.Klib.Metadata;

internal sealed partial class AssemblyScanner
{
    private IEnumerable<Annotation> NativeKotlinTypeAnnotations(TypeDefinitionHandle handle, NameTable names)
    {
        if (NativeAnnotationClassifier(handle) is not { } owner || _sourceMetadata.HasClassDeclarationAnnotations(owner))
            yield break;

        foreach (var application in _md.GetCustomAttributes(handle))
        {
            var attribute = _md.GetCustomAttribute(application);
            // Its constructor handle, not the attribute's name, identifies the
            // same-module Kotlin annotation declaration and its parameter rows.
            if (attribute.Constructor.Kind != HandleKind.MethodDefinition) continue;
            var ctor = _md.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor);
            var definition = ctor.GetDeclaringType();
            var annotationType = _md.GetTypeDefinition(definition);
            if (NativeAnnotationClassifier(definition) is not { } classifier ||
                annotationType.GetGenericParameters().Count != 0 ||
                !IsSystemType(annotationType.BaseType, "System", "Attribute") ||
                !_md.StringComparer.Equals(ctor.Name, ".ctor") ||
                annotationType.GetMethods().Count(method =>
                    _md.StringComparer.Equals(_md.GetMethodDefinition(method).Name, ".ctor")) != 1) continue;
            if (ReadNativeAnnotation(attribute, ctor, classifier) is { } annotation)
                yield return KotlinSourceMetadata.ReadAnnotation(annotation, names);
        }
    }

    private SourceClassifier? NativeAnnotationClassifier(TypeDefinitionHandle handle)
    {
        var definition = _md.GetTypeDefinition(handle);
        if (!definition.GetDeclaringType().IsNil ||
            _attrs.ExactBareMarkerCount(handle, MetadataAttributes.DotKtNs + "KotlinTypeAbiAttribute") != 1) return null;
        // The owner key is the original top-level definition. The consumer's
        // reference set can disambiguate its displayed name by generic arity.
        var name = _md.GetString(definition.Name);
        var arity = definition.GetGenericParameters().Count;
        if (arity != 0)
        {
            var suffix = FormattableString.Invariant($"`{arity}");
            if (!name.EndsWith(suffix, StringComparison.Ordinal)) return null;
            name = name[..^suffix.Length];
        }
        return new(_md.GetString(definition.Namespace), [], name);
    }

    private SourceAnnotation? ReadNativeAnnotation(CustomAttribute attribute, MethodDefinition constructor, SourceClassifier classifier)
    {
        var signature = _md.GetBlobReader(constructor.Signature);
        var header = signature.ReadSignatureHeader();
        var count = signature.ReadCompressedInteger();
        if (!header.IsInstance || header.IsGeneric || header.CallingConvention != SignatureCallingConvention.Default ||
            signature.ReadSignatureTypeCode() != SignatureTypeCode.Void || count < 0 || count > signature.RemainingBytes) return null;
        var parameterNames = new string[count];
        foreach (var row in constructor.GetParameters())
        {
            var parameter = _md.GetParameter(row);
            if (parameter.SequenceNumber <= 0 || parameter.SequenceNumber > count) continue;
            parameterNames[parameter.SequenceNumber - 1] = _md.GetString(parameter.Name);
        }
        var blob = _md.GetBlobReader(attribute.Value);
        if (blob.ReadUInt16() != 1) throw new BadImageFormatException("Invalid CLR custom-attribute prolog");
        var arguments = new SourceAnnotationArgument[count];
        for (var i = 0; i < count; i++)
        {
            var slot = NativeAnnotationValues.ReadSlot(ref signature);
            if (string.IsNullOrEmpty(parameterNames[i]) || NativeAnnotationValues.Read(slot, ref blob) is not { } value) return null;
            arguments[i] = new(parameterNames[i], value);
        }
        return signature.RemainingBytes == 0 && blob.ReadUInt16() == 0 && blob.RemainingBytes == 0
            ? new(classifier, arguments) : null;
    }
}
