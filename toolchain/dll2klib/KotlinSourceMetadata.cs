using DotKt.Bir;
using DotKt.Klib.Metadata;
using KValue = DotKt.Klib.Metadata.Annotation.Types.Argument.Types.Value;

// Source declaration facts, not CLR signature decoding or executable generic frames.
internal static class KotlinSourceMetadata
{
    internal static Annotation ReadAnnotation(SourceAnnotation source, NameTable names)
    {
        var result = new Annotation { Id = Classifier(source.Classifier, names) };
        foreach (var argument in source.Arguments)
            result.Argument.Add(new Annotation.Types.Argument {
                NameId = names.String(argument.Name), Value = Value(argument.Value, names),
            });
        return result;
    }

    static KValue Value(SourceAnnotationValue source, NameTable names)
    {
        var result = new KValue { Flags = source.Unsigned ? 1 : 0 };
        switch (source)
        {
            case SourceAnnotationValue.ByteValue node:
                result.Type = KValue.Types.Type.Byte; result.IntValue = node.Value; break;
            case SourceAnnotationValue.CharValue node:
                result.Type = KValue.Types.Type.Char; result.IntValue = node.Value; break;
            case SourceAnnotationValue.ShortValue node:
                result.Type = KValue.Types.Type.Short; result.IntValue = node.Value; break;
            case SourceAnnotationValue.IntValue node:
                result.Type = KValue.Types.Type.Int; result.IntValue = node.Value; break;
            case SourceAnnotationValue.LongValue node:
                result.Type = KValue.Types.Type.Long; result.IntValue = node.Value; break;
            case SourceAnnotationValue.BooleanValue node:
                result.Type = KValue.Types.Type.Boolean; result.IntValue = node.Value; break;
            case SourceAnnotationValue.FloatValue node:
                result.Type = KValue.Types.Type.Float; result.FloatValue = BitConverter.Int32BitsToSingle(checked((int)node.Bits)); break;
            case SourceAnnotationValue.DoubleValue node:
                result.Type = KValue.Types.Type.Double; result.DoubleValue = BitConverter.Int64BitsToDouble(node.Bits); break;
            case SourceAnnotationValue.StringValue node:
                result.Type = KValue.Types.Type.String; result.StringValue = names.String(node.Value); break;
            case SourceAnnotationValue.ClassValue node:
                result.Type = KValue.Types.Type.Class; result.ClassId = Classifier(node.Classifier, names);
                result.ArrayDimensionCount = node.ArrayDimensions; break;
            case SourceAnnotationValue.EnumValue node:
                result.Type = KValue.Types.Type.Enum; result.ClassId = Classifier(node.Classifier, names);
                result.EnumValueId = names.String(node.Name); break;
            case SourceAnnotationValue.AnnotationValue node:
                result.Type = KValue.Types.Type.Annotation; result.Annotation = ReadAnnotation(node.Value, names); break;
            case SourceAnnotationValue.ArrayValue node:
                result.Type = KValue.Types.Type.Array; result.ArrayElement.Add(node.Value.Select(value => Value(value, names))); break;
            default: throw new FormatException();
        }
        return result;
    }

    static int Classifier(SourceClassifier source, NameTable names) =>
        names.Class(source.PackageName, source.OwnerPath.Append(source.Name), source.DeclaringAssembly);
    internal static int Visibility(string visibility) => visibility switch {
        "internal" => 0, "private" => 2, "protected" => 4, "public" => 6, "private_to_this" => 8, "local" => 10,
        _ => throw new InvalidDataException($"invalid Kotlin source visibility '{visibility}'"),
    };
}
