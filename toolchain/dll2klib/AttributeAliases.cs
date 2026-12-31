using System.Globalization;
using System.IO.Compression;
using System.Text;
using DotKt.Klib.Metadata;
using Google.Protobuf;
using KType = DotKt.Klib.Metadata.Type;
using QNameKind = DotKt.Klib.Metadata.QualifiedNameTable.Types.QualifiedName.Types.Kind;

internal readonly record struct PackageClassifier(string Package, string Name);

// These are projected ClassIds and their declaring authority, not CLR names or
// metadata row-order keys. The target has already been selected by projection.
internal sealed record AttributeAliasTarget(PackageClassifier Full, string ShortName, string Assembly)
{
    internal PackageClassifier Short => new(Full.Package, ShortName);
}

internal sealed record AttributeAliasSurface(
    PackageClassifier[] Classifiers,
    AttributeAliasTarget[] Targets,
    bool IndexedStrings)
{
    internal static readonly AttributeAliasSurface Empty = new([], [], false);
}

internal static class AttributeAliases
{
    private const string Suffix = "Attribute";
    // Base parts always have a numeric index followed by '_'. This reserved
    // part name lets a cache update replace just the aliases.
    private const string PartName = "dotkt_attribute_aliases.knm";

    internal static AttributeAliasSurface Discover(
        IReadOnlyList<Fragment> fragments, string assembly, IReadOnlySet<Class>? explicitNativeClasses)
    {
        var classifiers = new List<PackageClassifier>();
        var targets = new List<AttributeAliasTarget>();
        foreach (var (package, message) in fragments)
        {
            var strings = message.Strings.String;
            var names = message.QualifiedNames.QualifiedName;
            foreach (var alias in message.Package.TypeAlias)
                classifiers.Add(new(package, strings[alias.Name]));
            foreach (var klass in message.Class)
            {
                var row = names[klass.FqName];
                if (row.Kind != QNameKind.Class ||
                    row.ParentQualifiedName >= 0 && names[row.ParentQualifiedName].Kind != QNameKind.Package)
                    continue;
                var name = strings[row.ShortName];
                var full = new PackageClassifier(package, name);
                classifiers.Add(full);
                if ((explicitNativeClasses is not null && !explicitNativeClasses.Contains(klass)) ||
                    klass.TypeParameter.Count != 0 || !Flags.IsPublicAnnotationClass(klass.Flags) ||
                    !name.EndsWith(Suffix, StringComparison.Ordinal))
                    continue;
                var shortName = name[..^Suffix.Length];
                if (IsIdentifier(shortName))
                    targets.Add(new(full, shortName, assembly));
            }
        }
        return new(
            classifiers.OrderBy(name => name.Package, StringComparer.Ordinal)
                .ThenBy(name => name.Name, StringComparer.Ordinal).ToArray(),
            targets.OrderBy(target => target.Full.Package, StringComparer.Ordinal)
                .ThenBy(target => target.ShortName, StringComparer.Ordinal).ToArray(),
            false);
    }

    internal static Dictionary<string, AttributeAliasTarget[]> Select(
        IEnumerable<Dll2KlibProjectionInput> inputs)
    {
        var owners = inputs.Where(input => input.AttributeAliases.Targets.Length != 0).ToArray();
        if (owners.Length == 0) return new(StringComparer.Ordinal);
        var claims = new Dictionary<PackageClassifier, int>();
        var declarations = new Dictionary<PackageClassifier, int>();
        foreach (var target in owners.SelectMany(owner => owner.AttributeAliases.Targets))
        {
            claims[target.Short] = claims.GetValueOrDefault(target.Short) + 1;
            declarations.TryAdd(target.Short, 0);
            declarations.TryAdd(target.Full, 0);
        }
        foreach (var name in inputs.SelectMany(input => input.AttributeAliases.Classifiers))
            if (declarations.TryGetValue(name, out var count))
                declarations[name] = count + 1;

        // A duplicate full name is unsafe even if only one of the declarations
        // claims the short name: unmodified K2 cannot see assembly authority.
        return owners.ToDictionary(owner => owner.Path,
            owner => owner.AttributeAliases.Targets.Where(target =>
                claims[target.Short] == 1 && declarations[target.Short] == 0 && declarations[target.Full] == 1).ToArray(),
            StringComparer.Ordinal);
    }

    internal static void WriteParts(
        string archive, IReadOnlyList<AttributeAliasTarget> before, IReadOnlyList<AttributeAliasTarget> after,
        bool indexedStrings)
    {
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Update);
        foreach (var package in before.Select(target => target.Full.Package).Distinct(StringComparer.Ordinal))
            zip.GetEntry(PartPath(package))!.Delete();
        foreach (var group in after.GroupBy(target => target.Full.Package, StringComparer.Ordinal))
        {
            var names = new NameTable();
            var fragment = new PackageFragment
            {
                FqName = group.Key,
                DeclaringAssembly = group.First().Assembly,
                IsEmpty = false,
                Package = new Package { PackageFqName = names.Package(group.Key) },
                Strings = names.Strings,
                QualifiedNames = names.QualifiedNames,
            };
            foreach (var alias in group)
            {
                var target = new KType { ClassName = names.Class(group.Key, [alias.Full.Name], alias.Assembly) };
                fragment.Package.TypeAlias.Add(new TypeAlias
                {
                    Name = names.String(alias.ShortName),
                    UnderlyingType = target,
                    ExpandedType = target,
                });
            }
            fragment.ClassifierAuthority.Add(names.ClassifierAuthorities);
            if (indexedStrings) KlibStringTables.EncodeIndexedTable(fragment.Strings);
            Program.Write(zip, PartPath(group.Key), fragment.ToByteArray());
        }
    }

    private static string PartPath(string package) => $"{Program.PackageDirectory(package)}/{PartName}";

    private static bool IsIdentifier(string text)
    {
        var first = true;
        var onlyUnderscores = true;
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value != '_')
            {
                var category = Rune.GetUnicodeCategory(rune);
                if (category is not (UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or
                    UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter) &&
                    (first || category != UnicodeCategory.DecimalDigitNumber))
                    return false;
                onlyUnderscores = false;
            }
            first = false;
        }
        return !onlyUnderscores;
    }
}
