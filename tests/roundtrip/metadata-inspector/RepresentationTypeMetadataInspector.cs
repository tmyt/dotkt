using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Klib.Metadata;

internal static class RepresentationTypeMetadataInspector
{
    const string Package = "roundtrip.representationtypes";
    const string Association = TypeMetadataCodec.AttributeName;
    const string Source = "kotlin.CharSequence";

    internal static void Verify(string referencePath, string runtimePath, string producerPath, string klibPath, string birPath)
    {
        var runtimeIdentity = System.Reflection.AssemblyName.GetAssemblyName(runtimePath);
        foreach (var path in new[] { referencePath, runtimePath })
        {
            using var pe = new PEReader(File.OpenRead(path));
            var metadata = pe.GetMetadataReader();
            var referenceSignature = path == referencePath;
            // The test names the physical declaration being checked; production import uses its exact TypeDef,
            // never this implementation spelling, to recover the trusted association.
            var declaration = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition).Single(type =>
                TypeName(metadata, type) == "dotkt$CharSequence");
            var attributes = declaration.GetCustomAttributes().Select(metadata.GetCustomAttribute).Where(attribute =>
                AttributeName(metadata, attribute) == Association).ToArray();
            Require(attributes.Length == 1, path + ": representation declaration lost its unique association");
            var definition = metadata.GetMethodDefinition((MethodDefinitionHandle)attributes[0].Constructor)
                .GetDeclaringType();
            Require(metadata.GetTypeDefinition(definition).GetCustomAttributes().Select(metadata.GetCustomAttribute)
                .Any(attribute => AttributeName(metadata, attribute) ==
                    "System.Runtime.CompilerServices.CompilerGeneratedAttribute"), "association definition is not trusted");
            var blob = metadata.GetBlobReader(attributes[0].Value);
            Require(blob.ReadUInt16() == 1, "association envelope changed");
            var codec = blob.ReadSerializedString();
            Require(codec is BirCarrier.DotKtAbiV1 or BirCarrier.DotKtAbiDeflateV1, "association did not use the selected MessagePack codec");
            var length = blob.ReadInt32();
            Require(length >= 0 && length <= blob.RemainingBytes - 2, "association payload length changed");
            var source = TypeMetadataCodec.Decode(codec!, blob.ReadBytes(length), declaration.GetGenericParameters().Count).Representation;
            Require(source is TypeNode.Fqn { Name: Source, Args: null, Classifier: null, ProducerRelative: true },
                "association does not preserve the exact Kotlin classifier");
            Require(blob.ReadUInt16() == 0 && blob.RemainingBytes == 0, "unexpected association arguments");
            var methods = declaration.GetMethods().Select(metadata.GetMethodDefinition).ToArray();
            Require(methods.Length == 3, "representation declaration's physical slot count changed");
            foreach (var method in methods)
            {
                var signature = metadata.GetBlobReader(method.Signature);
                Require(signature.ReadSignatureHeader().IsInstance, "representation slot became static");
                var count = signature.ReadCompressedInteger();
                var name = metadata.GetString(method.Name);
                if (name == "get")
                    Require(count == 1 && Primitive(metadata, ref signature, referenceSignature, "kotlin.Char", SignatureTypeCode.Char)
                        && Primitive(metadata, ref signature, referenceSignature, "kotlin.Int", SignatureTypeCode.Int32), "indexer signature changed");
                else if (name == "get_length")
                    Require(count == 0 && Primitive(metadata, ref signature, referenceSignature, "kotlin.Int", SignatureTypeCode.Int32),
                        "length signature changed");
                else
                    Require(name == "subSequence" && count == 2
                        && (referenceSignature
                            ? signature.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle
                                && Name(metadata, signature.ReadTypeHandle()) == "dotkt$CharSequence"
                            : signature.ReadSignatureTypeCode() == SignatureTypeCode.Object)
                        && Primitive(metadata, ref signature, referenceSignature, "kotlin.Int", SignatureTypeCode.Int32)
                        && Primitive(metadata, ref signature, referenceSignature, "kotlin.Int", SignatureTypeCode.Int32), "subsequence signature changed");
                Require(signature.RemainingBytes == 0, "unexpected physical slot signature tail");
            }
        }

