using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using A = DotKt.Cir.AttributeArgument;

static partial class RoundtripMetadata
{
    internal static void PreferNativeTypeAnnotations(IReadOnlyList<BirFileDeclaration> files)
    {
        // Use the final emitted declarations, not a source-only annotation class
        // that might have no encodable constructor in this DLL view.
        var annotations = files.SelectMany(file => file.Types.OrEmpty()).OfType<BirClassDefinition>()
            .Where(type => NativeTypeSite(type) != null
                && type.Base.OrDefault() is TypeNode.Fqn { Name: "System.Attribute" }
                && type.TypeParams.OrEmpty().Length == 0
                && HasTypeDefAttributeRow(type.Name.Value)
                && type.Ctors.OrEmpty().Length == 1
                && type.Ctors.Value[0].Params.OrEmpty().All(parameter =>
                    NativeAnnotationValues.PhysicalSlot(parameter.Type.OrDefault()).Supported))
            .ToDictionary(type => type.Name.Value, StringComparer.Ordinal);
        if (annotations.Count == 0) return;

        foreach (var file in files)
        {
            var records = file.DeclarationAnnotations.OrEmpty().ToList();
            foreach (var type in file.Types.OrEmpty())
            {
                if (NativeTypeSite(type) is not { } owner) continue;
                var native = new List<SourceAnnotation>();
                var candidate = false;
                var complete = true;
                foreach (var attribute in type.Attrs.OrEmpty())
                {
                    if (attribute.AttrExternal.OrDefault() || attribute.NamedArgs.OrEmpty().Length != 0
                        || attribute.Attr.OrDefault() is not TypeNode.Fqn annotation
                        || !annotations.TryGetValue(annotation.Name, out var definition)) continue;
                    var parameters = definition.Ctors.Value[0].Params.OrEmpty();
                    var typesInApplication = attribute.ArgTypes.OrEmpty();
                    candidate = true;
                    if (!parameters.Select(parameter => NativeAnnotationValues.PhysicalSlot(parameter.Type.Value))
                        .SequenceEqual(typesInApplication.Select(NativeAnnotationValues.PhysicalSlot)))
                    { complete = false; continue; }
                    var arguments = attribute.Args.OrEmpty();
                    if (arguments.Length != parameters.Length) { complete = false; continue; }
                    var values = new SourceAnnotationArgument[parameters.Length];
                    var applicationComplete = true;
                    for (var index = 0; index < parameters.Length; index++)
                    {
                        var parameter = parameters[index];
                        var value = NativeAnnotationValue(NativeAnnotationValues.PhysicalSlot(parameter.Type.Value),
                            TypedCirProjection.ProjectAttributeArgument(arguments[index]));
                        if (value == null || parameter.Name.OrDefault() is not { Length: > 0 } name)
                        {
                            applicationComplete = false;
                            break;
                        }
                        values[index] = new(name, value);
                    }
                    if (applicationComplete) native.Add(new(NativeTypeSite(definition), values));
                    else complete = false;
                }
                if (!candidate) continue;

                var recordIndex = records.FindIndex(record => SourceMetadataDataEquality.Equal(record.Classifier, owner));
                var existing = recordIndex < 0 ? null : records[recordIndex];
                var source = existing?.Sites.SingleOrDefault(site => site.Site == "declaration");
                if (complete && source != null &&
                    SourceMetadataDataEquality.Equal(source, new SourceAnnotationSite("declaration", native.ToArray())))
                {
                    var remaining = existing.Sites.Where(site => site.Site != "declaration").ToArray();
                    if (remaining.Length == 0 && existing.AnnotationDependencyVisibility == null)
                        records.RemoveAt(recordIndex);
                    else
                        records[recordIndex] = existing with { Sites = remaining };
                }
                else if (source == null)
                {
                    // A plugin can add native applications after source capture.
                    // An explicit empty site prevents them from becoming source annotations.
                    var suppressed = new SourceAnnotationSite("declaration", []);
                    if (existing != null)
                        records[recordIndex] = existing with { Sites = existing.Sites.Append(suppressed).ToArray() };
                    else
                        records.Add(new([suppressed], Classifier: owner));
                }
            }
            if (records.Count != 0 || file.DeclarationAnnotations.HasValue)
                file.DeclarationAnnotations = records.ToArray();
        }
    }

    // Reflection.Emit consumes these TypeDef pseudo-attributes by full name,
    // even if a same-name constructor belongs to this module.
    static bool HasTypeDefAttributeRow(string name) => name is not (
        "System.Runtime.InteropServices.StructLayoutAttribute" or
        "System.Runtime.CompilerServices.SpecialNameAttribute" or
        "System.SerializableAttribute" or
        "System.Runtime.InteropServices.ComImportAttribute" or
        "System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeImportAttribute");

    static SourceAnnotationValue NativeAnnotationValue(NativeAnnotationValues.Slot slot, A argument)
    {
        if (!slot.Array) return NativeAnnotationValues.Scalar(slot.Element, ScalarAttributeValue(argument));
        if (argument is not A.ArrayValue array) return null;
        var values = array.Elems.Select(value => NativeAnnotationValues.Scalar(slot.Element, ScalarAttributeValue(value))).ToArray();
        return values.All(value => value != null) ? new SourceAnnotationValue.ArrayValue(false, values) : null;
    }

    static SourceClassifier NativeTypeSite(IBirTypeDeclaration type)
    {
        if (type.NestedIn.HasValue || type.Name.OrDefault() is not { Length: > 0 } name
            || !type.Attrs.OrEmpty().Any(attribute => attribute.Attr.OrDefault() is TypeNode.Fqn { Name: KotlinTypeAbiAttribute }))
            return null;
        var split = name.LastIndexOf('.');
        return new(name[..(split < 0 ? 0 : split)], [], name[(split + 1)..]);
    }

    static object ScalarAttributeValue(A value) => value switch
    {
        A.BooleanValue item => item.Value,
        A.CharValue item => (char)item.Value,
        A.Int8Value item => item.Value,
        A.UInt8Value item => item.Value,
        A.Int16Value item => item.Value,
        A.UInt16Value item => item.Value,
        A.Int32Value item => item.Value,
        A.UInt32Value item => item.Value,
        A.Int64Value item => item.Value,
        A.UInt64Value item => item.Value,
        A.Float32Value item => BitConverter.Int32BitsToSingle(item.Bits),
        A.Float64Value item => BitConverter.Int64BitsToDouble(item.Bits),
        A.TextValue item => item.Value,
        _ => null,
    };
}
