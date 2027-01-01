using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using DotKt.Bir;
using DotKt.Klib.Metadata;

internal static class ProjectedCollectionReturnInspector
{
    const string Package = "roundtrip.projectedcollectionreturns";

    internal static void Verify(string dllPath, string klibPath, bool withJoinedReturn = false)
    {
        using var pe = new PEReader(File.OpenRead(dllPath));
        var metadata = MetadataAttributes.ReadImage(pe);
        if (withJoinedReturn)
        {
            VerifyPublishedAliasOperand(metadata);
            VerifyJoinedReturnAssociation(metadata);
        }
        MethodDefinitionHandle Method(string name) => metadata.MethodDefinitions
            .Single(h => metadata.StringComparer.Equals(metadata.GetMethodDefinition(h).Name, name));

        var widened = Method("collectionReturnWiden");
        var signature = metadata.GetBlobReader(metadata.GetMethodDefinition(widened).Signature);
        Require(!signature.ReadSignatureHeader().IsGeneric && signature.ReadCompressedInteger() == 1
            && signature.ReadSignatureTypeCode() == SignatureTypeCode.Object
            && signature.ReadValueCode(metadata) == SignatureTypeCode.Object && signature.RemainingBytes == 0,
            "Kotlin collection widening does not retain an opaque identity-preserving value ABI");
        var facts = new MetadataAttributes(metadata);
        foreach (var sequence in new[] { 0, 1 })
        {
            Require(facts.FixtureSlot(metadata, widened, sequence)?.Exact is TypeNode.Fqn {
                Name: "kotlin.collections.List", Args: [TypeNode.Fqn { Name: "kotlin.Any" }] },
                "opaque collection parameter/return lost its complete source type carrier");
        }

        signature = metadata.GetBlobReader(metadata.GetMethodDefinition(Method("collectionReturnNative")).Signature);
        Require(!signature.ReadSignatureHeader().IsGeneric && signature.ReadCompressedInteger() == 1,
            "native collection declaration acquired a compiler value frame");
        for (var position = 0; position < 2; position++)
        {
            Require(signature.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeInstance
                && signature.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle,
                "native collection declaration was erased or wrapped");
            var handle = signature.ReadTypeHandle();
            Require(handle.Kind == HandleKind.TypeReference, "native collection type is not a CLR reference");
            var type = metadata.GetTypeReference((TypeReferenceHandle)handle);
            Require(metadata.GetString(type.Namespace) == "System.Collections.Generic"
                && metadata.GetString(type.Name) == "IReadOnlyList`1"
                && signature.ReadCompressedInteger() == 1
                && signature.ReadSignatureTypeCode() == SignatureTypeCode.Int32,
                "native collection parameter/return lost its exact reified element type");
        }
        Require(signature.RemainingBytes == 0, "unexpected native collection signature suffix");

        using var archive = ZipFile.OpenRead(klibPath);
        var fragments = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
            .Select(entry => { using var stream = entry.Open(); return KlibFixture.Read(stream); })
            .Where(fragment => Name(fragment, fragment.Package.PackageFqName) == Package).ToArray();
        Require(fragments.Length == 1, "collection return source package was lost or duplicated");
        var fragment = fragments.Single();
        Function Function(string name) => fragment.Package.Function.Single(function => fragment.Strings.String[function.Name] == name);
        void ListOfAny(DotKt.Klib.Metadata.Type type)
        {
            Require(type.HasClassName && Name(fragment, type.ClassName) == "kotlin.collections.List"
                && type.Argument.Count == 1 && type.Argument[0].Type.HasClassName
                && Name(fragment, type.Argument[0].Type.ClassName) == "kotlin.Any",
                "DLL import replaced the source List<Any> with its physical opaque carrier");
        }
        var restored = Function("collectionReturnWiden");
        Require(restored.TypeParameter.Count == 0 && restored.ValueParameter.Count == 1,
            "collection widening changed source arity");
        ListOfAny(restored.ReturnType);
        ListOfAny(restored.ValueParameter[0].Type);
        var identity = Function("collectionReturnIdentity");
        Require(identity.TypeParameter.Count == 1 && identity.ValueParameter.Count == 1
            && identity.ReturnType.HasTypeParameter && identity.ValueParameter[0].Type.HasTypeParameter
            && identity.ReturnType.TypeParameter == identity.TypeParameter[0].Id
            && identity.ValueParameter[0].Type.TypeParameter == identity.TypeParameter[0].Id,
            "generic collection return lost its source-owned parameter frame");
        var box = Function("collectionReturnFromBox").ValueParameter.Single().Type;
        Require(Name(fragment, box.ClassName) == Package + ".CollectionReturnBox" && box.Argument.Count == 1,
            "generic collection storage lost its source application");
        var list = box.Argument[0].Type;
        Require(Name(fragment, list.ClassName) == "kotlin.collections.List" && list.Argument.Count == 1,
            "nested source List projection was erased in the KLIB");
        var comparable = list.Argument[0].Type;
        Require(Name(fragment, comparable.ClassName) == "kotlin.Comparable" && comparable.Argument.Count == 1
            && comparable.Argument[0].Projection == DotKt.Klib.Metadata.Type.Types.Argument.Types.Projection.Star,
            "nested Comparable<*> did not survive DLL import");
    }