        using (var pe = new PEReader(File.OpenRead(producerPath)))
        {
            var metadata = pe.GetMetadataReader();
            foreach (var name in new[] { "echoRepresentation", "nativeRepresentation" })
            {
                var method = metadata.MethodDefinitions.Select(metadata.GetMethodDefinition)
                    .Single(method => metadata.GetString(method.Name) == name);
                var signature = metadata.GetBlobReader(method.Signature);
                Require(!signature.ReadSignatureHeader().IsGeneric && signature.ReadCompressedInteger() == 1,
                    "ordinary method acquired a generic physical signature");
                for (var slot = 0; slot < 2; slot++)
                {
                    if (name == "echoRepresentation")
                        Require(signature.ReadSignatureTypeCode() == SignatureTypeCode.Object,
                            "logical text must preserve the original reference");
                    else
                        Require(signature.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle
                            && Name(metadata, signature.ReadTypeHandle()) == "System.Version",
                            "native parameter/return identity changed: " + name);
                }
                Require(signature.RemainingBytes == 0, "ordinary physical signature acquired extra slots");
            }
            var authoredPhysical = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
                .Single(type => TypeName(metadata, type) == Package + ".RepresentationText");
            var implemented = authoredPhysical.GetInterfaceImplementations().Select(metadata.GetInterfaceImplementation).ToArray();
            Require(implemented.Length == 1, "authored representation acquired an unexpected physical interface");
            RequireRuntimeTypeReference(metadata, implemented[0].Interface, runtimeIdentity);
            var scalar = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
                .Single(type => TypeName(metadata, type) == Package + ".ScalarTypeSlots");
            void NoTypeCarrier(CustomAttributeHandleCollection attrs, string slot) =>
                Require(!attrs.Select(metadata.GetCustomAttribute).Any(attribute =>
                        AttributeName(metadata, attribute) is Association or SlotMetadataCodec.AttributeName),
                    "the native scalar signature is duplicated on " + slot);
            foreach (var method in scalar.GetMethods().Select(metadata.GetMethodDefinition))
                foreach (var parameter in method.GetParameters().Select(metadata.GetParameter))
                    NoTypeCarrier(parameter.GetCustomAttributes(), metadata.GetString(method.Name) + ":" + parameter.SequenceNumber);
            foreach (var field in scalar.GetFields().Select(metadata.GetFieldDefinition))
                NoTypeCarrier(field.GetCustomAttributes(), metadata.GetString(field.Name));
            foreach (var property in scalar.GetProperties().Select(metadata.GetPropertyDefinition))
                NoTypeCarrier(property.GetCustomAttributes(), metadata.GetString(property.Name));
            MethodDefinition ScalarMethod(string name) => scalar.GetMethods().Select(metadata.GetMethodDefinition)
                .Single(method => metadata.StringComparer.Equals(method.Name, name));
            var constructor = ScalarMethod(".ctor");
            var scalarSignature = metadata.GetBlobReader(constructor.Signature);
            Require(scalarSignature.ReadSignatureHeader().IsInstance && scalarSignature.ReadCompressedInteger() == 2 &&
                scalarSignature.ReadSignatureTypeCode() == SignatureTypeCode.Void &&
                scalarSignature.ReadSignatureTypeCode() == SignatureTypeCode.Int32 &&
                scalarSignature.ReadSignatureTypeCode() == SignatureTypeCode.String && scalarSignature.RemainingBytes == 0,
                "scalar constructor signature changed");
            var text = constructor.GetParameters().Select(metadata.GetParameter).Single(row => row.SequenceNumber == 2);
            var annotation = text.GetCustomAttributes().Select(metadata.GetCustomAttribute).Single(attribute =>
                AttributeName(metadata, attribute) == "System.Runtime.CompilerServices.NullableAttribute");
            var nullable = metadata.GetBlobReader(annotation.Value);
            Require(nullable.ReadUInt16() == 1 && nullable.ReadByte() == 2 && nullable.ReadUInt16() == 0,
                "String? constructor parameter lost its native nullable flag");
            scalarSignature = metadata.GetBlobReader(ScalarMethod("total").Signature);
            Require(scalarSignature.ReadSignatureHeader().IsInstance && scalarSignature.ReadCompressedInteger() == 1,
                "nullable-value signature changed");
            for (var slot = 0; slot < 2; ++slot)
                Require(scalarSignature.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeInstance &&
                    scalarSignature.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle &&
                    Name(metadata, scalarSignature.ReadTypeHandle()) == "System.Nullable`1" &&
                    scalarSignature.ReadCompressedInteger() == 1 && scalarSignature.ReadSignatureTypeCode() == SignatureTypeCode.Int32,
                    "Int? is not a CLR Nullable<int32> signature");
            Require(scalarSignature.RemainingBytes == 0, "unexpected nullable-value signature tail");

            foreach (var fieldName in new[] { "SCALAR_UNSIGNED", "SCALAR_CHARACTER" })
            {
                var field = metadata.FieldDefinitions.Select(metadata.GetFieldDefinition)
                    .Single(row => metadata.StringComparer.Equals(row.Name, fieldName));
                NoTypeCarrier(field.GetCustomAttributes(), fieldName);
                var constant = metadata.GetConstant(field.GetDefaultValue());
                Require(constant.TypeCode == (fieldName == "SCALAR_UNSIGNED" ? ConstantTypeCode.UInt32 : ConstantTypeCode.Char),
                    "scalar Constant storage changed: " + fieldName);
            }
        }

