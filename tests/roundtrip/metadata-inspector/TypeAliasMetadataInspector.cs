using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Klib.Metadata;

// Boundary assertions complement execution: mutually compatible producer/consumer mistakes must not hide a
// malformed saved PE, missing declaration information, or an accidentally materialized CLR alias class.
internal static class TypeAliasMetadataInspector
{
    public static void Verify(string dllPath, string klibPath, string? consumerPath = null)
    {
        using var stream = File.OpenRead(dllPath);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();
        var declarations = AssemblyScanner.ReadDeclarations(new MetadataAttributes(md)).Parts;
        VerifyCarrierDefinition(md, md.TypeDefinitions.Select(md.GetTypeDefinition).Single(type =>
            md.GetString(type.Namespace) + "." + md.GetString(type.Name) == CompilerCarrierCatalog.KotlinMetadata));
        {
            using var archive = ZipFile.OpenRead(klibPath);
            var fragments = archive.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
                .Select(entry => { using var input = entry.Open(); return KlibFixture.Read(input); })
                .ToArray();
            using (var manifest = new StreamReader(archive.GetEntry("default/manifest")!.Open()))
            {
                if (manifest.ReadToEnd().Split('\n').Contains("dotkt_string_table_codec=utf16le-base64-indexed"))
                    foreach (var fragment in fragments)
                    {
                        var indexes = fragment.Strings.String[^1];
                        fragment.Strings.String.RemoveAt(fragment.Strings.String.Count - 1);
                        foreach (var index in indexes.Length == 0 ? [] : indexes.Split(',').Select(int.Parse).ToArray())
                        {
                            var units = Convert.FromBase64String(fragment.Strings.String[index]);
                            Require(units.Length % 2 == 0, "malformed UTF-16 string table");
                            fragment.Strings.String[index] = new string(Enumerable.Range(0, units.Length / 2)
                                .Select(unit => (char)(units[unit * 2] | units[unit * 2 + 1] << 8)).ToArray());
                        }
                    }
            }
            static IEnumerable<(string Name, TypeAlias Alias)> Aliases(PackageFragment fragment)
            {
                foreach (var alias in fragment.Package.TypeAlias)
                    yield return (fragment.FqName + "." + fragment.Strings.String[alias.Name], alias);
                foreach (var klass in fragment.Class)
                    foreach (var alias in klass.TypeAlias)
                        yield return (QualifiedName(fragment, klass.FqName) + "." + fragment.Strings.String[alias.Name], alias);
            }
            var aliases = fragments.SelectMany(Aliases).ToDictionary(pair => pair.Name, pair => pair.Alias);
            Require(aliases.Count != 0, "missing assembly typealias declarations");
            var source = declarations.SelectMany(part => Aliases(KlibFixture.Expand(part.Message))).ToArray();
            Require(source.Length == aliases.Count, "FIR and projected alias counts differ");
            foreach (var (name, declaration) in source)
            {
                Require(declaration.Equals(aliases[name]), $"FIR alias changed in projection: {name}");
                Require(!md.TypeDefinitions.Any(handle => TypeName(md, handle) == name), "alias acquired a CLR TypeDef");
                Require(!fragments.Any(fragment => fragment.Class.Any(klass => QualifiedName(fragment, klass.FqName) == name)),
                    "alias acquired a KLIB class declaration");
            }

            var regular = fragments.SingleOrDefault(fragment => fragment.FqName == "roundtrip.aliases"
                && fragment.Package.TypeAlias.Any(alias => fragment.Strings.String[alias.Name] == "Text"));
            if (regular != null)
            {
                TypeAlias Alias(string name) => regular.Package.TypeAlias.Single(alias => regular.Strings.String[alias.Name] == name);
                Require(Alias("NullableText").ExpandedType.Nullable, "nullable expansion was lost");
                Require(Alias("TextChain").UnderlyingType.HasTypeAliasName &&
                    QualifiedName(regular, Alias("TextChain").UnderlyingType.TypeAliasName) == "roundtrip.aliases.Text",
                    "underlying alias chain was flattened");
                Require(Alias("Values").TypeParameter.Single().Id == 0 &&
                    Alias("Values").ExpandedType.Argument.Single().Type.TypeParameter == 0, "alias-owned parameter frame changed");
                Require(Alias("Values").TypeParameter.Single().TypeParameterAnnotation.Any(annotation =>
                    QualifiedName(regular, annotation.Id) == "roundtrip.aliases.AliasParameterMark"),
                    "alias parameter annotation was lost");
                Require(Alias("AnyValues").ExpandedType.Argument.Single().Projection ==
                    DotKt.Klib.Metadata.Type.Types.Argument.Types.Projection.Star, "star projection changed");
                Require(Alias("Suspended").ExpandedType.Flags == 1, "suspend function type flag was lost");
                Require(Alias("Callback").ExpandedType.TypeAnnotation.Any(annotation =>
                    QualifiedName(regular, annotation.Id) == "kotlin.ExtensionFunctionType"), "extension receiver metadata was lost");
                var deprecated = Alias("DeprecatedText").Annotation.Single(annotation =>
                    QualifiedName(regular, annotation.Id) == "kotlin.Deprecated");
                var message = deprecated.Argument.Single(argument => regular.Strings.String[argument.NameId] == "message");
                Require(regular.Strings.String[message.Value.StringValue] == "Use Text instead", "alias annotation argument changed");
                var utf16 = Alias("Utf16Text");
                var textMark = utf16.Annotation.Single();
                var text = textMark.Argument.Single(argument => regular.Strings.String[argument.NameId] == "value").Value;
                Require(regular.Strings.String[text.StringValue] == "prefix\ud800middle\udc00suffix😀\0",
                    "typealias annotation UTF-16 units changed through DLL/KLIB");
                var texts = textMark.Argument.Single(argument => regular.Strings.String[argument.NameId] == "texts").Value;
                Require(texts.ArrayElement.Select(value => regular.Strings.String[value.StringValue]).SequenceEqual(
                    new[] { "", "\ud800", "\udc00", "😀", "κ", "\0", "ANg=" }), "annotation array String units changed");
                Require(regular.Strings.String[utf16.ExpandedType.TypeAnnotation.Single().Argument.Single().Value.StringValue] == "\ud800",
                    "type-use annotation UTF-16 units changed");
                Require(regular.Strings.String[Alias("Utf16Values").TypeParameter.Single().TypeParameterAnnotation
                    .Single().Argument.Single().Value.StringValue] == "\udc00", "parameter annotation UTF-16 units changed");
                if (consumerPath != null)
                {
                    using var consumerStream = File.OpenRead(consumerPath);
                    using var consumer = new PEReader(consumerStream);
                    var imported = AssemblyScanner.ReadDeclarations(new MetadataAttributes(consumer.GetMetadataReader())).Parts
                        .Select(part => KlibFixture.Expand(part.Message)).Single(part => part.FqName == "roundtriptests.aliases"
                            && part.Package.TypeAlias.Any(alias => part.Strings.String[alias.Name] == "ImportedUtf16Text"));
                    var row = imported.Package.TypeAlias.Single(alias => imported.Strings.String[alias.Name] == "ImportedUtf16Text");
                    var application = row.ExpandedType.TypeAnnotation.Single(annotation =>
                        QualifiedName(imported, annotation.Id) == "roundtrip.aliases.AliasTextMark");
                    Require(imported.Strings.String[application.Argument.Single().Value.StringValue] == "\ud800",
                        "consumer metadata lost the imported annotation's original UTF-16 unit");
                }
                Require(!md.TypeDefinitions.Select(md.GetTypeDefinition).Any(type =>
                    md.GetString(type.Namespace) == "roundtrip.aliases" && md.GetString(type.Name) == "TypeAliasesKt"),
                    "alias-only file acquired a CLR facade");
                Require(!md.TypeDefinitions.Any(handle => TypeName(md, handle) == "roundtrip.aliases.only.OnlyAliasKt"),
                    "alias-only package acquired a CLR facade");
                Require(fragments.SelectMany(part => part.Class.Where(klass => QualifiedName(part, klass.FqName) == "roundtrip.aliases.AliasOwner")).Single()
                    .TypeAlias.Count == 2, "nested-only file lost aliases");
            }
            var actualParts = fragments.Where(fragment => fragment.FqName == "roundtrip.actualalias").ToArray();
            if (actualParts.Length != 0)
            {
                foreach (var name in new[] { "Cancellation", "CommonCancellation" })
                {
                    var actual = actualParts.Single(f => f.Package.TypeAlias.Any(a => f.Strings.String[a.Name] == name));
                    var alias = actual.Package.TypeAlias.Single(alias => actual.Strings.String[alias.Name] == name);
                    Require(QualifiedName(actual, alias.ExpandedType.ClassName) == "kotlin.coroutines.cancellation.CancellationException",
                        "actualized alias no longer expands to the canonical exception");
                }
            }
        }
    }

