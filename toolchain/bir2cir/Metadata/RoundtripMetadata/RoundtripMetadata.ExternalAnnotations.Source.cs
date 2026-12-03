using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    static (SourceExternalAnnotationRow Row, SourceAnnotation Annotation)[] ExternalApplications(
        BirAttribute[] attributes, HandleKind owner, ReferenceMetadataIndex references,
        Func<TypeNode, NativeAnnotationValues.Slot> slot, Func<TypeNode, SourceAnnotationValue.ClassValue> typeToken)
    {
        if (references == null) return [];
        var result = new List<(SourceExternalAnnotationRow, SourceAnnotation)>();
        foreach (var group in attributes.Where(attribute => attribute.AttrExternal.OrDefault() &&
            attribute.MemberRef.OrDefault()?.DeclaringType.OrDefault() is TypeNode.Fqn)
            .GroupBy(attribute => (attribute.MemberRef.Value.Assembly.Value,
                ((TypeNode.Fqn)attribute.MemberRef.Value.DeclaringType.Value).Name)))
        {
            var proven = new List<(SourceExternalAnnotationRow, SourceAnnotation)>();
            foreach (var attribute in group)
            {
                var constructor = references.BoundAttributeConstructor(attribute);
                if (constructor?.DeclaringType is not { IsGenericType: false } declaring ||
                    declaring.Assembly.GetName().Name != group.Key.Item1 || declaring.FullName != group.Key.Item2 ||
                    !NativeAnnotationValues.HasCustomAttributeRow(owner, declaring.FullName) ||
                    ExternalApplication(attribute, constructor.GetParameters(), references, slot, typeToken) is not { } arguments)
                {
                    // A single skipped or unproved row would invalidate ordinals
                    // for this scoped attribute type, not for other types.
                    proven.Clear();
                    break;
                }
                if (proven.Count != 0 && proven[0].Item1.Assembly != declaring.Assembly.FullName)
                {
                    proven.Clear();
                    break;
                }
                var row = new SourceExternalAnnotationRow(declaring.Assembly.FullName, declaring.FullName, proven.Count);
                proven.Add((row, new(ExternalClassifier(declaring), arguments)));
            }
            result.AddRange(proven);
        }
        return result.ToArray();
    }

    static SourceAnnotationArgument[] ExternalApplication(BirAttribute attribute, ParameterInfo[] parameters,
        ReferenceMetadataIndex references, Func<TypeNode, NativeAnnotationValues.Slot> slot,
        Func<TypeNode, SourceAnnotationValue.ClassValue> typeToken)
    {
        var fixedArgs = attribute.Args.OrEmpty();
        var fixedTypes = attribute.ArgTypes.OrEmpty();
        var namedArgs = attribute.NamedArgs.OrEmpty();
        if (parameters.Length != fixedArgs.Length || fixedTypes.Length != fixedArgs.Length) return null;
        var result = new SourceAnnotationArgument[fixedArgs.Length + namedArgs.Length];
        for (var i = 0; i < fixedArgs.Length; i++)
        {
            var parameter = parameters[i];
            var parameterType = parameter.ParameterType;
            var element = parameterType.IsSZArray ? parameterType.GetElementType() : parameterType;
            var enumeration = element.IsEnum ? references.AnnotationEnum(element, ExternalEnum) : null;
            NativeAnnotationValues.Slot ParameterSlot(TypeNode type) => enumeration == null ? slot(type) :
                NativeAnnotationValues.PhysicalSlot(type, leaf => leaf is TypeNode.Fqn { Args: null or { Length: 0 } } nominal &&
                    nominal.Name == element.FullName &&
                    (nominal.Assembly == null || nominal.Assembly == element.Assembly.GetName().Name) ? enumeration : null);
            var physical = ParameterSlot(fixedTypes[i]);
            var declared = ParameterSlot(ReflectionShape(parameterType));
            if (!declared.Supported || physical != declared ||
                parameter.Name is not { Length: > 0 } name ||
                NativeAnnotationValue(physical, TypedCirProjection.ProjectAttributeArgument(fixedArgs[i]), ParameterSlot, typeToken) is not { } value)
                return null;
            result[i] = new(name, value);
        }
        for (var i = 0; i < namedArgs.Length; i++)
        {
            var named = namedArgs[i];
            var physical = slot(named.Type.OrDefault());
            // Enum named arguments also encode their type name. Do not drop
            // them until that identity has a matching reader.
            if (!physical.Supported || physical.Enum != null || named.Kind.OrDefault() is not ("field" or "property") ||
                named.Name.OrDefault() is not { Length: > 0 } name ||
                NativeAnnotationValue(physical, TypedCirProjection.ProjectAttributeArgument(named.Value.Value), slot, typeToken) is not { } value)
                return null;
            result[fixedArgs.Length + i] = new(name, value);
        }
        return result;
    }

    static TypeNode ReflectionShape(Type type) => type.IsSZArray
        ? new TypeNode.Array(ReflectionShape(type.GetElementType()))
        : new TypeNode.Fqn(type.FullName);

    static SourceClassifier ExternalClassifier(Type type)
    {
        var path = new Stack<string>();
        for (var enclosing = type.DeclaringType; enclosing != null; enclosing = enclosing.DeclaringType)
            path.Push(enclosing.Name);
        return new(type.Namespace ?? "", path.ToArray(), type.Name);
    }

    static NativeAnnotationValues.EnumDefinition ExternalEnum(Type type)
    {
        var storage = NativeAnnotationValues.EnumStorage(type.GetEnumUnderlyingType().FullName);
        if (storage == SignatureTypeCode.Invalid) return null;
        var entries = type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(field => field.IsLiteral)
            .GroupBy(field => ((IFormattable)field.GetRawConstantValue()).ToString(null, CultureInfo.InvariantCulture))
            .Where(group => group.Take(2).Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Name, StringComparer.Ordinal);
        return new(ExternalClassifier(type), storage, entries);
    }
}
