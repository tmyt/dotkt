using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotKt.Klib.Metadata;

internal static class TypeVisibilityMetadataInspector
{
    const string Package = "roundtrip.publishedexistential";

    public static void VerifyNativeInternal(string dllPath, string klibPath)
    {
        const string scope = "roundtrip.nativetypeaccess";
        using var pe = new PEReader(File.OpenRead(dllPath));
        var md = pe.GetMetadataReader();
        var metadata = new MetadataAttributes(md);
        using var archive = ZipFile.OpenRead(klibPath);
        var fragment = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
            .Select(entry => { using var input = entry.Open(); return PackageFragment.Parser.ParseFrom(input); })
            .Single(fragment => fragment.Package != null && QualifiedName(fragment, fragment.Package.PackageFqName) == scope);
        foreach (var (name, access, carrier) in new[] {
            ("Host.Nested", TypeAttributes.NestedAssembly, false),
            ("Host.Published", TypeAttributes.NestedPublic, true),
            ("TopLevel", TypeAttributes.NotPublic, true),
        })
        {
            var handle = md.TypeDefinitions.Single(handle => TypeName(md, handle) == scope + "." + name);
            var type = md.GetTypeDefinition(handle);
            Require((type.Attributes & TypeAttributes.VisibilityMask) == access, name + ": changed CLR visibility");
            Require(metadata.TypeFacts(handle)?.Visibility == (carrier ? "internal" : null), name + ": incorrect Kotlin visibility delta");
            var klass = fragment.Class.Single(klass => QualifiedName(fragment, klass.FqName) == scope + "." + name);
            Require((klass.Flags & 14) == 0, name + ": Kotlin visibility is no longer internal");
        }
        Require(!fragment.Class.Any(klass => QualifiedName(fragment, klass.FqName) == scope + ".Host.Hidden"),
            "private nested type was exposed as a Kotlin declaration");
        Require(!fragment.Class.Any(klass => QualifiedName(fragment, klass.FqName) == scope + ".GenericHost.HiddenFromStaticCarrier"),
            "private type moved to a static carrier was exposed as a Kotlin declaration");
        var internalKlass = fragment.Class.Single(klass => QualifiedName(fragment, klass.FqName) ==
            scope + ".GenericHost.InternalFromStaticCarrier");
        Require((internalKlass.Flags & 14) == 0, "relocated authored internal type changed visibility");
        var moved = md.TypeDefinitions.Single(handle =>
            md.StringComparer.Equals(md.GetTypeDefinition(handle).Name, "HiddenFromStaticCarrier"));
        Require((md.GetTypeDefinition(moved).Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.NestedAssembly &&
                metadata.TypeFacts(moved)?.Visibility == "private",
            "relocated private type lost its Kotlin visibility delta");
    }

    public static void Verify(string dllPath, string klibPath)
    {
        using var stream = File.OpenRead(dllPath);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();
        var metadata = new MetadataAttributes(md);
        using var archive = ZipFile.OpenRead(klibPath);
        var fragments = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
            .Select(entry => { using var input = entry.Open(); return PackageFragment.Parser.ParseFrom(input); }).ToArray();
        var fragment = fragments.Single(fragment => QualifiedName(fragment, fragment.Package.PackageFqName) == Package);
        foreach (var name in new[] { "PublishedCell", "PublishedContract", "PublishedImplementation",
            "PublishedObject", "PublicPublishedVisibilityControl.Nested", "PublishedEnum" })
        {
            var handle = md.TypeDefinitions.Single(handle => TypeName(md, handle) == Package + "." + name);
            var type = md.GetTypeDefinition(handle);
            Require((type.Attributes & TypeAttributes.VisibilityMask) ==
                (type.GetDeclaringType().IsNil ? TypeAttributes.Public : TypeAttributes.NestedPublic),
                name + ": inline ABI lost CLR public access");
            Require(metadata.TypeFacts(handle)?.Visibility == "internal", name + ": source visibility changed");
            var klass = fragment.Class.Single(klass => QualifiedName(fragment, klass.FqName) == Package + "." + name);
            Require((klass.Flags & 14) == 0, name + ": source visibility became public in KLIB");
        }
        var control = fragment.Class.Single(klass => QualifiedName(fragment, klass.FqName) ==
            Package + ".PublicPublishedVisibilityControl");
        Require((control.Flags & 14) == 6, "ordinary public declaration lost visibility");
    }

    static string TypeName(MetadataReader md, TypeDefinitionHandle handle)
    {
        var type = md.GetTypeDefinition(handle);
        var name = md.GetString(type.Name).Split('`')[0];
        return type.GetDeclaringType().IsNil ? md.GetString(type.Namespace) + "." + name
            : TypeName(md, type.GetDeclaringType()) + "." + name;
    }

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
