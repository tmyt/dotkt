using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Klib.Metadata;

internal static class DeclarationAnnotationInspector
{
    const string Package = "roundtrip.annotationproperties";
    const string MarshalerType = "RoundtripPropertyInterop.NativeAnnotationMarshaler, RoundtripPropertySlot";
    static readonly (string Receiver, string Property, string Value)[] RelocatedSites = [
        ("AnnotationHost", "annotatedStorage", "relocated ordinary storage"),
        ("GenericAnnotationHost", "annotatedStorage", "relocated generic storage"),
        ("AnnotationHost", "annotatedConstStorage", "relocated const storage"),
        ("AnnotationHost", "annotatedLateinitStorage", "relocated lateinit storage"),
    ];
    static IEnumerable<string> RelocatedValues => RelocatedSites.Select(site => site.Value).Append("relocated last storage");

    internal static void Verify(string dll, string reference, string klib, string referenceKlib)
    {
        VerifyPhysical(dll);
        VerifyPhysical(reference);
        VerifyKlib(klib);
        if (referenceKlib != klib) VerifyKlib(referenceKlib);
        VerifyImportedTypeSlots(dll, klib);
        VerifyImportedTypeSlots(reference, referenceKlib);
        VerifyWitnessSite(dll, klib);
        TypeVisibilityMetadataInspector.VerifyNativeInternal(dll, klib);
        TypeVisibilityMetadataInspector.VerifyNativeInternal(reference, referenceKlib);
    }

    internal static void VerifyImportedTypeSlots(string dll, string klib)
    {
        const string local = Package + ".ImportedClrTypeSlots";
        const string attribute = "RoundtripPropertyInterop.NativeClassSlotsAttribute";
        const string iterator = "System.Runtime.CompilerServices.IteratorStateMachineAttribute";
        const string marshal = "System.Runtime.InteropServices.MarshalAsAttribute";
        const string marshaler = "RoundtripPropertyInterop.NativeAnnotationMarshaler";
        using var pe = new PEReader(File.OpenRead(dll));
        var md = pe.GetMetadataReader();
        var owner = md.TypeDefinitions.Single(handle => NativeSignatureReader.NominalLeaf(md, handle).Name == local);
        var definition = md.GetTypeDefinition(owner);
        MethodDefinitionHandle Method(string name) => definition.GetMethods().Single(handle =>
            md.StringComparer.Equals(md.GetMethodDefinition(handle).Name, name));
        BlobReader AttributeBlob(EntityHandle handle, string name)
        {
            var row = md.GetCustomAttributes(handle).Select(md.GetCustomAttribute).Single(item =>
                item.Constructor.Kind == HandleKind.MemberReference &&
                NativeSignatureReader.NominalLeaf(md, md.GetMemberReference((MemberReferenceHandle)item.Constructor).Parent).Name == name);
            return md.GetBlobReader(row.Value);
        }
        var blob = AttributeBlob(owner, attribute);
        Check(blob.ReadUInt16() == 1 && blob.ReadSerializedString() == local && blob.ReadInt32() == 1 && blob.ReadUInt16() == 2 &&
            blob.ReadByte() == 0x53 && blob.ReadByte() == 0x50 && blob.ReadSerializedString() == "Field" &&
            System.Reflection.Metadata.TypeName.Parse(blob.ReadSerializedString()!).FullName == "System.Uri" &&
            blob.ReadByte() == 0x54 && blob.ReadByte() == 0x1d && blob.ReadByte() == 0x50 && blob.ReadSerializedString() == "Types" &&
            blob.ReadInt32() == 2 && blob.ReadSerializedString() == local &&
            System.Reflection.Metadata.TypeName.Parse(blob.ReadSerializedString()!).FullName == "System.Uri" && blob.RemainingBytes == 0,
            "CLR annotation did not emit the selected System.Type constructor, field, and property array operands");

        var fixedOnly = AttributeBlob(Method("fixedOnly"), iterator);
        Check(fixedOnly.ReadUInt16() == 1 && fixedOnly.ReadSerializedString() == local && fixedOnly.ReadUInt16() == 0 &&
            fixedOnly.RemainingBytes == 0, "an annotation with no named members did not retain its fixed Type slot");

        IEnumerable<Parameter> Parameters(string name) => md.GetMethodDefinition(Method(name)).GetParameters()
            .Select(md.GetParameter).Where(row => row.SequenceNumber > 0);
        static string Text(ref BlobReader reader) => reader.ReadUTF8(reader.ReadCompressedInteger());
        string ReadCustomDescriptor(Parameter parameter, string cookie)
        {
            var descriptor = md.GetBlobReader(parameter.GetMarshallingDescriptor());
            Check(descriptor.ReadCompressedInteger() == 0x2c && Text(ref descriptor) == "" && Text(ref descriptor) == "",
                "custom-marshaler descriptor header changed");
            var type = Text(ref descriptor);
            Check(Text(ref descriptor) == cookie && descriptor.RemainingBytes == 0, "custom-marshaler cookie changed");
            return type;
        }
        var managed = Parameters("marshal").ToArray();
        var externalType = System.Reflection.Metadata.TypeName.Parse(ReadCustomDescriptor(managed[0], "type"));
        Check(externalType.FullName == marshaler && externalType.AssemblyName?.Name == "RoundtripPropertySlot",
            "custom-marshaler class literal was not written as an assembly-qualified token");
        var safeArray = md.GetBlobReader(managed[1].GetMarshallingDescriptor());
        Check(safeArray.ReadCompressedInteger() == 0x1d && safeArray.ReadCompressedInteger() == 36 &&
            Text(ref safeArray) == local && safeArray.RemainingBytes == 0,
            "SafeArray subtype token was not written relative to the declaring assembly");
        Check(Parameters("marshalNameWins").All(parameter => ReadCustomDescriptor(parameter, "") == "explicit-name"),
            "explicit MarshalType must win over MarshalTypeRef in either order");

        var attributes = new MetadataAttributes(md);
        var nativeOnly = new[] { Method("fixedOnly"), Method("marshal") }.Select(handle => attributes.DeclarationIdentity(handle)!.Id).ToHashSet();
        var records = SourceRecords(md);
        Check(records.Where(record => record.DeclarationId is { } id && nativeOnly.Contains(id) || record.Classifier is { PackageName: Package,
                    Name: "ImportedClrTypeSlots" }).SelectMany(record => record.Sites).All(site => site.Annotations.Length == 0),
            "recoverable imported Type operands were duplicated in the Kotlin annotation carrier");
        var conflictId = attributes.DeclarationIdentity(Method("marshalNameWins"))!.Id;
        var residuals = records.Where(record => record.DeclarationId == conflictId)
            .SelectMany(record => record.Sites).SelectMany(site => site.NativeExternal ?? [])
            .Where(row => row.Type == marshal).Select(row => row.PseudoResidualArgument).ToArray();
        Check(residuals.Length == 2 && residuals.All(argument =>
                argument is { Name: "MarshalTypeRef", Value: SourceAnnotationValue.ClassValue }),
            "only the losing class literal belongs in the custom-marshaler Kotlin metadata");

        var (fragment, klass) = FindClassInKlib(klib, local);
        string Name(int id) => fragment.Strings.String[id];
        var application = klass.ClassAnnotation.Single(item => Classifier(fragment, item.Id) == attribute);
        Check(application.Argument.Count == 3 && Classifier(fragment, application.Argument[0].Value.ClassId) == local &&
            Name(application.Argument[1].NameId) == "Field" && Classifier(fragment, application.Argument[1].Value.ClassId) == "System.Uri" &&
            Name(application.Argument[2].NameId) == "Types" && application.Argument[2].Value.ArrayElement
                .Select(value => Classifier(fragment, value.ClassId)).SequenceEqual(new[] { local, "System.Uri" }),
            "KLIB did not restore fixed and named Type slots as class literals");
        var fixedCall = klass.Function.Single(item => Name(item.Name) == "fixedOnly").FunctionAnnotation
            .Single(item => Classifier(fragment, item.Id) == iterator);
        Check(Classifier(fragment, fixedCall.Argument.Single().Value.ClassId) == local, "fixed-only class literal did not roundtrip");
        foreach (var name in new[] { "marshal", "marshalNameWins" })
        {
            var function = klass.Function.Single(item => Name(item.Name) == name);
            for (var i = 0; i < function.ValueParameter.Count; i++)
            {
                var restored = function.ValueParameter[i].ParameterAnnotation.Single(item => Classifier(fragment, item.Id) == marshal).Argument;
                var argument = name == "marshal" && i == 1 ? "SafeArrayUserDefinedSubType" : "MarshalTypeRef";
                Check(Classifier(fragment, restored.Single(item => Name(item.NameId) == argument).Value.ClassId) ==
                    (name == "marshal" && i == 0 ? marshaler : local), "KLIB lost a typed marshalling operand");
                if (name == "marshalNameWins")
                    Check(Name(restored.Single(item => Name(item.NameId) == "MarshalType").Value.StringValue) == "explicit-name",
                        "both authored operands must survive despite sharing one CLR storage slot");
            }
        }
    }

