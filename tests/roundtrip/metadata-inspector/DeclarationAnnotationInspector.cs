using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotKt.Klib.Metadata;

internal static class DeclarationAnnotationInspector
{
    const string Package = "roundtrip.annotationproperties";

    internal static void Verify(string dll, string reference, string klib)
    {
        VerifyPhysical(dll);
        VerifyPhysical(reference);
        using var zip = ZipFile.OpenRead(klib);
        var fragments = zip.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
            .Select(entry => { using var stream = entry.Open(); return PackageFragment.Parser.ParseFrom(stream); }).ToArray();
        string Name(PackageFragment fragment, int id) => fragment.Strings.String[id];
        string Classifier(PackageFragment fragment, int id)
        {
            var path = new Stack<string>();
            for (var index = id; index >= 0;)
            {
                var part = fragment.QualifiedNames.QualifiedName[index];
                path.Push(Name(fragment, part.ShortName));
                index = part.ParentQualifiedName;
            }
            return string.Join('.', path);
        }
        (PackageFragment Fragment, Class Class) ClassInKlib(string shortName) =>
            fragments.SelectMany(fragment => fragment.Class.Select(klass => (Fragment: fragment, Class: klass)))
                .Single(item => Classifier(item.Fragment, item.Class.FqName) == Package + "." + shortName);
        void RequireSite(PackageFragment fragment, IEnumerable<Annotation> annotations, string expected, string type = "DeclarationSite")
        {
            var annotation = annotations.Single(item => Classifier(fragment, item.Id) == Package + "." + type);
            var value = Name(fragment, annotation.Argument.Single().Value.StringValue);
            Check(value == expected, $"expected {expected} on {type}, got {value}");
        }

        var (fragment, klass) = ClassInKlib("AnnotatedDeclaration");
        RequireSite(fragment, klass.ClassAnnotation, "class");
        RequireSite(fragment, klass.TypeParameter.Single().TypeParameterAnnotation, "class type parameter");
        var constructor = klass.Constructor.Single();
        RequireSite(fragment, constructor.ConstructorAnnotation, "constructor");
        RequireSite(fragment, constructor.ValueParameter.Single().ParameterAnnotation, "constructor parameter");
        var method = klass.Function.Single(function => Name(fragment, function.Name) == "get");
        RequireSite(fragment, method.FunctionAnnotation, "function");
        RequireSite(fragment, method.TypeParameter.Single().TypeParameterAnnotation, "function type parameter");
        RequireSite(fragment, method.ValueParameter.Single().ParameterAnnotation, "function parameter");
        var property = klass.Property.Single(p => Name(fragment, p.Name) == "value");
        RequireSite(fragment, property.PropertyAnnotation, "property");
        RequireSite(fragment, property.PropertyBackingFieldAnnotation, "field");
        RequireSite(fragment, property.PropertyGetterAnnotation, "getter");
        RequireSite(fragment, property.PropertySetterAnnotation, "setter");
        RequireSite(fragment, property.SetterValueParameter.ParameterAnnotation, "setter parameter");
        var (tagFragment, tag) = ClassInKlib("ImportedSerialTag");
        RequireSite(tagFragment, tag.ClassAnnotation, "from declaration", "SerializationContract");
        var (enumFragment, enumClass) = ClassInKlib("AnnotatedEntry");
        var entry = enumClass.EnumEntry.Single(entry => Name(enumFragment, entry.Name) == "MARKED");
        RequireSite(enumFragment, entry.EnumEntryAnnotation, "enum entry");
        var (fieldFragment, field) = fragments.SelectMany(f => f.Package.Property.Select(p => (f, p)))
            .Single(item => Name(item.f, item.p.Name) == "FIELD_BACKED");
        RequireSite(fieldFragment, field.PropertyAnnotation, "field-backed property");
        RequireSite(fieldFragment, field.PropertyBackingFieldAnnotation, "static backing field");
    }