        using var archive = ZipFile.OpenRead(klibPath);
        var fragment = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
            .Select(entry => { using var input = entry.Open(); return KlibFixture.Read(input); })
            .Single(fragment => QualifiedName(fragment, fragment.Package.PackageFqName) == Package);
        Function Function(string name) => fragment.Package.Function.Single(function => fragment.Strings.String[function.Name] == name);
        bool IsSource(DotKt.Klib.Metadata.Type type) => type.HasClassName && QualifiedName(fragment, type.ClassName) == Source;
        var authored = fragment.Class.Single(type => QualifiedName(fragment, type.FqName) == Package + ".RepresentationText");
        Require(authored.Supertype.Count(IsSource) == 1 && !authored.Supertype.Any(type => type.HasClassName
            && QualifiedName(fragment, type.ClassName).Contains("dotkt$", StringComparison.Ordinal)),
            "authored Kotlin class retained a physical synthetic supertype");
        var sourceEdge = authored.Supertype.Single(IsSource).ClassName;
        Require(fragment.ClassifierAuthority.Chunk(2).Any(pair => pair is [var id, var producer] && id == sourceEdge
            && fragment.Strings.String[producer] == "DotKt.Stdlib"), "source supertype lost its stdlib authority");
        foreach (var name in new[] { "representationAt", "echoRepresentation", "nullableRepresentation" })
            Require(IsSource(Function(name).ValueParameter[0].Type), "ordinary source parameter was not restored: " + name);
        Require(IsSource(Function("echoRepresentation").ReturnType)
            && IsSource(Function("nullableRepresentation").ReturnType)
            && Function("nullableRepresentation").ReturnType.Nullable
            && Function("nullableRepresentation").ValueParameter[0].Type.Nullable,
            "source result classifier/nullability was not restored");
        var generic = Function("genericRepresentation");
        Require(generic.TypeParameter.Count == 1 && generic.ReturnType.HasTypeParameter
            && generic.ReturnType.TypeParameter == generic.TypeParameter[0].Id
            && generic.ValueParameter[0].Type.HasTypeParameter
            && generic.ValueParameter[0].Type.TypeParameter == generic.TypeParameter[0].Id
            && IsSource(generic.ValueParameter[1].Type), "source association shifted an ordinary generic frame");
        var bounded = Function("boundedRepresentation");
        Require(bounded.TypeParameter.Count == 1 && bounded.TypeParameter[0].UpperBound.Any(IsSource),
            "method source bound was not restored");
        var box = fragment.Class.Single(type => QualifiedName(fragment, type.FqName) == Package + ".RepresentationBox");
        Require(box.TypeParameter.Count == 1 && box.TypeParameter[0].UpperBound.Any(IsSource),
            "class source bound was not restored");
        var boxed = Function("boxedRepresentation").ValueParameter[0].Type;
        Require(boxed.HasClassName && QualifiedName(fragment, boxed.ClassName) == Package + ".RepresentationBox"
            && boxed.Argument.Count == 1 && boxed.Argument[0].Projection ==
                DotKt.Klib.Metadata.Type.Types.Argument.Types.Projection.Star, "existential source association changed");
        var native = Function("nativeRepresentation");
        Require(new[] { native.ValueParameter[0].Type, native.ReturnType }.All(type => type.HasClassName
            && QualifiedName(fragment, type.ClassName) == "System.Version"), "unannotated nominal classifier changed");
        var scalarSlots = fragment.Class.Single(type => QualifiedName(fragment, type.FqName) == Package + ".ScalarTypeSlots");
        void Scalar(DotKt.Klib.Metadata.Type type, string classifier, bool nullable) =>
            Require(type.HasClassName && QualifiedName(fragment, type.ClassName) == classifier &&
                type.Nullable == nullable && !type.HasFlexibleTypeCapabilitiesId, "incorrect projected scalar: " + classifier);
        foreach (var parameter in scalarSlots.Constructor.Single().ValueParameter)
        {
            var count = fragment.Strings.String[parameter.Name] == "count";
            Scalar(parameter.Type, count ? "kotlin.Int" : "kotlin.String", nullable: !count);
        }
        Scalar(scalarSlots.Property.Single(property => fragment.Strings.String[property.Name] == "count").ReturnType, "kotlin.Int", false);
        Scalar(scalarSlots.Property.Single(property => fragment.Strings.String[property.Name] == "text").ReturnType, "kotlin.String", true);
        Scalar(scalarSlots.Property.Single(property => fragment.Strings.String[property.Name] == "fraction").ReturnType, "kotlin.Float", false);
        var total = scalarSlots.Function.Single(function => fragment.Strings.String[function.Name] == "total");
        Scalar(total.ValueParameter.Single().Type, "kotlin.Int", true);
        Scalar(total.ReturnType, "kotlin.Int", true);
        var identity = scalarSlots.Function.Single(function => fragment.Strings.String[function.Name] == "identity");
        Scalar(identity.ValueParameter.Single().Type, "kotlin.Any", true);
        Scalar(identity.ReturnType, "kotlin.Any", true);