    internal static void VerifyWitnessSite(string dll, string klib)
    {
        const string name = "orderedWitnessCheck";
        const string value = "before hidden witnesses";
        using var pe = new PEReader(File.OpenRead(dll));
        var md = pe.GetMetadataReader();
        var method = md.MethodDefinitions.Single(handle => md.GetString(md.GetMethodDefinition(handle).Name) == name);
        var identity = new MetadataAttributes(md).DeclarationIdentity(method)!;
        Check(identity.NullableWitness is [0, 1] && identity.ReflectedWitness is [1], "unexpected hidden witness frame");
        var slots = md.GetMethodDefinition(method).GetParameters().Select(md.GetParameter)
            .Where(parameter => parameter.SequenceNumber > 0).ToArray();
        var source = slots.Single(parameter => parameter.SequenceNumber == 1);
        var attr = source.GetCustomAttributes().Select(md.GetCustomAttribute).Single(row =>
            row.Constructor.Kind == HandleKind.MethodDefinition &&
            NativeSignatureReader.NominalLeaf(md, md.GetMethodDefinition((MethodDefinitionHandle)row.Constructor).GetDeclaringType()).Name ==
                Package + ".DeclarationSite");
        var blob = md.GetBlobReader(attr.Value);
        Check(blob.ReadUInt16() == 1 && blob.ReadSerializedString() == value, "incorrect physical annotation site");
        Check(!SourceRecords(md).Where(record => record.DeclarationId == identity.Id).SelectMany(record => record.Sites)
            .SelectMany(site => site.Annotations).Any(annotation => annotation.Classifier is { PackageName: Package, Name: "DeclarationSite" }),
            "native annotation duplicated in the Kotlin delta");

        using var archive = ZipFile.OpenRead(klib);
        var fragment = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
            .Select(entry => { using var stream = entry.Open(); return PackageFragment.Parser.ParseFrom(stream); })
            .Single(item => item.FqName == "roundtrip.suspendwitness");
        var table = fragment.Strings.String;
        var parameters = fragment.Package.Function.Single(function => table[function.Name] == name).ValueParameter;
        Check(parameters.Count == 2 && table[parameters[0].Name] == "first", "witnesses changed the Kotlin argument list");
        var restored = parameters[0].ParameterAnnotation.Single(a => Classifier(fragment, a.Id) == Package + ".DeclarationSite");
        Check(table[restored.Argument.Single().Value.StringValue] == value, "annotation did not restore to its Kotlin parameter");
    }

    internal static void VerifyLinkedReferences(string dll, string klib)
    {
        const string consumer = "roundtrip.consumer";
        const string site = "LinkedReferenceAnnotationSite";
        using var pe = new PEReader(File.OpenRead(dll));
        var md = pe.GetMetadataReader();
        Check(!SourceRecords(md).Any(record => record.Classifier is { PackageName: consumer, Name: site }),
            "referenced classifier was copied into the source annotation carrier");
        var target = md.TypeDefinitions.Single(handle => NativeSignatureReader.NominalLeaf(md, handle).Name == consumer + "." + site);
        var native = md.GetCustomAttributes(target).Select(md.GetCustomAttribute).Single(attribute =>
            attribute.Constructor.Kind == HandleKind.MethodDefinition &&
            NativeSignatureReader.NominalLeaf(md, md.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType()).Name
                == consumer + ".ReferenceClassTokens");
        var blob = md.GetBlobReader(native.Value);
        Check(blob.ReadUInt16() == 1, "invalid CLR annotation on referenced class tokens");
        for (var i = 0; i < 2; i++)
        {
            Check(blob.ReadByte() == 0x50, "CLR annotation did not retain the boxed type token");
            var token = System.Reflection.Metadata.TypeName.Parse(blob.ReadSerializedString()!);
            Check(token.AssemblyName != null && md.TypeReferences.Any(handle =>
            {
                var (scope, name) = NativeSignatureReader.NominalLeaf(md, handle);
                return name == token.FullName && StringComparer.OrdinalIgnoreCase.Equals(scope, token.AssemblyName.FullName);
            }), "attribute-only referenced type has no CLR dependency edge");
        }
        var (fragment, klass) = FindClassInKlib(klib, consumer + "." + site);
        var annotation = klass.ClassAnnotation.Single(item => Classifier(fragment, item.Id) == consumer + ".ReferenceClassTokens");
        Check(annotation.Argument.Select(argument => Classifier(fragment, argument.Value.ClassId))
            .SequenceEqual(new[] { Package + ".GenericToken", Package + ".GenericTokenOuter.Nested" }),
            "KLIB lost the linked declaration from another assembly");
        var qualified = fragment.QualifiedNames.QualifiedName;
        var nested = qualified[annotation.Argument[1].Value.ClassId];
        Check(nested.Kind == QualifiedNameTable.Types.QualifiedName.Types.Kind.Class &&
            qualified[nested.ParentQualifiedName].Kind == QualifiedNameTable.Types.QualifiedName.Types.Kind.Class,
            "KLIB lost the referenced type's Kotlin enclosing classifier");
    }

    internal static void VerifyModifiedConstructor(string dll, string klib)
    {
        const string owner = "explicitslotprobe.ModifiedAnnotationSite";
        const string attribute = "PropertySlots.ModifiedConstructorAttribute";
        using var pe = new PEReader(File.OpenRead(dll));
        var md = pe.GetMetadataReader();
        var type = md.TypeDefinitions.Single(handle => NativeSignatureReader.NominalLeaf(md, handle).Name == owner);
        var row = md.GetCustomAttributes(type).Select(md.GetCustomAttribute).Single(item =>
            item.Constructor.Kind == HandleKind.MemberReference &&
            NativeSignatureReader.NominalLeaf(md, md.GetMemberReference((MemberReferenceHandle)item.Constructor).Parent).Name == attribute);
        var signature = NativeSignatureReader.Declaration(md, row.Constructor);
        Check(signature.ParameterTypes is [TypeNode.Mod { Req: false, M: TypeNode.Fqn { Name: "PropertySlots.ConstructorModifier" } }] &&
            md.GetBlobBytes(row.Value).AsSpan().SequenceEqual(new byte[] { 1, 0, 42, 0, 0, 0, 0, 0 }),
            "CLR CustomAttribute lost the selected constructor or its fixed value");
        var site = SourceRecords(md).Single(record => record.Classifier is {
            PackageName: "explicitslotprobe", Name: "ModifiedAnnotationSite"
        }).Sites.Single();
        Check(site is { NativeOrder: [-2], Annotations.Length: 0, NativeExternal: [{ Type: attribute, Occurrence: 0 }] },
            "custom-modified CLR argument was copied to Kotlin metadata");
        var (fragment, klass) = FindClassInKlib(klib, owner);
        var argument = klass.ClassAnnotation.Single(item => Classifier(fragment, item.Id) == attribute).Argument.Single();
        Check(fragment.Strings.String[argument.NameId] == "value" && argument.Value.IntValue == 42,
            "KLIB did not read the argument name and value from the selected CLR constructor");
    }

    private static (PackageFragment Fragment, Class Class) FindClassInKlib(string klib, string name)
    {
        using var zip = ZipFile.OpenRead(klib);
        return zip.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
            .Select(entry => { using var stream = entry.Open(); return PackageFragment.Parser.ParseFrom(stream); })
            .SelectMany(fragment => fragment.Class.Select(klass => (fragment, klass)))
            .Single(item => Classifier(item.fragment, item.klass.FqName) == name);
    }

    private static string Classifier(PackageFragment fragment, int id)
    {
        var path = new Stack<string>();
        for (var index = id; index >= 0;)
        {
            var part = fragment.QualifiedNames.QualifiedName[index];
            path.Push(fragment.Strings.String[part.ShortName]);
            index = part.ParentQualifiedName;
        }
        return string.Join('.', path);
    }

    internal static SourceDeclarationAnnotations[] SourceRecords(MetadataReader md) => md.GetAssemblyDefinition().GetCustomAttributes()
        .Select(md.GetCustomAttribute)
        .Where(row => row.Constructor.Kind == HandleKind.MethodDefinition &&
            NativeSignatureReader.NominalLeaf(md, md.GetMethodDefinition((MethodDefinitionHandle)row.Constructor).GetDeclaringType()).Name ==
                "DotKt.Runtime.CompilerServices.KotlinSourceAnnotationsAttribute")
        .Select(row =>
        {
            var blob = md.GetBlobReader(row.Value);
            Check(blob.ReadUInt16() == 1, "invalid source annotation carrier");
            var codec = blob.ReadSerializedString()!;
            var content = blob.ReadBytes(blob.ReadInt32());
            return BirCarrier.DecodeBody(codec, content,
                SourceMetadataJson.ReadDeclarationAnnotations, SourceMetadataMessagePack.ReadDeclarationAnnotations);
        }).ToArray();