    static void VerifyPublishedAliasOperand(MetadataReader metadata)
    {
        var owner = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition).Single(type =>
            metadata.StringComparer.Equals(type.Namespace, "roundtrip.inlinearrayfactory")
            && metadata.StringComparer.Equals(type.Name, "InlineArrayCollectionFactoryKt"));
        var method = owner.GetMethods().Single(handle =>
            metadata.StringComparer.Equals(metadata.GetMethodDefinition(handle).Name, "packValue"));
        var facts = new MetadataAttributes(metadata);
        var frame = facts.DeclarationIdentity(method)?.NullableFrame;
        Require(frame is { SourceArity: 1 } && frame.ElementIndices.Contains(0),
            "packValue no longer exercises a distinct element role for its source type parameter");
        var element = frame!.Variable(new TypeNode.Tv("method", 0), NullableRepresentationFrame.Role.Element);
        if (!facts.ReadExecutableCarrierTable().TryGetValue(MetadataTokens.GetToken(method), out var carrier)
            || carrier.ParameterIndex != -1)
            throw new InvalidOperationException("packValue lost its inline KotlinBody");
        using var payload = JsonDocument.Parse(MessagePack.MessagePackSerializer.ConvertToJson(carrier.Unframe()));
        var actual = TypeNode.Read(payload.RootElement.GetProperty("ret"));
        // One application argument, in the selected Element role rather than
        // the ordinary value role or the stdlib mirror's full binder frame.
        Require(actual is TypeNode.Fqn { Name: "kotlin.collections.ArrayList", KotlinAssembly: "DotKt.Stdlib",
            Assembly: null, Args: [var argument] } && argument == element,
            $"packValue KotlinBody must publish scoped ArrayList<{TypeNode.ToJson(element)}>, found {TypeNode.ToJson(actual)}");
    }

    static void VerifyJoinedReturnAssociation(MetadataReader metadata)
    {
        const string owner = "roundtrip.upstreamerasedstdlib.UpstreamErasedStdlibKt";
        const string source = "roundtrip.upstreamerasedstdlib.JoinedValue";
        var declaration = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition).Single(type =>
            metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name) == owner);
        var selected = declaration.GetMethods()
            .Single(handle => metadata.GetString(metadata.GetMethodDefinition(handle).Name) == "concreteJoinedValue");
        var method = metadata.GetMethodDefinition(selected);
        var attributes = new MetadataAttributes(metadata);
        Require(attributes.FixtureSlot(metadata, selected, 0)?.Exact is TypeNode.Fqn {
            Name: source, Classifier: null, Args: [TypeNode.Tv { Scope: "method", I: 0 }] },
            "joined value return lost its exact source method-variable association");
        var signature = metadata.GetBlobReader(method.Signature);
        var header = signature.ReadSignatureHeader();
        if (header.IsGeneric) signature.ReadCompressedInteger();
        signature.ReadCompressedInteger();
        Require(signature.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle,
            "joined return no longer names an exact erased physical declaration");
        var handle = signature.ReadTypeHandle();
        Require(handle.Kind == HandleKind.TypeDefinition, "joined return does not name its producer-owned carrier");
        Require(attributes.TypeFacts((TypeDefinitionHandle)handle)?.Representation is TypeNode.Fqn {
            Name: source, Classifier: null, Args: [TypeNode.Star] },
            "joined value carrier lost its exact star-projected source association");
    }

    static string Name(PackageFragment fragment, int id)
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
        if (!condition) throw new InvalidOperationException(message);
    }
}