    static void VerifyCarrierDefinition(MetadataReader md, TypeDefinition carrier)
    {
        Require((carrier.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.NotPublic &&
            (carrier.Attributes & TypeAttributes.Sealed) != 0, "carrier must be internal and sealed");
        var attributes = carrier.GetCustomAttributes().Select(md.GetCustomAttribute).ToArray();
        Require(attributes.Any(attribute => AttributeName(md, attribute) == "System.Runtime.CompilerServices.CompilerGeneratedAttribute"),
            "carrier lost CompilerGenerated provenance");
        var usage = attributes.Single(attribute => AttributeName(md, attribute) == "System.AttributeUsageAttribute");
        var blob = md.GetBlobReader(usage.Value);
        Require(blob.ReadUInt16() == 1 && blob.ReadInt32() == (int)AttributeTargets.Assembly && blob.ReadUInt16() == 2,
            "carrier AttributeUsage must target Assembly with two named properties");
        var values = new Dictionary<string, bool>();
        for (var index = 0; index < 2; index++)
        {
            Require(blob.ReadByte() == 0x54 && blob.ReadByte() == 0x02, "AttributeUsage named property must be Boolean");
            values.Add(blob.ReadSerializedString()!, blob.ReadByte() != 0);
        }
        Require(!values.GetValueOrDefault("AllowMultiple") && values.TryGetValue("Inherited", out var inherited) && !inherited &&
            blob.RemainingBytes == 0, "carrier AttributeUsage must not allow repetition or inheritance");
    }

    static string AttributeName(MetadataReader md, CustomAttribute attribute) => TypeName(md,
        attribute.Constructor.Kind == HandleKind.MethodDefinition
            ? md.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType()
            : md.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent);

    static string TypeName(MetadataReader md, EntityHandle handle)
    {
        if (handle.Kind == HandleKind.TypeDefinition)
        {
            var type = md.GetTypeDefinition((TypeDefinitionHandle)handle);
            var owner = type.GetDeclaringType();
            return owner.IsNil ? md.GetString(type.Namespace) + "." + md.GetString(type.Name)
                : TypeName(md, owner) + "." + md.GetString(type.Name);
        }
        var reference = md.GetTypeReference((TypeReferenceHandle)handle);
        return reference.ResolutionScope.Kind == HandleKind.TypeReference
            ? TypeName(md, reference.ResolutionScope) + "." + md.GetString(reference.Name)
            : md.GetString(reference.Namespace) + "." + md.GetString(reference.Name);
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
