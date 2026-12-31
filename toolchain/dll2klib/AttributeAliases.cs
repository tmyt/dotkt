using System.Globalization;
using System.IO.Compression;
using System.Text;
using DotKt.Klib.Metadata;
using Google.Protobuf;
using KType = DotKt.Klib.Metadata.Type;
using QNameKind = DotKt.Klib.Metadata.QualifiedNameTable.Types.QualifiedName.Types.Kind;

internal readonly record struct PackageClassifier(string Package, string Name, string Owner = "");

// These are projected ClassIds and their declaring authority, not CLR names or
// metadata row-order keys. The target has already been selected by projection.
internal sealed record AttributeAliasTarget(PackageClassifier Full, string ShortName, string Assembly)
{
    internal PackageClassifier Short => Full with { Name = ShortName };
}

internal sealed record AttributeViewAlias(string Name, int NameRow, int ShortRow);
internal sealed record AttributeViewCandidate(int ClassRow, int ParentRow, string Canonical, AttributeViewAlias[]? Aliases);
internal sealed partial record Fragment
{
    internal AttributeViewCandidate[] AttributeViews { get; init; } = [];
}

internal sealed record ProjectedAttributeView(string Part, PackageClassifier Address, string Assembly,
    AttributeViewCandidate Candidate);
internal sealed record AttributeViewPublication(string Part, int ClassRow, int ParentRow, string Name, int[] Aliases);
internal sealed record AttributePublication(AttributeAliasTarget[] Aliases, AttributeViewPublication[] Views)
{
    internal static readonly AttributePublication Empty = new([], []);

    internal bool SameAs(AttributePublication other) =>
        Aliases.SequenceEqual(other.Aliases) && Views.Length == other.Views.Length &&
        Views.Zip(other.Views).All(pair => pair.First.Part == pair.Second.Part &&
            pair.First.ClassRow == pair.Second.ClassRow && pair.First.ParentRow == pair.Second.ParentRow &&
            pair.First.Name == pair.Second.Name && pair.First.Aliases.SequenceEqual(pair.Second.Aliases));
}

