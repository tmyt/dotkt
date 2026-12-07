using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using A = DotKt.Cir.AttributeArgument;
using Kind = DotKt.Bir.NativePseudoAnnotation.Kind;

static partial class RoundtripMetadata
{
    static (SourceExternalAnnotationRow Row, SourceAnnotation Annotation, bool CustomAttribute, string[] Optional)[] ExternalApplications(
        BirAttribute[] attributes, HandleKind owner, ReferenceMetadataIndex references,
        Func<TypeNode, NativeAnnotationValues.Slot> slot, Func<TypeNode, SourceAnnotationValue.ClassValue> typeToken,
        BirFunctionDeclaration method = null, bool explicitLayout = false)
    {
        if (references == null) return [];
        var result = new List<(SourceExternalAnnotationRow, SourceAnnotation, bool, string[])>();
        foreach (var group in attributes.Where(attribute => attribute.AttrExternal.OrDefault() &&
            attribute.MemberRef.OrDefault()?.DeclaringType.OrDefault() is TypeNode.Fqn)
            .GroupBy(attribute => (attribute.MemberRef.Value.Assembly.Value,
                ((TypeNode.Fqn)attribute.MemberRef.Value.DeclaringType.Value).Name)))
        {
            var pseudo = NativePseudoAnnotation.Of(owner, group.Key.Item2);
            if (pseudo.Storage != Kind.CustomAttribute && group.Skip(1).Any()) continue;
            var proven = new List<(SourceExternalAnnotationRow, SourceAnnotation, bool, string[])>();
            foreach (var attribute in group)
            {
                var constructor = references.BoundAttributeConstructor(attribute);
                if (constructor?.DeclaringType is not { IsGenericType: false } declaring ||
                    declaring.Assembly.GetName().Name != group.Key.Item1 || declaring.FullName != group.Key.Item2 ||
                    pseudo.Storage != Kind.CustomAttribute && attribute.MemberRef.Value.ParameterTypes.OrEmpty().Any(HasModifier) ||
                    ExternalApplication(attribute, constructor, references, slot, typeToken) is not { } arguments ||
                    pseudo.Storage != Kind.CustomAttribute &&
                    (!NativePseudoAnnotation.IsFrameworkAssembly(group.Key.Item1) ||
                     !ProvesPseudoAnnotation(pseudo, attribute, arguments, method, attributes, explicitLayout)))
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
                // Custom marshaling writes one type string. When both selectors were written, retain only
                // the losing source literal; the effective string and other operands come from FieldMarshal.
                var residual = pseudo.Storage == Kind.Marshal && arguments.Any(argument => argument.Name == "MarshalType")
                    ? arguments.SingleOrDefault(argument => argument.Name == "MarshalTypeRef") : null;
                var row = new SourceExternalAnnotationRow(declaring.Assembly.FullName, declaring.FullName, proven.Count,
                    PseudoParameterless: pseudo.Storage == Kind.MethodImpl && arguments.Length == 0 ? true : null,
                    PseudoArgumentOrder: pseudo.Storage != Kind.CustomAttribute && attribute.NamedArgs.OrEmpty().Length != 0
                        ? arguments.Select(argument => argument.Name).ToArray() : null,
                    PseudoResidualArgument: residual);
                var standard = pseudo.Storage == Kind.CustomAttribute;
                var optional = standard ? constructor.GetParameters()
                    .Where(parameter => parameter.IsOptional && parameter.HasDefaultValue).Select(parameter => parameter.Name).ToArray() : [];
                proven.Add((row, new(ExternalClassifier(declaring), arguments), standard, optional));
            }
            result.AddRange(proven);
        }
        return result.ToArray();

        static bool HasModifier(TypeNode type) => type is TypeNode.Mod ||
            type is TypeNode.Array array && HasModifier(array.Elem);
    }