        var nodes = Objects(JsonNode.Parse(File.ReadAllText(birPath))).ToArray();
        Require(!nodes.Any(node => node["t"]?.GetValue<string>() == "fqn"
            && node["name"]?.GetValue<string>() == "dotkt$CharSequence"),
            "consumer BIR leaked the physical representation classifier");
        var calls = nodes.Where(node => node["k"]?.GetValue<string>() == "callStatic"
            && node["target"]?["ownerType"]?["name"]?.GetValue<string>() == Package + ".RepresentationTypesKt").ToArray();
        foreach (var name in new[] { "representationAt", "echoRepresentation", "nullableRepresentation",
                     "genericRepresentation", "boundedRepresentation", "boxedRepresentation", "nativeRepresentation" })
            Require(calls.Any(call => call["method"]?.GetValue<string>() == name
                && !string.IsNullOrEmpty(call["target"]?["declarationId"]?.GetValue<string>())),
                "consumer did not bind the ordinary imported declaration: " + name);
        var genericCalls = calls.Where(call => call["method"]?.GetValue<string>() == "genericRepresentation").ToArray();
        Require(genericCalls.Length == 2 && genericCalls.All(call => call["shapeTypes"] is JsonArray { Count: 2 } shape
            && shape[0]?["t"]?.GetValue<string>() == "tv" && shape[0]?["scope"]?.GetValue<string>() == "method"
            && shape[0]?["i"]?.GetValue<int>() == 0 && shape[1]?["name"]?.GetValue<string>() == Source),
            "consumer generic calls lost their source-relative selected declaration frame");
    }

    static IEnumerable<JsonObject> Objects(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            yield return obj;
            foreach (var child in obj.Select(pair => pair.Value))
                foreach (var nested in Objects(child)) yield return nested;
        }
        else if (node is JsonArray array)
            foreach (var child in array)
                foreach (var nested in Objects(child)) yield return nested;
    }

    static string AttributeName(MetadataReader metadata, CustomAttribute attribute) => Name(metadata,
        attribute.Constructor.Kind == HandleKind.MethodDefinition
            ? metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType()
            : metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent);

    static void RequireRuntimeTypeReference(MetadataReader metadata, EntityHandle handle,
        System.Reflection.AssemblyName expected)
    {
        Require(handle.Kind == HandleKind.TypeReference, "canonical representation was emitted as a local TypeDef");
        var type = metadata.GetTypeReference((TypeReferenceHandle)handle);
        Require(Name(metadata, handle) == "dotkt$CharSequence" && type.ResolutionScope.Kind == HandleKind.AssemblyReference,
            "canonical representation has no direct runtime AssemblyRef");
        var assembly = metadata.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope);
        var key = (assembly.Flags & System.Reflection.AssemblyFlags.PublicKey) != 0
            ? expected.GetPublicKey() : expected.GetPublicKeyToken();
        Require(metadata.GetString(assembly.Name) == expected.Name && assembly.Version == expected.Version
            && metadata.GetString(assembly.Culture) == (expected.CultureName ?? "")
            && metadata.GetBlobBytes(assembly.PublicKeyOrToken).SequenceEqual(key ?? Array.Empty<byte>()),
            "canonical representation references a different assembly than the supplied runtime twin");
    }

    static bool Primitive(MetadataReader metadata, ref BlobReader signature, bool reference, string source,
        SignatureTypeCode runtime) => reference
            ? signature.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle && Name(metadata, signature.ReadTypeHandle()) == source
            : signature.ReadSignatureTypeCode() == runtime;

    static string TypeName(MetadataReader metadata, TypeDefinition type) =>
        Join(metadata.GetString(type.Namespace), metadata.GetString(type.Name));

    static string Name(MetadataReader metadata, EntityHandle handle) => handle.Kind switch {
        HandleKind.TypeDefinition => TypeName(metadata, metadata.GetTypeDefinition((TypeDefinitionHandle)handle)),
        HandleKind.TypeReference => Join(metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)handle).Namespace),
            metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)handle).Name)),
        _ => throw new InvalidDataException("unexpected nominal handle: " + handle.Kind),
    };

    static string Join(string ns, string name) => ns.Length == 0 ? name : ns + "." + name;

    static string QualifiedName(PackageFragment fragment, int id)
    {
        var parts = new Stack<string>();
        while (id >= 0)
        {
            var name = fragment.QualifiedNames.QualifiedName[id];
            parts.Push(fragment.Strings.String[name.ShortName]);
            id = name.ParentQualifiedName;
        }
        return string.Join('.', parts);
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
