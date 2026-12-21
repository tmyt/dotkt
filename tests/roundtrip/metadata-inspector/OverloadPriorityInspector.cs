using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Klib.Metadata;

internal static class OverloadPriorityInspector
{
    const string Package = "roundtrip.overloadpriority";
    const string Priority = "kotlin.internal.LowPriorityInOverloadResolution";
    static readonly HashSet<string> Overloads = new(StringComparer.Ordinal) {
        "pick", "genericPick", "extensionPick", "memberPick", "join", "plus", "memberExtension",
        "inheritedPick", "staticPick", "companionPick", "suspendedPick", "invoke" };

    public static void Verify(string dllPath, string klibPath)
    {
        using var input = File.OpenRead(dllPath);
        using var pe = new PEReader(input);
        var metadata = pe.GetMetadataReader();
        var attributes = new MetadataAttributes(metadata);
        var carried = 0;
        foreach (var handle in metadata.MethodDefinitions)
        {
            var method = metadata.GetMethodDefinition(handle);
            if (!TypeName(metadata, method.GetDeclaringType()).StartsWith(Package + ".", StringComparison.Ordinal)) continue;
            var flags = attributes.KotlinMemberFlags(handle);
            if (metadata.GetString(method.Name).Contains("$dotkt_suspend", StringComparison.Ordinal))
                Require((flags & 8) == 0, "physical cold entry acquired source priority");
            if (Attributes(metadata, method.GetCustomAttributes(), "CompilerGeneratedAttribute").Length != 0)
                continue;
            if (attributes.DeclarationIdentity(handle) is not { } identity) continue;
            var clrName = metadata.GetString(method.Name);
            var name = identity.DistinctName ?? clrName;
            Require(identity.DistinctName == null || name != clrName,
                "declaration identity duplicates the MethodDef name");
            if (name is ".ctor" or ".cctor" || name.Contains('$')) continue;
            var parameters = identity.Signature?.Parameters ?? NativeSignatureReader.Declaration(metadata, handle).ParameterTypes.ToArray();
            var isLow = name is "Alias" or "onlyLow" || Overloads.Contains(name) &&
                parameters.Length > 0 && SourceName(parameters[^1]) is "kotlin.String" or "System.String";
            var suspend = name is "suspendedPick" or "onlyLow" or "sourceSuspended" or "invoke";
            Require((flags & 15) == (suspend ? 4 : 0), name + ": unexpected Kotlin source flags on MethodDef");
            Require(!Attributes(metadata, method.GetCustomAttributes(), "LowPriorityInOverloadResolution").Any(),
                "raw priority annotation was not consumed");
            if (isLow) carried++;
        }
        Require(carried >= 16, "missing physical overloads in PE");

        using var archive = ZipFile.OpenRead(klibPath);
        var fragments = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
            .Select(entry => { using var stream = entry.Open(); return KlibFixture.Read(stream); })
            .Where(fragment => Name(fragment, fragment.Package.PackageFqName) == Package).ToArray();
        var projected = 0;
        var controls = 0;
        foreach (var fragment in fragments)
        {
            Require(fragment.Package.TypeAlias.Any(alias => fragment.Strings.String[alias.Name] == "Alias"),
                "alias was hidden instead of restoring function priority");
            foreach (var function in fragment.Package.Function.Concat(fragment.Class.SelectMany(klass => klass.Function)))
            {
                var name = fragment.Strings.String[function.Name];
                if (!Overloads.Contains(name) && name is not "Alias" and not "onlyLow" and not "control") continue;
                var isLow = name is "Alias" or "onlyLow" || Overloads.Contains(name) &&
                    function.ValueParameter.Count > 0 && function.ValueParameter[^1].Type is { HasClassName: true } last &&
                    Name(fragment, last.ClassName) == "kotlin.String";
                var annotations = function.FunctionAnnotation.Count(annotation => Name(fragment, annotation.Id) == Priority);
                Require(annotations == (isLow ? 1 : 0), name + ": KLIB source priority annotation mismatch");
                if (isLow)
                {
                    Require((function.Flags & 1) != 0, name + ": missing standard HAS_ANNOTATIONS");
                    projected++;
                }
                else controls++;
            }
        }
        Require(projected >= 16 && controls >= 10, "source/unannotated projection coverage disappeared");
    }

    public static void VerifyReference(string path)
    {
        using var input = File.OpenRead(path);
        using var pe = new PEReader(input);
        var metadata = pe.GetMetadataReader();
        var count = 0;
        foreach (var handle in metadata.MethodDefinitions)
        {
            var method = metadata.GetMethodDefinition(handle);
            if (!TypeName(metadata, method.GetDeclaringType()).StartsWith(Package + ".", StringComparison.Ordinal) ||
                metadata.GetString(method.Name) != "pick") continue;
            if (method.RelativeVirtualAddress != 0)
            {
                var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
                Require(il is [0x14, 0x7a], "SDK reference method is not the ldnull; throw stub");
            }
            count++;
        }
        Require(count >= 2, "body stripping removed reference overloads");
    }

    static CustomAttribute[] Attributes(MetadataReader metadata, CustomAttributeHandleCollection handles, string name) =>
        handles.Select(metadata.GetCustomAttribute).Where(attribute => AttributeName(metadata, attribute) == name).ToArray();

    static string AttributeName(MetadataReader metadata, CustomAttribute attribute)
    {
        if (attribute.Constructor.Kind == HandleKind.MethodDefinition)
            return metadata.GetString(metadata.GetTypeDefinition(metadata.GetMethodDefinition(
                (MethodDefinitionHandle)attribute.Constructor).GetDeclaringType()).Name);
        if (attribute.Constructor.Kind == HandleKind.MemberReference && metadata.GetMemberReference(
                (MemberReferenceHandle)attribute.Constructor).Parent is { Kind: HandleKind.TypeReference } type)
            return metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)type).Name);
        return "";
    }

    static string? SourceName(TypeNode type) => type switch
    {
        TypeNode.Nullable nullable => SourceName(nullable.Of),
        TypeNode.Oblivious oblivious => SourceName(oblivious.Of),
        TypeNode.Fqn name => name.Name,
        _ => null,
    };

    static string TypeName(MetadataReader metadata, TypeDefinitionHandle handle)
    {
        var type = metadata.GetTypeDefinition(handle);
        return type.GetDeclaringType().IsNil ? metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name)
            : TypeName(metadata, type.GetDeclaringType()) + "." + metadata.GetString(type.Name);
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
        if (!condition) throw new InvalidDataException(message);
    }
}