    static bool ProvesPseudoAnnotation(NativePseudoAnnotation pseudo, BirAttribute attribute, SourceAnnotationArgument[] arguments,
        BirFunctionDeclaration method, BirAttribute[] attributes, bool explicitLayout)
    {
        var named = attribute.NamedArgs.OrEmpty();
        if (named.Length != 0 && pseudo.Storage is not (Kind.Marshal or Kind.Layout)) return false;
        if (pseudo.Storage is Kind.Flags or Kind.ImplFlags) return arguments.Length == 0;
        if (pseudo.Storage == Kind.FieldOffset)
            return explicitLayout && arguments is [{ Value: SourceAnnotationValue.IntValue { Unsigned: false, Value: >= 0 } }];
        // A MethodImpl application is ORed into the row, so its argument
        // is recoverable only if no other producer contributes bits.
        if (pseudo.Storage == Kind.MethodImpl)
        {
            if (method == null || method.Pinvoke.HasValue || method.Mods.OrDefault()?.InlineOnly.OrDefault() == true ||
                HasMarker(attributes, "System.Runtime.InteropServices.PreserveSigAttribute")) return false;
            if (arguments.Length == 0) return true;
        }
        if (pseudo.FixedEnum == null || arguments is not [{ Value: SourceAnnotationValue.EnumValue value }, ..] ||
            value.Classifier.OwnerPath.Length != 0 ||
            value.Classifier.PackageName + "." + value.Classifier.Name != pseudo.FixedEnum ||
            attribute.Args.OrEmpty() is not [BirEnumValue { PhysicalValue.HasValue: true } physical] ||
            !int.TryParse(physical.PhysicalValue.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bits))
            return false;
        if (!ProvesPseudoNamedArguments(pseudo, bits, named)) return false;
        return pseudo.Storage switch
        {
            Kind.Layout => bits is (int)System.Runtime.InteropServices.LayoutKind.Auto or
                (int)System.Runtime.InteropServices.LayoutKind.Explicit or (int)System.Runtime.InteropServices.LayoutKind.Sequential,
            Kind.Marshal => NativePseudoAnnotation.ValidMarshalCode(bits),
            Kind.MethodImpl => bits is >= 0 and <= ushort.MaxValue,
            _ => false,
        };
    }

    static bool ProvesPseudoNamedArguments(NativePseudoAnnotation pseudo, int fixedValue, BirAttributeNamedArgument[] named)
    {
        if (named.Length == 0) return true;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var argument in named)
        {
            if (argument.Kind.OrDefault() != "field" || argument.Name.OrDefault() is not { } name || !seen.Add(name) ||
                pseudo.NamedOperand(fixedValue, name) is not { } selected)
                return false;
            var physical = TypedCirProjection.ProjectAttributeArgument(argument.Value.Value);
            if (selected.Code == NativeAnnotationValues.ClassToken)
            {
                // ExternalApplication already checked that the selected CLR member and this exact token
                // can restore the Kotlin classifier. Here we account for the descriptor's storage rules.
                if (physical is not A.TypeValue) return false;
                continue;
            }
            if (selected.Code == SignatureTypeCode.String)
            {
                if (physical is not A.TextValue { Value: { } text } || !IsWellFormedUtf16(text) ||
                    name == "MarshalType" && text.Length == 0) return false;
                continue;
            }
            int? value = physical switch
            {
                A.Int16Value raw when selected is (SignatureTypeCode.Int16, null) => raw.Value,
                A.Int32Value raw when selected is (SignatureTypeCode.Int32, null) => raw.Value,
                A.EnumValue { Underlying: "System.Int32", Type: TypeNode.Fqn type, PhysicalValue: { } bits }
                    when type.Name == selected.Enum &&
                         int.TryParse(bits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric) => numeric,
                _ => null,
            };
            if (value is not int known || !pseudo.ValidNamedIntegral(name, known)) return false;
        }
        if (seen.Contains("SafeArrayUserDefinedSubType") && !seen.Contains("SafeArraySubType")) return false;
        return !seen.Contains("MarshalCookie") || seen.Contains("MarshalType") || seen.Contains("MarshalTypeRef");