    private static void VerifyPhysical(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();
        string TypeName(TypeDefinitionHandle handle) => md.GetString(md.GetTypeDefinition(handle).Name);
        string AttributeName(CustomAttributeHandle handle)
        {
            var constructor = md.GetCustomAttribute(handle).Constructor;
            return constructor.Kind switch
            {
                HandleKind.MethodDefinition => TypeName(md.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType()),
                HandleKind.MemberReference => md.GetMemberReference((MemberReferenceHandle)constructor).Parent switch
                {
                    { Kind: HandleKind.TypeDefinition } owner => TypeName((TypeDefinitionHandle)owner),
                    { Kind: HandleKind.TypeReference } owner => md.GetString(md.GetTypeReference((TypeReferenceHandle)owner).Name),
                    _ => "",
                },
                _ => "",
            };
        }
        void RequireSite(EntityHandle owner, string expected, string type = "DeclarationSite")
        {
            var attribute = md.GetCustomAttributes(owner).Single(handle => AttributeName(handle) == type);
            var value = md.GetBlobReader(md.GetCustomAttribute(attribute).Value);
            Check(value.ReadUInt16() == 1 && value.ReadSerializedString() == expected,
                $"{Path.GetFileName(path)}: wrong CLR {type} value or placement for {expected}");
        }

        TypeDefinitionHandle Find(string name) => md.TypeDefinitions.Single(handle =>
        {
            var type = md.GetTypeDefinition(handle);
            return md.GetString(type.Namespace) == Package && md.GetString(type.Name) == name;
        });
        var annotated = Find("AnnotatedDeclaration`1");
        var definition = md.GetTypeDefinition(annotated);
        RequireSite(annotated, "class");
        RequireSite(definition.GetGenericParameters().First(), "class type parameter");
        var ctor = definition.GetMethods().Single(handle => md.GetString(md.GetMethodDefinition(handle).Name) == ".ctor");
        RequireSite(ctor, "constructor");
        RequireSite(md.GetMethodDefinition(ctor).GetParameters().Single(h => md.GetParameter(h).SequenceNumber == 1), "constructor parameter");
        var method = definition.GetMethods().Single(handle => md.GetString(md.GetMethodDefinition(handle).Name) == "get");
        RequireSite(method, "function");
        RequireSite(md.GetMethodDefinition(method).GetGenericParameters().First(), "function type parameter");
        RequireSite(md.GetMethodDefinition(method).GetParameters().Single(h => md.GetParameter(h).SequenceNumber == 1), "function parameter");
        var prop = definition.GetProperties().Single(handle => md.GetString(md.GetPropertyDefinition(handle).Name) == "value");
        RequireSite(prop, "property");
        var fields = definition.GetFields().Where(handle => md.GetCustomAttributes(handle).Any(h => AttributeName(h) == "DeclarationSite"));
        RequireSite(fields.Single(), "field");
        var accessors = md.GetPropertyDefinition(prop).GetAccessors();
        RequireSite(accessors.Getter, "getter");
        RequireSite(accessors.Setter, "setter");
        RequireSite(md.GetMethodDefinition(accessors.Setter).GetParameters().Single(h => md.GetParameter(h).SequenceNumber == 1), "setter parameter");
        RequireSite(Find("ImportedSerialTag"), "from declaration", "SerializationContract");
        var staticField = md.GetTypeDefinition(Find("AnnotationPropertiesKt")).GetFields()
            .Single(handle => md.GetString(md.GetFieldDefinition(handle).Name) == "FIELD_BACKED");
        RequireSite(staticField, "static backing field");
        var enumEntry = md.GetTypeDefinition(Find("AnnotatedEntry")).GetFields()
            .Single(handle => md.GetString(md.GetFieldDefinition(handle).Name) == "MARKED");
        RequireSite(enumEntry, "enum entry");
        Check(!md.GetCustomAttributes(Find("OuterLayout")).Any(handle => AttributeName(handle) == "SourceOnlyLayout"),
            "a SOURCE-retained application leaked into the CLR metadata");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