internal sealed record AttributeAliasSurface(
    PackageClassifier[] Classifiers,
    AttributeAliasTarget[] Targets,
    ProjectedAttributeView[] Views,
    bool IndexedStrings)
{
    internal static readonly AttributeAliasSurface Empty = new([], [], [], false);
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
        var views = new List<ProjectedAttributeView>();
        var partIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var fragment in fragments)
        {
            var (package, message) = fragment;
            var partIndex = partIndices.GetValueOrDefault(package);
            partIndices[package] = partIndex + 1;
            var strings = message.Strings.String;
            var names = message.QualifiedNames.QualifiedName;
            var synthetic = fragment.AttributeViews.Select(candidate => candidate.ClassRow).ToHashSet();
            string OwnerPath(int index) => index < 0 || names[index].Kind != QNameKind.Class ? ""
                : OwnerPath(names[index].ParentQualifiedName) + '\0' + strings[names[index].ShortName];
            foreach (var candidate in fragment.AttributeViews)
                views.Add(new(Program.PackagePartPath(package, partIndex),
                    new(package, candidate.Canonical, OwnerPath(candidate.ParentRow)), assembly, candidate));
            foreach (var alias in message.Package.TypeAlias)
                classifiers.Add(new(package, strings[alias.Name]));
            foreach (var klass in message.Class)
            {
                if (synthetic.Contains(klass.FqName)) continue;
                var row = names[klass.FqName];
                if (row.Kind != QNameKind.Class) continue;
                var name = strings[row.ShortName];
                var full = new PackageClassifier(package, name, OwnerPath(row.ParentQualifiedName));
                classifiers.Add(full);
                foreach (var alias in klass.TypeAlias)
                    classifiers.Add(new(package, strings[alias.Name], OwnerPath(klass.FqName)));
                if (full.Owner.Length != 0 || (explicitNativeClasses is not null && !explicitNativeClasses.Contains(klass)) ||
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
                .ThenBy(name => name.Owner, StringComparer.Ordinal).ThenBy(name => name.Name, StringComparer.Ordinal).ToArray(),
            targets.OrderBy(target => target.Full.Package, StringComparer.Ordinal)
                .ThenBy(target => target.ShortName, StringComparer.Ordinal).ToArray(),
            views.OrderBy(view => view.Part, StringComparer.Ordinal)
                .ThenBy(view => view.Candidate.ClassRow).ToArray(),
            false);
    }

    internal static Dictionary<string, AttributePublication> Select(
        IEnumerable<Dll2KlibProjectionInput> inputs)
    {
        var owners = inputs.Where(input =>
            input.AttributeAliases.Targets.Length != 0 || input.AttributeAliases.Views.Length != 0).ToArray();
        if (owners.Length == 0) return new(StringComparer.Ordinal);
        var declarations = inputs.SelectMany(input => input.AttributeAliases.Classifiers)
            .GroupBy(name => name).ToDictionary(group => group.Key, group => group.Count());
        var views = owners.SelectMany(owner => owner.AttributeAliases.Views).ToArray();
        var provisional = views.Select(view => view.Address).ToHashSet();
        if (provisional.Count != views.Length)
            throw new InvalidDataException("Multiple CLR annotation views have the same declaration identity");
        // Canonical view spellings are injective before collision escape.
        // A real class always wins; an escape cannot take another provisional
        // spelling or assign ownership based on the input traversal order.
        var admitted = views.ToDictionary(view => view, view =>
        {
            var name = view.Address;
            while (declarations.ContainsKey(name) || name != view.Address && provisional.Contains(name))
                name = name with { Name = name.Name.Insert(name.Name.Length - Suffix.Length, "_") };
            return name;
        });
        foreach (var name in admitted.Values)
            if (!declarations.TryAdd(name, 1))
                throw new InvalidDataException("Multiple CLR annotation views have the same admitted name");

        var claims = new Dictionary<PackageClassifier, int>();
        foreach (var target in owners.SelectMany(owner => owner.AttributeAliases.Targets))
            Claim(target.Short);
        foreach (var view in views)
        {
            if (view.Candidate.Aliases is not { } offered) continue;
            var names = offered.SelectMany(alias => Prefixes(alias.Name)).ToHashSet(StringComparer.Ordinal);
            if (view.Address.Owner.Length == 0)
                names.Add(admitted[view].Name[..^Suffix.Length]);
            foreach (var name in names)
                Claim(view.Address with { Name = name });
        }
        return owners.ToDictionary(owner => owner.Path, Publish, StringComparer.Ordinal);

        void Claim(PackageClassifier name) => claims[name] = claims.GetValueOrDefault(name) + 1;
        bool Available(PackageClassifier name) => claims.GetValueOrDefault(name) == 1 && !declarations.ContainsKey(name);
        static IEnumerable<string> Prefixes(string full)
        {
            yield return full;
            var shortName = full[..^Suffix.Length];
            if (IsIdentifier(shortName)) yield return shortName;
        }
        AttributePublication Publish(Dll2KlibProjectionInput owner)
        {
            // Unmodified K2 cannot distinguish same-named full declarations by assembly.
            var aliases = owner.AttributeAliases.Targets.Where(target =>
                Available(target.Short) && declarations.GetValueOrDefault(target.Full) == 1).ToList();
            var publishedViews = new List<AttributeViewPublication>();
            foreach (var view in owner.AttributeAliases.Views)
            {
                var full = admitted[view];
                var nestedAliases = new List<int>();
                if (full.Owner.Length == 0 && view.Candidate.Aliases != null)
                    Offer(full.Name[..^Suffix.Length], -1);
                var convenience = view.Candidate.Aliases?.FirstOrDefault(alias =>
                    Available(full with { Name = alias.Name }));
                if (convenience != null)
                {
                    Offer(convenience.Name, convenience.NameRow);
                    Offer(convenience.Name[..^Suffix.Length], convenience.ShortRow);
                }
                publishedViews.Add(new(view.Part, view.Candidate.ClassRow, view.Candidate.ParentRow, full.Name,
                    nestedAliases.ToArray()));

                void Offer(string name, int row)
                {
                    if (!IsIdentifier(name) || !Available(full with { Name = name })) return;
                    if (full.Owner.Length == 0)
                        aliases.Add(new(full, name, view.Assembly));
                    else nestedAliases.Add(row);
                }
            }
            return new(aliases.OrderBy(alias => alias.Full.Package, StringComparer.Ordinal)
                .ThenBy(alias => alias.ShortName, StringComparer.Ordinal).ToArray(), publishedViews.ToArray());
        }
    }

    internal static void WriteParts(string archive, AttributePublication before, AttributePublication after, bool indexedStrings)
    {
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Update);
        RewriteViews(zip, before.Views, after.Views);
        foreach (var package in before.Aliases.Select(target => target.Full.Package).Distinct(StringComparer.Ordinal))
            zip.GetEntry(PartPath(package))!.Delete();
        foreach (var group in after.Aliases.GroupBy(target => target.Full.Package, StringComparer.Ordinal))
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

    private static void RewriteViews(ZipArchive zip, AttributeViewPublication[] before, AttributeViewPublication[] after)
    {
        foreach (var part in after.GroupBy(view => view.Part, StringComparer.Ordinal))
        {
            var entry = zip.GetEntry(part.Key)!;
            PackageFragment fragment;
            using (var stream = entry.Open()) fragment = PackageFragment.Parser.ParseFrom(stream);
            var parents = fragment.Class.ToDictionary(klass => klass.FqName);
            foreach (var view in before.Where(view => view.Part == part.Key && view.Aliases.Length != 0))
            {
                var aliases = parents[view.ParentRow].TypeAlias;
                foreach (var row in view.Aliases)
                    aliases.Remove(aliases.Single(alias => alias.Name == row && alias.ExpandedType.ClassName == view.ClassRow));
            }
            foreach (var view in part)
            {
                var name = fragment.QualifiedNames.QualifiedName[view.ClassRow].ShortName;
                fragment.Strings.String[name] = view.Name;
                foreach (var row in view.Aliases)
                {
                    var type = new KType { ClassName = view.ClassRow };
                    parents[view.ParentRow].TypeAlias.Add(new TypeAlias
                    {
                        Flags = parents[view.ClassRow].Flags & 0xE,
                        Name = row,
                        UnderlyingType = type,
                        ExpandedType = type,
                    });
                }
            }
            using var output = entry.Open();
            output.SetLength(0);
            fragment.WriteTo(output);
        }
    }

    private static string PartPath(string package) => $"{Program.PackageDirectory(package)}/{PartName}";

    internal static bool IsIdentifier(string text)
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
