using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Klib.Metadata;

static class DataIdentityMetadataInspector
{
    const string Package = "roundtrip.dataidentity.";
    static readonly string[] FullValues = ["OrderedInterval", "Interval", "Scalar", "Missing"];
    static readonly HashSet<string> DataTypes = new(StringComparer.Ordinal) {
        "Point", "Box", "Hidden", "Secret", "FieldData", "Named", "Virtual", "Container.Nested", "Token",
    };

    public static void VerifyConsumerAccessors(string dllPath)
    {
        using var stream = File.OpenRead(dllPath);
        using var pe = new PEReader(stream);
        var md = MetadataAttributes.ReadImage(pe);
        bool IsUnsafeAccessor(CustomAttributeHandle handle)
        {
            var attribute = md.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference) return false;
            var constructor = md.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (constructor.Parent.Kind != HandleKind.TypeReference) return false;
            var type = md.GetTypeReference((TypeReferenceHandle)constructor.Parent);
            return md.GetString(type.Namespace) == "System.Runtime.CompilerServices"
                && md.GetString(type.Name) == "UnsafeAccessorAttribute";
        }
        var accessors = md.MethodDefinitions.Count(handle => md.GetMethodDefinition(handle).GetCustomAttributes().Any(IsUnsafeAccessor));
        // Secret.copy() calls the producer's default evaluator, which reads the private
        // getter in its declaring type. The other defaults use public getters or the
        // public ClrField, so none of these calls needs a consumer-side UnsafeAccessor.
        Require(accessors == 0, $"{dllPath}: expected no consumer-side UnsafeAccessors, found {accessors}");
    }

    public static void VerifyMarkers(string dllPath, bool native = false, bool runtimeMode = false)
    {
        using var stream = File.OpenRead(dllPath);
        using var pe = new PEReader(stream);
        var md = MetadataAttributes.ReadImage(pe);
        var metadata = new MetadataAttributes(md);
        string TypeName(TypeDefinitionHandle handle)
        {
            var type = md.GetTypeDefinition(handle);
            var name = md.GetString(type.Name).Split('`')[0];
            return type.GetDeclaringType().IsNil ? name : TypeName(type.GetDeclaringType()) + "." + name;
        }
        var expected = native ? new[] { "NativeRecord", "NativeOrdinary" } : DataTypes.Concat(new[] { "Ordinary", "Container" }).ToArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var handle in md.TypeDefinitions)
        {
            var name = TypeName(handle);
            if (!native && !runtimeMode && FullValues.Contains(name))
            {
                var value = metadata.TypeFacts(handle);
                Require(value?.HasFlag(KotlinTypeFlags.Value) == true && value.ValueStorage == null
                    && value.HasFlag(KotlinTypeFlags.Object) == (name == "Missing"),
                    $"{dllPath}: incorrect full value representation on {name}");
            }
            if (!expected.Contains(name)) continue;
            seen.Add(name);
            var facts = metadata.TypeFacts(handle);
            if (native)
            {
                Require(facts is null, $"{dllPath}: native type {name} acquired Kotlin metadata");
                continue;
            }
            Require(facts?.Role == KotlinTypeRole.Authored &&
                facts.HasFlag(KotlinTypeFlags.Object) == (!runtimeMode && name == "Token"),
                $"{dllPath}: incorrect source role or object flag on {name}");
        }
        Require(seen.SetEquals(expected), $"{dllPath}: missing expected data-identity fixture types");
    }

    public static void Verify(string dllPath, string klibPath, bool native)
    {
        VerifyMarkers(dllPath, native);
        using var archive = ZipFile.OpenRead(klibPath);
        var classes = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal)).SelectMany(entry =>
        {
            using var input = entry.Open();
            var fragment = KlibFixture.Read(input);
            string Name(int index)
            {
                var row = fragment.QualifiedNames.QualifiedName[index];
                var shortName = fragment.Strings.String[row.ShortName];
                return row.ParentQualifiedName >= 0 ? Name(row.ParentQualifiedName) + "." + shortName : shortName;
            }
            return fragment.Class.Select(type => (Name: Name(type.FqName), Type: type)).ToArray();
        }).ToDictionary(row => row.Name, row => row.Type, StringComparer.Ordinal);
        foreach (var name in native ? new[] { "DataIdentityNative.NativeRecord", "DataIdentityNative.NativeOrdinary" }
            : DataTypes.Select(name => Package + name).Concat(new[] { Package + "Ordinary", Package + "Container" }))
        {
            Require(classes.TryGetValue(name, out var type), $"{klibPath}: missing {name}");
            Require(((type!.Flags & (1 << 10)) != 0) == (!native && DataTypes.Contains(name[Package.Length..])),
                $"{klibPath}: incorrect IS_DATA on {name}");
        }
        if (native) return;
        foreach (var name in FullValues)
        {
            var value = classes[Package + name];
            Require((value.Flags & (1 << 13)) != 0 && !value.HasInlineClassUnderlyingPropertyName
                && (((value.Flags >> 6) & 7) == 5) == (name == "Missing"),
                $"{klibPath}: incorrect full value representation on {name}");
        }
        var point = classes[Package + "Point"];
        Require(point.Constructor.Count == 2 && point.Constructor.Count(ctor => (ctor.Flags & (1 << 4)) == 0) == 1,
            "data class lost primary/secondary constructor identity");
        Require(classes[Package + "Box"].TypeParameter.Count == 1, "generic data class lost its type parameter");
    }

    static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