    private static void VerifyKlib(string klib)
    {
        using var zip = ZipFile.OpenRead(klib);
        var fragments = zip.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
            .Select(entry => { using var stream = entry.Open(); return PackageFragment.Parser.ParseFrom(stream); }).ToArray();
        string Name(PackageFragment fragment, int id) => fragment.Strings.String[id];
        (PackageFragment Fragment, Class Class) ClassInKlib(string shortName) =>
            fragments.SelectMany(fragment => fragment.Class.Select(klass => (Fragment: fragment, Class: klass)))
                .Single(item => Classifier(item.Fragment, item.Class.FqName) == Package + "." + shortName);
        void RequireSite(PackageFragment fragment, IEnumerable<Annotation> annotations, string expected, string type = "DeclarationSite")
        {
            var annotation = annotations.Single(item => Classifier(fragment, item.Id) == Package + "." + type);
            var value = Name(fragment, annotation.Argument.Single().Value.StringValue);
            Check(value == expected, $"expected {expected} on {type}, got {value}");
        }

        const int hasDefault = 1 << 1;
        var labelParameters = ClassInKlib("ImportedLabel").Class.Constructor.Single().ValueParameter;
        Check(labelParameters.Count == 2 && labelParameters.All(parameter => (parameter.Flags & hasDefault) != 0),
            "KLIB lost native constructor default availability");
        var extension = fragments.SelectMany(fragment => fragment.Package?.Function
            .Where(function => Name(fragment, function.Name) == "defaultMetadata") ?? []).Single();
        Check(extension.ValueParameter.Count == 5 && extension.ValueParameter.All(parameter => (parameter.Flags & hasDefault) != 0),
            "KLIB lost a native or source-expression default");

        var (fragment, klass) = ClassInKlib("AnnotatedDeclaration");
        var (nativeFragment, nativeClass) = ClassInKlib("NativeAnnotationSite");
        Check(nativeClass.ClassAnnotation.Where(annotation => Classifier(nativeFragment, annotation.Id) == Package + ".DeclarationSite")
            .Select(annotation => Name(nativeFragment, annotation.Argument.Single().Value.StringValue))
            .SequenceEqual(new[] { "first native class", "second native class" }), "KLIB changed native repeatable annotation order");
        var (markerFragment, marker) = ClassInKlib("PreviewMarker");
        var markers = marker.ClassAnnotation.Select(annotation => Classifier(markerFragment, annotation.Id)).ToArray();
        Check(markers.Count(name => name == "kotlin.annotation.Target") == 1 &&
            markers.Count(name => name == "kotlin.RequiresOptIn") == 1,
            "native and source-only applications must not duplicate projected annotation markers");
        RequireSite(markerFragment, marker.ClassAnnotation, "preview marker");
        var (arrayFragment, arrayClass) = ClassInKlib("NativeArrayAnnotationSite");
        var array = arrayClass.ClassAnnotation.Single(annotation => Classifier(arrayFragment, annotation.Id) == Package + ".ImportedArrays");
        Check(Name(arrayFragment, array.Argument.Single(arg => Name(arrayFragment, arg.NameId) == "names")
            .Value.ArrayElement.Single().StringValue) == "native array", "KLIB lost a native string-array argument");
        Check(array.Argument.Single(arg => Name(arrayFragment, arg.NameId) == "counts").Value.ArrayElement
            .Select(element => element.IntValue).SequenceEqual(new long[] { 7, 9 }), "KLIB lost native int-array arguments");
        var (choiceFragment, choiceClass) = ClassInKlib("NativeEnumAnnotationSite");
        var choices = choiceClass.ClassAnnotation.Single(annotation =>
            Classifier(choiceFragment, annotation.Id) == Package + ".ImportedChoices");
        var single = choices.Argument.Single(arg => Name(choiceFragment, arg.NameId) == "single").Value;
        var many = choices.Argument.Single(arg => Name(choiceFragment, arg.NameId) == "many").Value.ArrayElement;
        Check(new[] { single }.Concat(many).All(value => Classifier(choiceFragment, value.ClassId) == Package + ".AnnotationChoice") &&
            Name(choiceFragment, single.EnumValueId) == "SECOND" &&
            many.Select(value => Name(choiceFragment, value.EnumValueId)).SequenceEqual(new[] { "FIRST", "SECOND" }),
            "KLIB lost native enum arguments or their classifier");
        var (otherFragment, otherClass) = fragments.SelectMany(f => f.Class.Select(c => (f, c))).Single(item =>
            Classifier(item.f, item.c.FqName) == "roundtrip.annotationotherpackage.OtherPackageAnnotationSite");
        var otherChoices = otherClass.ClassAnnotation.Single(annotation =>
            Classifier(otherFragment, annotation.Id) == Package + ".ImportedChoices");
        Check(Name(otherFragment, otherChoices.Argument.Single(arg => Name(otherFragment, arg.NameId) == "single").Value.EnumValueId)
            == "FIRST", "KLIB lost shared enum annotation data in the second package");
        var (classTokenFragment, classTokenClass) = ClassInKlib("NativeClassTokenAnnotationSite");
        var classTokens = classTokenClass.ClassAnnotation.Single(annotation =>
            Classifier(classTokenFragment, annotation.Id) == Package + ".ImportedClassTokens");
        var singleToken = classTokens.Argument.Single(arg => Name(classTokenFragment, arg.NameId) == "single").Value;
        var multipleTokens = classTokens.Argument.Single(arg => Name(classTokenFragment, arg.NameId) == "many").Value.ArrayElement;
        Check(Classifier(classTokenFragment, singleToken.ClassId) == Package + ".NestedAnnotationOwner.NestedTarget" &&
            multipleTokens.Select(value => (Classifier(classTokenFragment, value.ClassId), value.ArrayDimensionCount))
                .SequenceEqual(new[] { (Package + ".AnnotationChoice", 0), ("kotlin.String", 0),
                    (Package + ".NestedAnnotationOwner.NestedTarget", 1), ("kotlin.IntArray", 0),
                    (Package + ".GenericToken", 0), (Package + ".GenericTokenOuter.Nested", 0),
                    (Package + ".GenericTokenOuter.Captured", 0) }),
            "KLIB lost native class tokens or their declaring type identity");
        var (unlinkedFragment, unlinkedClass) = ClassInKlib("UnlinkedClassTokenAnnotationSite");
        var unlinked = unlinkedClass.ClassAnnotation.Single(annotation =>
            Classifier(unlinkedFragment, annotation.Id) == Package + ".ImportedClassTokens");
        Check(Classifier(unlinkedFragment, unlinked.Argument.Single(arg => Name(unlinkedFragment, arg.NameId) == "single").Value.ClassId)
                == "kotlin.collections.List" &&
            unlinked.Argument.Single(arg => Name(unlinkedFragment, arg.NameId) == "many").Value.ArrayElement
                .Select(value => Classifier(unlinkedFragment, value.ClassId))
                .SequenceEqual(new[] { "System.Collections.Generic.List", "InheritedGenericOwners.GenericBridge" }),
            "KLIB lost source class literals whose CLR tokens lack a declaration link");
        var (externalTokenFragment, externalTokenClass) = ClassInKlib("ExternalClassTokenAnnotationSite");
        var externalTokens = externalTokenClass.ClassAnnotation.Single(annotation =>
            Classifier(externalTokenFragment, annotation.Id) == Package + ".ImportedClassTokens");
        var externalSingle = externalTokens.Argument.Single(arg => Name(externalTokenFragment, arg.NameId) == "single").Value;
        var externalMany = externalTokens.Argument.Single(arg => Name(externalTokenFragment, arg.NameId) == "many").Value.ArrayElement;
        Check(Classifier(externalTokenFragment, externalSingle.ClassId) == "System.Globalization.CultureInfo" &&
            externalMany.Select(value => (Classifier(externalTokenFragment, value.ClassId), value.ArrayDimensionCount))
                .SequenceEqual(new[] { ("System.Environment.SpecialFolder", 0), ("System.Uri", 1) }),
            "KLIB lost an assembly-scoped nominal class token or its nesting/array shape");
        var (externalFragment, externalClass) = ClassInKlib("ExternalAnnotationSite");
        var external = externalClass.ClassAnnotation.Where(annotation => Classifier(externalFragment, annotation.Id) is
            Package + ".DeclarationSite" or "System.CLSCompliantAttribute" or "System.ObsoleteAttribute").ToArray();
        Check(external is [var first, var compliance, var obsolete, var last] &&
            Name(externalFragment, first.Argument.Single().Value.StringValue) == "before external" &&
            Classifier(externalFragment, compliance.Id) == "System.CLSCompliantAttribute" &&
            Name(externalFragment, compliance.Argument.Single().NameId) == "isCompliant" &&
            compliance.Argument.Single().Value.IntValue == 1 &&
            Classifier(externalFragment, obsolete.Id) == "System.ObsoleteAttribute" &&
            Name(externalFragment, obsolete.Argument.Single().NameId) == "DiagnosticId" &&
            Name(externalFragment, obsolete.Argument.Single().Value.StringValue) == "ANNOTATION0001" &&
            Name(externalFragment, last.Argument.Single().Value.StringValue) == "after external",
            "KLIB lost the CLR constructor or named attribute argument, or changed annotation order");
        const string nativeArguments = "RoundtripPropertyInterop.NativeAnnotationArgumentsAttribute";
        void CheckVector(string target, long[] expected)
        {
            var (vectorFragment, vectorClass) = ClassInKlib(target);
            var application = vectorClass.ClassAnnotation.Single(annotation =>
                Classifier(vectorFragment, annotation.Id) == nativeArguments);
            Check(Name(vectorFragment, application.Argument.Single(arg =>
                    Name(vectorFragment, arg.NameId) == "choice").Value.EnumValueId) == "Unique" &&
                application.Argument.Single(arg => Name(vectorFragment, arg.NameId) == "Bytes").Value.ArrayElement
                    .Select(value => value.IntValue).SequenceEqual(expected),
                "KLIB lost an empty/single-byte named vector");
        }
        CheckVector("NativeNamedEmptyArrayAnnotationSite", []);
        CheckVector("NativeNamedSingleByteAnnotationSite", [7]);
        CheckVector("ReversedNativeNamedAnnotationSite", [7]);
        var (namedEnumFragment, namedEnumClass) = ClassInKlib("NativeNamedEnumAnnotationSite");
        var enumArgs = namedEnumClass.ClassAnnotation.Single(item => Classifier(namedEnumFragment, item.Id) == nativeArguments).Argument;
        Check(Name(namedEnumFragment, enumArgs.Single(arg => Name(namedEnumFragment, arg.NameId) == "Mode").Value.EnumValueId) == "Other" &&
            enumArgs.Single(arg => Name(namedEnumFragment, arg.NameId) == "Modes").Value.ArrayElement
                .Select(value => Name(namedEnumFragment, value.EnumValueId)).SequenceEqual(new[] { "Unique", "Other" }),
            "KLIB did not retain the selected derived named enum and scoped enum vector");
        var (orderFragment, orderClass) = ClassInKlib("ReversedNativeNamedAnnotationSite");
        Check(orderClass.ClassAnnotation.Single(item => Classifier(orderFragment, item.Id) == nativeArguments)
            .Argument.Select(arg => Name(orderFragment, arg.NameId)).SequenceEqual(new[] { "Bytes", "choice" }),
            "KLIB lost reordered external annotation operands");
        var (orderedFragment, orderedClass) = ClassInKlib("ReversedLocalAnnotationSite");
        var ordered = orderedClass.ClassAnnotation.Where(item => Classifier(orderedFragment, item.Id) == Package + ".OrderedOperands")
            .SelectMany(item => item.Argument.Select(arg => (Name(orderedFragment, arg.NameId), arg.Value.IntValue)));
        var rotatedOperands = new[] { ("third", 30L), ("first", 10L), ("second", 20L) };
        Check(ordered.SequenceEqual(rotatedOperands.Concat(new[] { ("first", 40L), ("second", 50L), ("third", 60L) })),
            "KLIB lost local argument order or repeatable annotation order");
        var (orderedMethodFragment, orderedMethod) = fragments.SelectMany(f => f.Package.Function.Select(fn => (f, fn)))
            .Single(item => Name(item.f, item.fn.Name) == "reorderedAnnotationOperands");
        var mixedOperands = orderedMethod.FunctionAnnotation.Where(item => Classifier(orderedMethodFragment, item.Id) is
            Package + ".ImportedTypes" or Package + ".OrderedOperands").ToArray();
        Check(mixedOperands is [var sourceOperand, var reorderedOperand] &&
            Classifier(orderedMethodFragment, sourceOperand.Id) == Package + ".ImportedTypes" &&
            Name(orderedMethodFragment, sourceOperand.Argument.Single(arg => Name(orderedMethodFragment, arg.NameId) == "nested")
                .Value.Annotation.Argument.Single(arg => Name(orderedMethodFragment, arg.NameId) == "value").Value.StringValue) ==
                "source operand before native row" &&
            Classifier(orderedMethodFragment, reorderedOperand.Id) == Package + ".OrderedOperands" &&
            reorderedOperand.Argument.Select(arg => (Name(orderedMethodFragment, arg.NameId), arg.Value.IntValue)).SequenceEqual(rotatedOperands),
            "KLIB did not restore the source operand order on an exact MethodDef");
        var (eventFragment, eventFunction) = fragments.SelectMany(f => f.Package.Function.Select(fn => (f, fn)))
            .Single(item => Name(item.f, item.fn.Name) == "namedEnumAnnotation");
        var eventAnnotation = eventFunction.FunctionAnnotation.Single(annotation =>
            Classifier(eventFragment, annotation.Id) == "System.Diagnostics.Tracing.EventAttribute");
        var level = eventAnnotation.Argument.Single(argument => Name(eventFragment, argument.NameId) == "Level").Value;
        Check(Classifier(eventFragment, level.ClassId) == "System.Diagnostics.Tracing.EventLevel" &&
            Name(eventFragment, level.EnumValueId) == "Warning", "KLIB lost the named CLR enum value");
        var (pseudoFragment, pseudoClass) = ClassInKlib("NativePseudoSite");
        Annotation Pseudo(IEnumerable<Annotation> annotations, string name) =>
            annotations.Single(annotation => Classifier(pseudoFragment, annotation.Id) == name);
        Pseudo(pseudoClass.ClassAnnotation, "System.SerializableAttribute");
        var pseudoProperty = pseudoClass.Property.Single(item => Name(pseudoFragment, item.Name) == "data");
        var pseudoField = pseudoProperty.PropertyBackingFieldAnnotation;
        Pseudo(pseudoProperty.PropertyGetterAnnotation, "System.Runtime.CompilerServices.SpecialNameAttribute");
        Pseudo(pseudoField, "System.NonSerializedAttribute");
        Check(Pseudo(pseudoField, "System.Runtime.InteropServices.FieldOffsetAttribute").Argument.Single().Value.IntValue == 4,
            "an offset not emitted into a FieldLayout row was not retained as a source fact");
        var pseudoMethod = pseudoClass.Function.Single(item => Name(pseudoFragment, item.Name) == "annotate");
        Check(Pseudo(pseudoMethod.FunctionAnnotation, "System.Runtime.CompilerServices.MethodImplAttribute").Argument.Count == 0,
            "KLIB did not preserve the parameterless MethodImpl application");
        var pseudoParameter = pseudoMethod.ValueParameter.Single();
        Pseudo(pseudoParameter.ParameterAnnotation, "System.Runtime.InteropServices.InAttribute");
        var marshal = Pseudo(pseudoParameter.ParameterAnnotation, "System.Runtime.InteropServices.MarshalAsAttribute")
            .Argument.Single().Value;
        Check(Classifier(pseudoFragment, marshal.ClassId) == "System.Runtime.InteropServices.UnmanagedType" &&
            Name(pseudoFragment, marshal.EnumValueId) == "LPWStr", "KLIB lost the CLR marshalling descriptor");
        var arrayParameter = pseudoClass.Function.Single(item => Name(pseudoFragment, item.Name) == "annotateArray").ValueParameter.Single();
        Check(Name(pseudoFragment, Pseudo(arrayParameter.ParameterAnnotation, "System.Runtime.InteropServices.MarshalAsAttribute")
            .Argument.Single().Value.EnumValueId) == "LPArray", "default descriptor operands became source marshalling arguments");
        var sizedParameters = pseudoClass.Function.Single(item => Name(pseudoFragment, item.Name) == "annotateSizedArray").ValueParameter;
        var sized = Pseudo(sizedParameters[0].ParameterAnnotation, "System.Runtime.InteropServices.MarshalAsAttribute").Argument;
        var fixedSize = Pseudo(sizedParameters[2].ParameterAnnotation, "System.Runtime.InteropServices.MarshalAsAttribute").Argument;
        Check(sized.Count == 4 && Name(pseudoFragment, sized[1].NameId) == "ArraySubType" &&
            Name(pseudoFragment, sized[1].Value.EnumValueId) == "U1" &&
            Name(pseudoFragment, sized[2].NameId) == "SizeConst" && sized[2].Value.IntValue == 4 &&
            Name(pseudoFragment, sized[3].NameId) == "SizeParamIndex" && sized[3].Value.IntValue == 1,
            "named marshalling arguments did not survive via the descriptor");
        Check(fixedSize.Count == 2 && Name(pseudoFragment, fixedSize[1].NameId) == "SizeConst" && fixedSize[1].Value.IntValue == 4,
            "default descriptor operands were restored as explicit named arguments");
        void CheckCustomMarshal(IEnumerable<Annotation> annotations, string? cookie, params string[] names)
        {
            var arguments = Pseudo(annotations, "System.Runtime.InteropServices.MarshalAsAttribute").Argument;
            Check(arguments.Select(argument => Name(pseudoFragment, argument.NameId)).SequenceEqual(names) &&
                Name(pseudoFragment, arguments.Single(argument => Name(pseudoFragment, argument.NameId) == "unmanagedType")
                    .Value.EnumValueId) == "CustomMarshaler" &&
                Name(pseudoFragment, arguments.Single(argument => Name(pseudoFragment, argument.NameId) == "MarshalType")
                    .Value.StringValue) == MarshalerType &&
                (cookie == null || Name(pseudoFragment, arguments.Single(argument =>
                    Name(pseudoFragment, argument.NameId) == "MarshalCookie").Value.StringValue) == cookie),
                "KLIB lost a custom-marshaler operand, its explicit presence, or its source order");
        }
        var customProperty = pseudoClass.Property.Single(item => Name(pseudoFragment, item.Name) == "customStorage");
        CheckCustomMarshal(customProperty.PropertyBackingFieldAnnotation, "記号🙂", "unmanagedType", "MarshalType", "MarshalCookie");
        var customParameters = pseudoClass.Function.Single(item => Name(pseudoFragment, item.Name) == "annotateCustomMarshaler").ValueParameter;
        CheckCustomMarshal(customParameters[0].ParameterAnnotation, null, "unmanagedType", "MarshalType");
        CheckCustomMarshal(customParameters[1].ParameterAnnotation, "", "MarshalCookie", "unmanagedType", "MarshalType");
        var (importFragment, import) = fragments.SelectMany(f => f.Package.Function.Select(fn => (f, fn)))
            .Single(item => Name(item.f, item.fn.Name) == "nativePseudoImport");
        Check(import.FunctionAnnotation.Any(annotation => Classifier(importFragment, annotation.Id) ==
            "System.Runtime.InteropServices.DllImportAttribute") &&
            import.ValueParameter.Single().ParameterAnnotation.Any(annotation => Classifier(importFragment, annotation.Id) ==
                "System.Runtime.InteropServices.MarshalAsAttribute"), "P/Invoke descriptor and native parameter readback did not compose");
        var (mixedFragment, mixedClass) = ClassInKlib("MixedAnnotationSite");
        var mixed = mixedClass.ClassAnnotation.Where(annotation => Classifier(mixedFragment, annotation.Id) is
            Package + ".DeclarationSite" or Package + ".ImportedTypes").ToArray();
        Check(mixed is [var before, var residual, var after] &&
            Name(mixedFragment, before.Argument.Single().Value.StringValue) == "before source-only" &&
            Classifier(mixedFragment, residual.Id) == Package + ".ImportedTypes" &&
            Name(mixedFragment, residual.Argument.Single(arg => Name(mixedFragment, arg.NameId) == "nested")
                .Value.Annotation.Argument.Single(arg => Name(mixedFragment, arg.NameId) == "value").Value.StringValue) == "mixed nested" &&
            Name(mixedFragment, after.Argument.Single().Value.StringValue) == "after source-only",
            "KLIB lost the original order or the source-only value of a mixed annotation site");
        var (nestedFragment, nestedClass) = ClassInKlib("NestedAnnotationOwner.NestedTarget");
        RequireSite(nestedFragment, nestedClass.ClassAnnotation, "on nested class", "NestedAnnotationOwner.Tag");
        var (nestedGenericFragment, nestedGenericClass) = ClassInKlib("NestedGenericAnnotationOwner.NestedGenericTarget");
        RequireSite(nestedGenericFragment, nestedGenericClass.TypeParameter.Single().TypeParameterAnnotation, "nested own type parameter");
        RequireSite(fragment, klass.ClassAnnotation, "class");
        RequireSite(fragment, klass.TypeParameter.Single().TypeParameterAnnotation, "class type parameter");
        var constructor = klass.Constructor.Single();
        RequireSite(fragment, constructor.ConstructorAnnotation, "constructor");
        RequireSite(fragment, constructor.ValueParameter.Single().ParameterAnnotation, "constructor parameter");
        var method = klass.Function.Single(function => Name(fragment, function.Name) == "get");
        RequireSite(fragment, method.FunctionAnnotation, "function");
        RequireSite(fragment, method.TypeParameter.Single().TypeParameterAnnotation, "function type parameter");
        RequireSite(fragment, method.ValueParameter.Single().ParameterAnnotation, "function parameter");
        var (extensionFragment, annotatedExtension) = fragments.SelectMany(f => f.Package.Function.Select(fn => (f, fn)))
            .Single(item => Name(item.f, item.fn.Name) == "annotatedExtension");
        RequireSite(extensionFragment, annotatedExtension.FunctionExtensionReceiverAnnotation, "extension receiver");
        RequireSite(extensionFragment, annotatedExtension.ContextParameter.Single().ParameterAnnotation, "context parameter");
        var property = klass.Property.Single(p => Name(fragment, p.Name) == "value");
        RequireSite(fragment, property.PropertyAnnotation, "property");
        RequireSite(fragment, property.PropertyBackingFieldAnnotation, "field");
        RequireSite(fragment, property.PropertyGetterAnnotation, "getter");
        RequireSite(fragment, property.PropertySetterAnnotation, "setter");
        RequireSite(fragment, property.SetterValueParameter.ParameterAnnotation, "setter parameter");
        var delegated = klass.Property.Single(p => Name(fragment, p.Name) == "delegated");
        RequireSite(fragment, delegated.PropertyDelegatedFieldAnnotation, "delegated field");
        foreach (var (receiver, name, value) in RelocatedSites)
        {
            var (owner, restored) = fragments.SelectMany(f => f.Package.Property.Select(p => (f, p)))
                .Single(item => Name(item.f, item.p.Name) == name && item.p.ReceiverType is { HasClassName: true } type &&
                    Classifier(item.f, type.ClassName) == Package + "." + receiver);
            var annotations = restored.PropertyBackingFieldAnnotation;
            if (value != "relocated ordinary storage")
                RequireSite(owner, annotations, value);
            else
            {
                Check(annotations is [var storageFirst, var storageResidual, var storageExternal, var storageLast] &&
                    new[] { storageFirst, storageLast }.All(annotation => Classifier(owner, annotation.Id) == Package + ".DeclarationSite") &&
                    Name(owner, storageFirst.Argument.Single().Value.StringValue) == value &&
                    Classifier(owner, storageResidual.Id) == Package + ".ImportedTypes" &&
                    Name(owner, storageResidual.Argument.Single(argument => Name(owner, argument.NameId) == "nested")
                        .Value.Annotation.Argument.Single(argument => Name(owner, argument.NameId) == "value")
                        .Value.StringValue) == "relocated source-only value" &&
                    Classifier(owner, storageExternal.Id) == "System.Diagnostics.DebuggerBrowsableAttribute" &&
                    Name(owner, storageExternal.Argument.Single().Value.EnumValueId) == "Never" &&
                    Name(owner, storageLast.Argument.Single().Value.StringValue) == "relocated last storage",
                    "KLIB lost mixed relocated field annotations or changed their source order");
            }
            if (name == "annotatedConstStorage")
                Check((restored.Flags & (1 << 11)) != 0 && restored.CompileTimeValue?.IntValue == 23,
                    "restoring native annotations lost the const storage fact");
            if (name == "annotatedLateinitStorage")
                Check((restored.Flags & (1 << 12)) != 0, "restoring native annotations lost the lateinit storage fact");
        }
        var (tagFragment, tag) = ClassInKlib("ImportedSerialTag");
        RequireSite(tagFragment, tag.ClassAnnotation, "from declaration", "SerializationContract");
        var (enumFragment, enumClass) = ClassInKlib("AnnotatedEntry");
        var entry = enumClass.EnumEntry.Single(entry => Name(enumFragment, entry.Name) == "MARKED");
        RequireSite(enumFragment, entry.EnumEntryAnnotation, "enum entry");
        var (fieldFragment, field) = fragments.SelectMany(f => f.Package.Property.Select(p => (f, p)))
            .Single(item => Name(item.f, item.p.Name) == "FIELD_BACKED");
        RequireSite(fieldFragment, field.PropertyAnnotation, "field-backed property");
        RequireSite(fieldFragment, field.PropertyBackingFieldAnnotation, "static backing field");
        var browse = field.PropertyBackingFieldAnnotation.Single(annotation =>
            Classifier(fieldFragment, annotation.Id) == "System.Diagnostics.DebuggerBrowsableAttribute");
        Check(Classifier(fieldFragment, browse.Argument.Single().Value.ClassId) == "System.Diagnostics.DebuggerBrowsableState" &&
            Name(fieldFragment, browse.Argument.Single().Value.EnumValueId) == "Never", "external CLR enum argument was not restored");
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
        var sourceBox = md.TypeDefinitions.Single(handle =>
            NativeSignatureReader.NominalLeaf(md, handle).Name.StartsWith("roundtrip.sourcemethodname.SourceMethodBox`", StringComparison.Ordinal));
        var carrierBox = md.TypeDefinitions.Single(handle =>
            NativeSignatureReader.NominalLeaf(md, handle).Name == "roundtrip.sourcemethodname.SourceMethodBox$star");
        var attributes = new MetadataAttributes(md);
        foreach (var (physical, source) in new[] { ("same", "same"), ("ClrDifferent", "aliased") })
        {
            var original = md.GetTypeDefinition(sourceBox).GetMethods()
                .Single(method => md.GetString(md.GetMethodDefinition(method).Name) == physical);
            var id = attributes.DeclarationIdentity(original)!.Id;
            var link = md.GetTypeDefinition(carrierBox).GetMethods()
                .Single(method => attributes.Member(method)?.Origin?.SourceDeclaration == id);
            var name = md.GetString(md.GetMethodDefinition(link).Name);
            var (codec, content) = attributes.CarrierPayloads(link, MemberMetadataCodec.AttributeName).Single();
            var identity = attributes.DeclarationIdentity(link);
            var arity = identity?.NullableFrame?.SourceArity ?? md.GetMethodDefinition(link).GetGenericParameters().Count;
            var origin = MemberMetadataCodec.Decode(codec, content, MemberMetadataTarget.Method, arity, attributes.PhysicalMemberFrame(link)).Origin!;
            Check(source == physical
                ? name == source && origin.Name is null && !origin.UseOwnName
                : name != source && origin.ResolveName(name, identity) == source,
                $"{Path.GetFileName(path)}: incorrect source name delta for {source}");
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

        Parameter[] Parameters(string owner, string method) => md.GetTypeDefinition(Find(owner)).GetMethods()
            .Select(md.GetMethodDefinition).Single(row => md.GetString(row.Name) == method)
            .GetParameters().Select(md.GetParameter).Where(row => row.SequenceNumber != 0).ToArray();
        void RequireDefault(Parameter parameter, ConstantTypeCode kind, object? expected)
        {
            var handle = parameter.GetDefaultValue();
            Check(!handle.IsNil && !parameter.GetCustomAttributes().Any(row => AttributeName(row) == "KotlinDefaultAttribute"),
                $"{Path.GetFileName(path)}: native default on {md.GetString(parameter.Name)} must have only a CLR Constant");
            var constant = md.GetConstant(handle);
            Check(constant.TypeCode == kind && Equals(md.GetBlobReader(constant.Value).ReadConstant(kind), expected),
                $"{Path.GetFileName(path)}: wrong CLR default on {md.GetString(parameter.Name)}");
        }
        var ctorDefaults = Parameters("ImportedLabel", ".ctor");
        RequireDefault(ctorDefaults[0], ConstantTypeCode.String, "default");
        RequireDefault(ctorDefaults[1], ConstantTypeCode.Int32, 11);
        var extensionDefaults = Parameters("AnnotationPropertiesKt", "defaultMetadata");
        Check(extensionDefaults.Length == 6 && extensionDefaults[0].GetDefaultValue().IsNil,
            "the CLR receiver is not a defaulted Kotlin parameter");
        RequireDefault(extensionDefaults[1], ConstantTypeCode.String, "tag");
        RequireDefault(extensionDefaults[2], ConstantTypeCode.Single, 1.25f);
        RequireDefault(extensionDefaults[3], ConstantTypeCode.NullReference, null);
        RequireDefault(extensionDefaults[4], ConstantTypeCode.Int32, 1);
        Check(extensionDefaults[5].GetDefaultValue().IsNil &&
            extensionDefaults[5].GetCustomAttributes().Count(row => AttributeName(row) == "KotlinDefaultAttribute") == 1,
            "an expression referring to another argument must keep its Kotlin default");

        var annotated = Find("AnnotatedDeclaration`1");
        var definition = md.GetTypeDefinition(annotated);
        var annotatedExtension = md.GetTypeDefinition(Find("AnnotationPropertiesKt")).GetMethods()
            .Select(md.GetMethodDefinition).Single(method => md.StringComparer.Equals(method.Name, "annotatedExtension"));
        var slots = new MetadataAttributes(md);
        foreach (var (role, expected) in new[] {
            (DeclarationSlotRole.ExtensionReceiver, "extension receiver"), (DeclarationSlotRole.ContextParameter, "context parameter"),
        })
        {
            var parameter = md.GetParameter(annotatedExtension.GetParameters().Single(handle => slots.SlotRole(handle) == role));
            var attribute = parameter.GetCustomAttributes().Single(handle => AttributeName(handle) == "DeclarationSite");
            var value = md.GetBlobReader(md.GetCustomAttribute(attribute).Value);
            Check(value.ReadUInt16() == 1 && value.ReadSerializedString() == expected,
                "CLR annotated parameter lost its Kotlin site: " + expected);
        }
        var repeats = md.GetCustomAttributes(Find("NativeAnnotationSite")).Where(row => AttributeName(row) == "DeclarationSite")
            .Select(row =>
            {
                var value = md.GetBlobReader(md.GetCustomAttribute(row).Value);
                Check(value.ReadUInt16() == 1, "invalid CLR annotation");
                return value.ReadSerializedString();
            });
        Check(repeats.SequenceEqual(new[] { "first native class", "second native class" }), "CLR changed repeatable annotation order");
        var arrayRow = md.GetCustomAttributes(Find("NativeArrayAnnotationSite")).Single(row => AttributeName(row) == "ImportedArrays");
        var array = md.GetBlobReader(md.GetCustomAttribute(arrayRow).Value);
        Check(array.ReadUInt16() == 1 && array.ReadInt32() == 1 && array.ReadSerializedString() == "native array" &&
            array.ReadInt32() == 2 && array.ReadInt32() == 7 && array.ReadInt32() == 9 && array.ReadUInt16() == 0,
            "CLR custom attribute lost its array arguments");
        var choiceRow = md.GetCustomAttributes(Find("NativeEnumAnnotationSite")).Single(row => AttributeName(row) == "ImportedChoices");
        var choice = md.GetBlobReader(md.GetCustomAttribute(choiceRow).Value);
        Check(choice.ReadUInt16() == 1 && choice.ReadInt32() == 1 && choice.ReadInt32() == 2 &&
            choice.ReadInt32() == 0 && choice.ReadInt32() == 1 && choice.ReadUInt16() == 0,
            "CLR custom attribute lost its scalar or array enum arguments");
        var classTokenRow = md.GetCustomAttributes(Find("NativeClassTokenAnnotationSite"))
            .Single(row => AttributeName(row) == "ImportedClassTokens");
        var classToken = md.GetBlobReader(md.GetCustomAttribute(classTokenRow).Value);
        Check(classToken.ReadUInt16() == 1 && classToken.ReadByte() == 0x50 &&
            classToken.ReadSerializedString() == Package + ".NestedAnnotationOwner+NestedTarget" &&
            classToken.ReadInt32() == 7 && classToken.ReadByte() == 0x50 &&
            classToken.ReadSerializedString() == Package + ".AnnotationChoice" && classToken.ReadByte() == 0x50 &&
            classToken.ReadSerializedString()?.StartsWith("System.String, ", StringComparison.Ordinal) == true &&
            classToken.ReadByte() == 0x50 &&
            classToken.ReadSerializedString()?.StartsWith(Package + ".NestedAnnotationOwner+NestedTarget[], ", StringComparison.Ordinal) == true &&
            classToken.ReadByte() == 0x50 &&
            classToken.ReadSerializedString()?.StartsWith("System.Int32[], ", StringComparison.Ordinal) == true,
            "CLR custom attribute lost its class-literal tokens");
        foreach (var expected in new[] { Package + ".GenericToken", Package + ".GenericTokenOuter.Nested", Package + ".GenericTokenOuter.Captured" })
        {
            Check(classToken.ReadByte() == 0x50, "CLR custom attribute did not store a type token");
            var token = System.Reflection.Metadata.TypeName.Parse(classToken.ReadSerializedString()!);
            var classifier = md.TypeDefinitions.Single(handle => NativeSignatureReader.NominalLeaf(md, handle).Name == token.FullName);
            var linkage = md.GetCustomAttributes(classifier).Single(row => AttributeName(row) == "KotlinClassifierIdentityAttribute");
            var link = md.GetBlobReader(md.GetCustomAttribute(linkage).Value);
            Check(link.ReadUInt16() == 1 && System.Reflection.Metadata.TypeName.Parse(link.ReadSerializedString()!).FullName == token.FullName,
                "CLR token did not select the linked classifier");
            var declaration = System.Reflection.Metadata.TypeName.Parse(link.ReadSerializedString()!);
            var declared = md.TypeDefinitions.Single(handle => NativeSignatureReader.NominalLeaf(md, handle).Name == declaration.FullName);
            Check(md.GetTypeDefinition(declared).GetGenericParameters().Count != 0 &&
                link.ReadSerializedString() == expected && link.ReadByte() == 0 && link.ReadUInt16() == 0,
                "CLR classifier identity did not identify the original linked generic declaration");
        }
        Check(classToken.ReadUInt16() == 0 && classToken.RemainingBytes == 0, "unexpected CLR named arguments for class tokens");
        var unlinkedRow = md.GetCustomAttributes(Find("UnlinkedClassTokenAnnotationSite"))
            .Single(row => AttributeName(row) == "ImportedClassTokens");
        var unlinkedToken = md.GetBlobReader(md.GetCustomAttribute(unlinkedRow).Value);
        Check(unlinkedToken.ReadUInt16() == 1 && unlinkedToken.ReadSerializationTypeCode() == SerializationTypeCode.Type &&
            System.Reflection.Metadata.TypeName.Parse(unlinkedToken.ReadSerializedString()!).FullName ==
                "DotKt.Runtime.CompilerServices.ListLiteral" && unlinkedToken.ReadInt32() == 2 &&
            unlinkedToken.ReadSerializationTypeCode() == SerializationTypeCode.Type &&
            System.Reflection.Metadata.TypeName.Parse(unlinkedToken.ReadSerializedString()!) is {
                FullName: "System.Collections.Generic.List`1", AssemblyName: not null } &&
            unlinkedToken.ReadSerializationTypeCode() == SerializationTypeCode.Type &&
            System.Reflection.Metadata.TypeName.Parse(unlinkedToken.ReadSerializedString()!) is {
                FullName: "InheritedGenericOwners.GenericBridge`1", AssemblyName.Name: "RoundtripPropertySlot" } &&
            unlinkedToken.ReadUInt16() == 0 && unlinkedToken.RemainingBytes == 0,
            "CLR annotation did not preserve the Kotlin collection literal and exact open CLR definitions");
        var externalTokenRow = md.GetCustomAttributes(Find("ExternalClassTokenAnnotationSite"))
            .Single(row => AttributeName(row) == "ImportedClassTokens");
        var externalToken = md.GetBlobReader(md.GetCustomAttribute(externalTokenRow).Value);
        Check(externalToken.ReadUInt16() == 1 && externalToken.ReadByte() == 0x50 &&
            externalToken.ReadSerializedString()?.StartsWith("System.Globalization.CultureInfo, ", StringComparison.Ordinal) == true &&
            externalToken.ReadInt32() == 2 && externalToken.ReadByte() == 0x50 &&
            externalToken.ReadSerializedString()?.StartsWith("System.Environment+SpecialFolder, ", StringComparison.Ordinal) == true &&
            externalToken.ReadByte() == 0x50 &&
            externalToken.ReadSerializedString()?.StartsWith("System.Uri[], ", StringComparison.Ordinal) == true &&
            externalToken.ReadUInt16() == 0, "CLR custom attribute lost its external class tokens");
        var sourceRecords = SourceRecords(md);
        Check(!sourceRecords.Any(record => record.Classifier is { PackageName: Package,
            Name: "NativeAnnotationSite" or "NativeArrayAnnotationSite" or "NativeEnumAnnotationSite"
                or "NativeClassTokenAnnotationSite" or "ExternalClassTokenAnnotationSite" }),
            "native class annotation was duplicated in the Kotlin carrier");
        Check(sourceRecords.Single(record => record.Classifier is { PackageName: Package, Name: "UnlinkedClassTokenAnnotationSite" })
            .Sites.Single() is { NativeOrder: null, Annotations: [{ Classifier.Name: "ImportedClassTokens" }] },
            "class literals without an exact CLR declaration link must retain their source values");
        var nested = md.GetTypeDefinition(Find("NestedAnnotationOwner")).GetNestedTypes()
            .Single(handle => TypeName(handle) == "NestedTarget");
        RequireSite(nested, "on nested class", "Tag");
        Check(!sourceRecords.Any(record => record.Classifier is {
            PackageName: Package, OwnerPath: ["NestedAnnotationOwner"], Name: "NestedTarget",
        }), "nested class annotation was duplicated in the Kotlin carrier");
        Check(!sourceRecords.Any(record => record.Classifier is { PackageName: Package, OwnerPath.Length: 0 } &&
            record.AnnotationDependencyVisibility == "public"), "public TypeDef visibility was duplicated in the Kotlin carrier");
        var annotatedSites = sourceRecords.Single(record => record.Classifier is { PackageName: Package, Name: "AnnotatedDeclaration" }).Sites;
        Check(annotatedSites is [{ Site: "typeParameter", NativeOrder: [0], Annotations.Length: 0 }],
            "generic class site must refer to the GenericParam row without retaining the values");
        var mixedSite = sourceRecords.Single(record => record.Classifier is { PackageName: Package, Name: "MixedAnnotationSite" }).Sites.Single();
        Check(mixedSite is { NativeOrder: [0, -1, 1], Annotations: [{ Classifier.Name: "ImportedTypes" }] },
            "mixed annotation site must store only the source-only application");
        var externalType = Find("ExternalAnnotationSite");
        Check(md.GetCustomAttributes(externalType).Count(row => AttributeName(row)
            is "CLSCompliantAttribute" or "ObsoleteAttribute") == 2, "external applications are not CLR rows");
        var externalSite = sourceRecords.Single(record => record.Classifier is {
            PackageName: Package, Name: "ExternalAnnotationSite",
        }).Sites.Single();
        Check(externalSite is { NativeOrder: [0, -2, -2, 1], Annotations.Length: 0,
            NativeExternal: [{ Type: "System.CLSCompliantAttribute" }, { Type: "System.ObsoleteAttribute" }] },
            "external fixed and named arguments must not be copied into Kotlin metadata");
        const string nativeArguments = "RoundtripPropertyInterop.NativeAnnotationArgumentsAttribute";
        SourceAnnotationSite VectorSite(string name)
        {
            var type = Find(name);
            Check(md.GetCustomAttributes(type).Any(row => AttributeName(row) == "NativeAnnotationArgumentsAttribute"),
                "named vector application is not a CLR attribute row");
            return sourceRecords.Single(record => record.Classifier is { PackageName: Package } classifier &&
                classifier.Name == name).Sites.Single(site => site.Site == "declaration");
        }
        Check(new[] { "NativeNamedEmptyArrayAnnotationSite", "NativeNamedSingleByteAnnotationSite", "NativeNamedEnumAnnotationSite" }
            .All(name => VectorSite(name) is { NativeOrder: [-2], Annotations.Length: 0,
                NativeExternal: [{ Type: nativeArguments, Occurrence: 0 }] }),
            "recoverable native named operands must not be copied into Kotlin metadata");
        var reversedVector = VectorSite("ReversedNativeNamedAnnotationSite");
        Check(reversedVector is { NativeOrder: [-2], Annotations.Length: 0,
            NativeExternal: [{ Type: nativeArguments, Occurrence: 0 }],
            NativeArgumentOrders: [{ Position: 0, Indices: [1, 0] }] },
            "external annotation reorder must store only the permutation and CLR row selector");
        byte[][] Blobs(string target, string name) => md.GetCustomAttributes(Find(target))
            .Where(row => AttributeName(row) == name)
            .Select(row => md.GetBlobBytes(md.GetCustomAttribute(row).Value)).ToArray();
        Check(Blobs("NativeNamedSingleByteAnnotationSite", "NativeAnnotationArgumentsAttribute").Single()
            .SequenceEqual(Blobs("ReversedNativeNamedAnnotationSite", "NativeAnnotationArgumentsAttribute").Single()),
            "external argument reorder changed the native blob");
        var namedEnumRow = md.GetCustomAttributes(Find("NativeNamedEnumAnnotationSite"))
            .Single(row => AttributeName(row) == "NativeAnnotationArgumentsAttribute");
        var enumBlob = md.GetBlobReader(md.GetCustomAttribute(namedEnumRow).Value);
        bool ScopedChoice(ref BlobReader blob) =>
            System.Reflection.Metadata.TypeName.TryParse(blob.ReadSerializedString()!, out var name) &&
            name.FullName == "RoundtripPropertyInterop.AnnotationChoice" &&
            name.AssemblyName?.Name == "RoundtripPropertySlot";
        Check(enumBlob.ReadUInt16() == 1 && enumBlob.ReadInt32() == 2 && enumBlob.ReadUInt16() == 2 &&
            enumBlob.ReadByte() == 0x54 && enumBlob.ReadByte() == 0x55 && ScopedChoice(ref enumBlob) &&
            enumBlob.ReadSerializedString() == "Mode" && enumBlob.ReadInt32() == 1 &&
            enumBlob.ReadByte() == 0x54 && enumBlob.ReadByte() == 0x1d && enumBlob.ReadByte() == 0x55 &&
            ScopedChoice(ref enumBlob) && enumBlob.ReadSerializedString() == "Modes" &&
            enumBlob.ReadInt32() == 2 && enumBlob.ReadInt32() == 2 && enumBlob.ReadInt32() == 1 && enumBlob.RemainingBytes == 0,
            "named enum scalar and vector must encode their selected defining assembly");
        var localReversed = sourceRecords.Single(record => record.Classifier is { PackageName: Package,
            Name: "ReversedLocalAnnotationSite" }).Sites.Single();
        Check(localReversed is { NativeOrder: [0, 1], Annotations.Length: 0, NativeExternal: null,
            NativeArgumentOrders: [{ Position: 0, Indices: [2, 0, 1] }] },
            "repeatable local annotations must retain their native rows and only the reordered permutation");
        var callableReversed = sourceRecords.Where(record => record.DeclarationId != null).SelectMany(record => record.Sites)
            .Single(site => site is { Site: "declaration", Annotations: [{ Classifier.Name: "ImportedTypes" }] });
        Check(callableReversed is { NativeOrder: [-1, 0],
            NativeArgumentOrders: [{ Position: 1, Indices: [2, 0, 1] }] },
            "argument order must target its output position, not the physical row index");
        Check(Blobs("ReversedLocalAnnotationSite", "OrderedOperands") is [var firstBlob, _] &&
            firstBlob.SequenceEqual(Blobs("OrderedLocalAnnotationSite", "OrderedOperands").Single()),
            "local argument reorder changed the native blob");
        const string eventType = "System.Diagnostics.Tracing.EventAttribute";
        var eventMethod = md.GetTypeDefinition(Find("AnnotationPropertiesKt")).GetMethods()
            .Select(md.GetMethodDefinition).Single(method => md.StringComparer.Equals(method.Name, "namedEnumAnnotation"));
        var eventRow = eventMethod.GetCustomAttributes().Single(handle => AttributeName(handle) == "EventAttribute");
        var eventBlob = md.GetBlobReader(md.GetCustomAttribute(eventRow).Value);
        Check(eventBlob.ReadUInt16() == 1 && eventBlob.ReadInt32() == 17 && eventBlob.ReadUInt16() == 1 &&
            eventBlob.ReadByte() == 0x54 && eventBlob.ReadByte() == 0x55 &&
            System.Reflection.Metadata.TypeName.TryParse(eventBlob.ReadSerializedString()!, out var eventLevel) &&
            eventLevel.FullName == "System.Diagnostics.Tracing.EventLevel" && eventLevel.AssemblyName != null &&
            eventBlob.ReadSerializedString() == "Level" && eventBlob.ReadInt32() == 3 && eventBlob.RemainingBytes == 0,
            "named enum value is missing from the CLR attribute blob");
        var eventSite = sourceRecords.SelectMany(record => record.Sites)
            .Single(site => site.NativeExternal?.Any(row => row.Type == eventType) == true);
        Check(eventSite is { NativeOrder: [-2], Annotations.Length: 0, NativeExternal: [{ Type: eventType }] },
            "named enum value was duplicated in the Kotlin carrier");
        var pseudoType = Find("NativePseudoSite");
        var pseudoDefinition = md.GetTypeDefinition(pseudoType);
        var pseudoMethod = pseudoDefinition.GetMethods().Select(md.GetMethodDefinition)
            .Single(method => md.StringComparer.Equals(method.Name, "annotate"));
        var pseudoParam = pseudoMethod.GetParameters().Select(md.GetParameter).Single(row => row.SequenceNumber == 1);
        var pseudoArray = pseudoDefinition.GetMethods().Select(md.GetMethodDefinition)
            .Single(method => md.StringComparer.Equals(method.Name, "annotateArray"))
            .GetParameters().Select(md.GetParameter).Single(row => row.SequenceNumber == 1);
        var sizedArray = pseudoDefinition.GetMethods().Select(md.GetMethodDefinition)
            .Single(method => md.StringComparer.Equals(method.Name, "annotateSizedArray"))
            .GetParameters().Select(md.GetParameter).Where(row => row.SequenceNumber is 1 or 3).ToArray();
        var pseudoField = pseudoDefinition.GetFields().Select(md.GetFieldDefinition).Single(field => field.GetMarshallingDescriptor().IsNil);
        var dataProperty = pseudoDefinition.GetProperties().Select(md.GetPropertyDefinition)
            .Single(property => md.StringComparer.Equals(property.Name, "data"));
        var pseudoGetter = md.GetMethodDefinition(dataProperty.GetAccessors().Getter);
#pragma warning disable SYSLIB0050 // Inspect legacy CLR flags without using a formatter.
        Check((pseudoDefinition.Attributes & System.Reflection.TypeAttributes.Serializable) != 0 &&
            (pseudoField.Attributes & System.Reflection.FieldAttributes.NotSerialized) != 0 &&
            pseudoField.GetOffset() == -1 &&
            (pseudoGetter.Attributes & System.Reflection.MethodAttributes.SpecialName) != 0 &&
            (pseudoParam.Attributes & System.Reflection.ParameterAttributes.In) != 0 &&
            md.GetBlobBytes(pseudoParam.GetMarshallingDescriptor()) is [0x15] &&
            md.GetBlobBytes(pseudoArray.GetMarshallingDescriptor()) is [0x2a, _, ..] &&
            md.GetBlobBytes(sizedArray[0].GetMarshallingDescriptor()) is [0x2a, 4, 1, 4, 1] &&
            md.GetBlobBytes(sizedArray[1].GetMarshallingDescriptor()) is [0x2a, 0x50, 0, 4, 0],
            "CLR metadata did not record the pseudo-attribute flags and LPWStr descriptor");
#pragma warning restore SYSLIB0050
        void CheckCustomDescriptor(BlobHandle handle, string cookie)
        {
            var blob = md.GetBlobReader(handle);
            Check(blob.ReadCompressedInteger() == 0x2c && blob.ReadCompressedInteger() == 0 &&
                blob.ReadCompressedInteger() == 0 && blob.ReadUTF8(blob.ReadCompressedInteger()) == MarshalerType &&
                blob.ReadUTF8(blob.ReadCompressedInteger()) == cookie && blob.RemainingBytes == 0,
                "the native descriptor does not carry the custom-marshaler strings");
        }
        var customField = pseudoDefinition.GetFields().Select(md.GetFieldDefinition).Single(field => !field.GetMarshallingDescriptor().IsNil);
        CheckCustomDescriptor(customField.GetMarshallingDescriptor(), "記号🙂");
        foreach (var row in Parameters("NativePseudoSite", "annotateCustomMarshaler"))
            CheckCustomDescriptor(row.GetMarshallingDescriptor(), "");
        Check(!sourceRecords.SelectMany(record => record.Sites).SelectMany(site => site.Annotations).Any(annotation =>
            annotation.Classifier.Name is "SerializableAttribute" or "NonSerializedAttribute" or "SpecialNameAttribute" or "InAttribute" or
                "MethodImplAttribute" or "MarshalAsAttribute"), "CLR pseudo-attribute values were duplicated in Kotlin metadata");
        var duplicateValues = sourceRecords.SelectMany(record => record.Sites).SelectMany(site => site.Annotations)
            .Where(value => value.Classifier is { PackageName: Package, Name: "DeclarationSite" })
            .Select(value => ((SourceAnnotationValue.StringValue)value.Arguments.Single().Value).Value).ToHashSet();
        var unexpected = duplicateValues.Intersect(new[] { "constructor", "constructor parameter", "function", "function parameter",
            "function type parameter", "property", "getter", "setter", "setter parameter", "enum entry", "field",
            "delegated field", "static backing field", "nested own type parameter", "extension receiver", "context parameter" }
            .Concat(RelocatedValues)).ToArray();
        Check(unexpected.Length == 0, $"CLR annotations duplicated in the Kotlin carrier: {string.Join(", ", unexpected)}");
        var fieldOnly = sourceRecords.Single(record => record.FieldProperty is { PackageName: Package, Name: "FIELD_BACKED" });
        Check(fieldOnly.Sites.Any(site => site is { Site: "declaration", NativeOrder: null, Annotations.Length: 1 }) &&
            fieldOnly.Sites.Any(site => site is { Site: "field", NativeOrder: [0, -2], Annotations.Length: 0, NativeField: null,
                NativeExternal: [{ Type: "System.Diagnostics.DebuggerBrowsableAttribute" }] }),
            "a field-only property must retain the property application, not a second copy of the field application");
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
        var fields = definition.GetFields().Where(handle => md.GetCustomAttributes(handle).Any(h => AttributeName(h) == "DeclarationSite")).ToArray();
        Check(fields.Length == 2, "ordinary and delegated storage must both have CLR field annotations");
        void RequireStorageSite(string role, string value)
        {
            var site = sourceRecords.SelectMany(record => record.Sites)
                .Single(site => site.Site == role && fields.Any(handle =>
                    md.GetString(md.GetFieldDefinition(handle).Name) == site.NativeField));
            Check(site is { NativeOrder: [0], Annotations.Length: 0 }, "a storage link must not carry a second copy of the value");
            var storage = fields.Single(handle => md.GetString(md.GetFieldDefinition(handle).Name) == site.NativeField);
            RequireSite(storage, value);
        }
        RequireStorageSite("field", "field");
        RequireStorageSite("delegate", "delegated field");
        var accessors = md.GetPropertyDefinition(prop).GetAccessors();
        RequireSite(accessors.Getter, "getter");
        RequireSite(accessors.Setter, "setter");
        RequireSite(md.GetMethodDefinition(accessors.Setter).GetParameters().Single(h => md.GetParameter(h).SequenceNumber == 1), "setter parameter");
        RequireSite(Find("ImportedSerialTag"), "from declaration", "SerializationContract");
        var facadeFields = md.GetTypeDefinition(Find("AnnotationPropertiesKt")).GetFields();
        var relocatedTags = facadeFields.Select(md.GetFieldDefinition)
            .Where(field => (field.Attributes & (System.Reflection.FieldAttributes.Static | System.Reflection.FieldAttributes.FieldAccessMask)) ==
                (System.Reflection.FieldAttributes.Static | System.Reflection.FieldAttributes.Private))
            .Select(field => field.GetCustomAttributes().Where(row => AttributeName(row) == "DeclarationSite").Select(row =>
            {
                var blob = md.GetBlobReader(md.GetCustomAttribute(row).Value);
                Check(blob.ReadUInt16() == 1, "invalid relocated field annotation");
                return blob.ReadSerializedString();
            }).ToArray()).ToArray();
        Check(RelocatedValues.All(value => relocatedTags.SelectMany(tags => tags).Count(tag => tag == value) == 1),
            "a relocated field must own its CLR attribute exactly once");
        Check(relocatedTags.Any(tags => tags.SequenceEqual(new[] { "relocated ordinary storage", "relocated last storage" })),
            "repeatable CLR attributes must remain ordered on the same relocated FieldDef");
        var staticField = facadeFields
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