        // The native descriptor is UTF-8. Do not elide a source value that
        // would be replaced during its encoding.
        static bool IsWellFormedUtf16(string value)
        {
            for (var i = 0; i < value.Length; i++)
            {
                if (!char.IsSurrogate(value[i])) continue;
                if (i + 1 >= value.Length || !char.IsSurrogatePair(value[i], value[i + 1])) return false;
                i++;
            }
            return true;
        }
    }

    static bool HasExplicitAnnotationLayout(IBirTypeDeclaration owner, ReferenceMetadataIndex references)
    {
        // FieldOffset is consumed even on an automatic-layout type, but
        // PersistedAssemblyBuilder only writes FieldLayout for explicit layout.
        if (owner == null || references == null) return false;
        var layouts = owner.Attrs.OrEmpty().Where(attribute => attribute.Attr.OrDefault() is
            TypeNode.Fqn { Name: "System.Runtime.InteropServices.StructLayoutAttribute" }).Take(2).ToArray();
        return layouts is [var layout] &&
            references.BoundAttributeConstructor(layout)?.GetParameters() is [var parameter] &&
            parameter.ParameterType.FullName == "System.Runtime.InteropServices.LayoutKind" &&
            layout.Args.OrEmpty() is [BirEnumValue { PhysicalValue.HasValue: true } value] &&
            value.PhysicalValue.Value == ((int)System.Runtime.InteropServices.LayoutKind.Explicit).ToString(CultureInfo.InvariantCulture);
    }

    static SourceAnnotationArgument[] ExternalApplication(BirAttribute attribute, ConstructorInfo constructor,
        ReferenceMetadataIndex references, Func<TypeNode, NativeAnnotationValues.Slot> slot,
        Func<TypeNode, SourceAnnotationValue.ClassValue> typeToken)
    {
        var parameters = constructor.GetParameters();
        var fixedArgs = attribute.Args.OrEmpty();
        var fixedTypes = attribute.ArgTypes.OrEmpty();
        var namedArgs = attribute.NamedArgs.OrEmpty();
        if (parameters.Length != fixedArgs.Length || fixedTypes.Length != fixedArgs.Length) return null;
        var result = new SourceAnnotationArgument[fixedArgs.Length + namedArgs.Length];
        for (var i = 0; i < fixedArgs.Length; i++)
        {
            var parameter = parameters[i];
            if (parameter.Name is not { Length: > 0 } name ||
                Value(parameter.ParameterType, fixedTypes[i], fixedArgs[i]) is not { } value)
                return null;
            result[i] = new(name, value);
        }
        for (var i = 0; i < namedArgs.Length; i++)
        {
            var named = namedArgs[i];
            if (named.Kind.OrDefault() is not ("field" or "property") ||
                named.Name.OrDefault() is not { Length: > 0 } name ||
                ClrMemberResolution.AnnotationNamedMemberType(constructor.DeclaringType, name, named.Kind.Value == "field") is not { } declared ||
                Value(declared, named.Type.OrDefault(), named.Value.Value) is not { } value)
                return null;
            result[fixedArgs.Length + i] = new(name, value);
        }
        return result;

        SourceAnnotationValue Value(Type declared, TypeNode type, IBirAttributeValue encoded)
        {
            var element = declared.IsSZArray ? declared.GetElementType() : declared;
            var enumeration = element.IsEnum ? references.AnnotationEnum(element, ExternalEnum) : null;
            NativeAnnotationValues.Slot Slot(TypeNode shape) => enumeration == null ? slot(shape) :
                NativeAnnotationValues.PhysicalSlot(shape, leaf => leaf is TypeNode.Fqn { Args: null or { Length: 0 } } nominal &&
                    nominal.Name == element.FullName &&
                    (nominal.Assembly == null || nominal.Assembly == element.Assembly.GetName().Name) ? enumeration : null);
            var physical = Slot(type);
            return physical.Supported && physical == Slot(ReflectionShape(declared))
                ? NativeAnnotationValue(physical, TypedCirProjection.ProjectAttributeArgument(encoded), Slot, typeToken) : null;
        }
    }

    static TypeNode ReflectionShape(Type type) => type.IsSZArray
        ? new TypeNode.Array(ReflectionShape(type.GetElementType()))
        : new TypeNode.Fqn(type.FullName);

    static SourceClassifier ExternalClassifier(Type type)
    {
        var path = new Stack<string>();
        for (var enclosing = type.DeclaringType; enclosing != null; enclosing = enclosing.DeclaringType)
            path.Push(enclosing.Name);
        return new(type.Namespace ?? "", path.ToArray(), type.Name, type.Assembly.GetName().Name);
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
