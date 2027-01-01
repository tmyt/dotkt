extern alias BirBackend;

using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using DotKt.Bir;
using DotKt.Klib.Metadata;

// The frontend can select these definitions into a user's published code.
// The KLIB identifies the roots; the selected SDK owns their bindings.
internal static class StdlibPortableRoots
{
    const string Call = "dotkt.method";
    const string Mutate = "dotkt.mutator";
    const string Equality = "dotkt.stdlibContractReference";

    sealed record Root(string Key, string Role, string Reason);
    sealed record MemberSelection(string Owner, string? Name, string? Accessor, int Arity);
    sealed record Selection(string Operand, string Role, string Reason, bool Constructor, bool Defaults,
        MemberSelection? Member);
    static readonly JsonSerializerOptions Json = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
    };

    internal static void Check(string frontend, string reference, string runtime, string output, string[] baselines)
    {
        using var privatePe = new PEReader(File.OpenRead(reference));
        using var runtimePe = new PEReader(File.OpenRead(runtime));
        var metadata = privatePe.GetMetadataReader();
        var shipped = runtimePe.GetMetadataReader();
        var module = metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
        var links = StdlibLinkMap.Load(StdlibLinkMap.PathFor(reference), metadata, shipped);
        var definitions = StdlibLinkMap.LoadDefinitions(reference, module);
        static bool IsDefinition(int token, TableIndex table, int count)
        {
            var row = token & 0xffffff;
            return token >>> 24 == (int)table && row > 0 && row <= count;
        }
        bool IsMethod(int token) => IsDefinition(token, TableIndex.MethodDef, metadata.MethodDefinitions.Count);

        using var klib = ZipFile.OpenRead(frontend);
        var roots = klib.Entries.Where(entry => entry.FullName.EndsWith(".knm", StringComparison.Ordinal))
            .SelectMany(entry => {
                using var stream = entry.Open();
                return Selections(PackageFragment.Parser.ParseFrom(stream)).ToArray();
            }).Select(selection => {
                var operand = selection.Operand.AsSpan();
                if (operand.Length != 41 || operand[32] != ':' ||
                    !Guid.TryParseExact(operand[..32], "N", out var image) || image != module ||
                    !int.TryParse(operand[33..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var token) ||
                    !IsMethod(token) || !definitions.Keys.TryGetValue(token, out var key))
                    throw new InvalidDataException($"{frontend}: {selection.Reason} ({selection.Role}) has no selected stdlib definition: {selection.Operand}");
                return (Token: token, selection.Constructor, selection.Defaults, selection.Member,
                    Root: new Root(key.TokenText(), selection.Role, selection.Reason));
            }).OrderBy(selection => selection.Root.Reason, StringComparer.Ordinal).ToArray();
        var cumulative = new Dictionary<(string Key, string Role), Root>();
        foreach (var selection in roots)
            cumulative.TryAdd((selection.Root.Key, selection.Root.Role), selection.Root);
        if (cumulative.Count == 0)
            throw new InvalidDataException($"{frontend}: no exported portable stdlib selections");
        using (var executable = new StdlibExecutableOperations(metadata, reference, module))
            foreach (var (token, reason) in executable.Selections(roots.Where(selection => selection.Root.Role != Equality)
                         .Select(selection => (selection.Token, selection.Constructor, selection.Defaults, selection.Root.Reason))))
            {
                if (!definitions.Keys.TryGetValue(token, out var definition))
                    throw new InvalidDataException($"{frontend}: {reason} has no portable binding for the selected definition 0x{token:X8}");
                var key = definition.TokenText();
                var role = IsMethod(token) ? StdlibExecutableOperations.Method : StdlibExecutableOperations.Field;
                cumulative.TryAdd((key, role), new Root(key, role, reason));
            }
        var currentCount = cumulative.Count;

        // A retained binding need not still be selectable in the new frontend,
        // and an old compile-only operation may now have a runtime realization.
        var candidate = definitions.Tokens.ToDictionary(entry => entry.Key.TokenText(), entry => entry.Value, StringComparer.Ordinal);
        bool Binds(Root root) => candidate.TryGetValue(root.Key, out var token)
            && (root.Role == StdlibExecutableOperations.Field
                ? IsDefinition(token, TableIndex.Field, metadata.FieldDefinitions.Count)
                : IsMethod(token));
        foreach (var baseline in baselines)
        {
            var old = JsonSerializer.Deserialize<Root[]>(File.ReadAllText(baseline), Json)
                ?? throw new InvalidDataException($"{baseline}: expected a portable stdlib root list");
            foreach (var root in old)
            {
                if (Binds(root))
                    cumulative.TryAdd((root.Key, root.Role), root);
                else
                {
                    Console.Error.WriteLine($"{baseline} -> {reference}: {root.Reason} ({root.Role}) requires missing portable stdlib definition {root.Key}");
                    Environment.ExitCode = 1;
                }
            }
        }
        if (Environment.ExitCode != 0) return;

        var attributes = new MetadataAttributes(metadata);
        var sourceMembers = roots.Where(selection => selection.Member != null)
            .ToLookup(selection => selection.Token, selection => selection.Member!);
        foreach (var root in cumulative.Values)
        {
            if (root.Role == Equality) continue; // A callable-reference identity is not an invocation.
            var token = candidate[root.Key];
            // Load already checked each nonzero target against this runtime's
            // corresponding ECMA table. A zero entry needs independent evidence.
            if (links.Lookup(token) != 0) continue;
            if (root.Role != StdlibExecutableOperations.Field && CompileOnly(metadata, attributes,
                    (MethodDefinitionHandle)MetadataTokens.EntityHandle(token), sourceMembers[token])) continue;
            Console.Error.WriteLine($"{reference} -> {runtime}: {root.Reason} ({root.Role}) has no current realization for portable stdlib definition {root.Key}");
            Environment.ExitCode = 1;
        }
        if (Environment.ExitCode != 0) return;

        // Advancing the cumulative pin must not discard keys the current
        // frontend no longer emits but previous writers could publish.
        var ledger = cumulative.Values.OrderBy(root => root.Key, StringComparer.Ordinal)
            .ThenBy(root => root.Role, StringComparer.Ordinal);
        File.WriteAllText(output, JsonSerializer.Serialize(ledger, Json) + "\n");
        Console.WriteLine($"{Path.GetFileName(frontend)}: {currentCount} current and {cumulative.Count - currentCount} retained portable stdlib roots");
    }

    static bool CompileOnly(MetadataReader metadata, MetadataAttributes attributes, MethodDefinitionHandle handle,
        IEnumerable<MemberSelection> sourceMembers)
    {
        bool LocalMarker(EntityHandle declaration, string marker) =>
            attributes.Applications(declaration, marker)
                .Any(application => application.Type.Kind == HandleKind.TypeDefinition);

        if (LocalMarker(handle, "kotlin.clr.ClrIntrinsic") || LocalMarker(handle, "kotlin.clr.ClrProperty")
            || LocalMarker(handle, "kotlin.clr.ClrConv") || LocalMarker(handle, "kotlin.clr.ClrArrayFactory"))
            return true;

        var method = metadata.GetMethodDefinition(handle);
        if ((method.Attributes & MethodAttributes.Static) != 0) return false;
        var owner = method.GetDeclaringType();
        if (LocalMarker(handle, BirBackend::ValueRepresentationLowering.MemberAttribute)
            && LocalMarker(owner, BirBackend::ValueRepresentationLowering.TypeAttribute)) return true;
        var alias = LocalMarker(owner, "kotlin.clr.ClrTypeAlias") &&
            attributes.Find(owner, "kotlin.clr.ClrTypeAlias")?.StringValue is { Length: > 0 };
        const MethodAttributes ctor = MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;
        if ((method.Attributes & ctor) == ctor && metadata.StringComparer.Equals(method.Name, ".ctor"))
            return alias || sourceMembers.Distinct().ToArray() is [{ Name: null } constructor]
                && BirBackend::AliasHelperHoist.IsNativeArrayOwner(constructor.Owner);
        if (!alias) return false;

        if ((metadata.GetTypeDefinition(owner).Attributes & TypeAttributes.Interface) != 0)
        {
            // An abstract aliased declaration is a dispatch obligation, not a body.
            if ((method.Attributes & MethodAttributes.Abstract) != 0) return true;
            // Aliasing alone does not realize a concrete default. The same compiler
            // selector must recognize the exact source entry carried by the KLIB.
            return sourceMembers.Distinct().ToArray() is [{ Name: not null } selected]
                && BirBackend::MemberCallSubstitution.IsMapDefaultOwner(selected.Owner, out var mutable)
                && BirBackend::MemberCallSubstitution.MapDefaultHelper(selected.Name, selected.Accessor, selected.Arity, mutable) != null;
        }

        if (attributes.TypeFacts(owner) is not { ValueStorage: { } storage } facts || !facts.HasFlag(KotlinTypeFlags.Value))
            return false;
        _ = attributes.SelectedValueField(owner, storage);
        const MethodAttributes virtualSlot = MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.Abstract;
        return storage.GetterToken == MetadataTokens.GetToken(handle)
            || (method.Attributes & virtualSlot) == MethodAttributes.Virtual;
    }

    static IEnumerable<Selection> Selections(PackageFragment fragment)
    {
        var classes = fragment.Class.ToDictionary(klass => klass.FqName);
        string Name(int id) => fragment.Strings.String[id];
        QualifiedNameTable.Types.QualifiedName Part(int id) => fragment.QualifiedNames.QualifiedName[id];

        // The qualified-name table explicitly links enclosing source classes.
        // A compiler selector may inspect the original source operation, but
        // only the explicit KLIB link can identify the selected MethodDef.
        string Path(int id) => id < 0 ? "" : Qualify(Path(Part(id).ParentQualifiedName), Name(Part(id).ShortName));
        static string Qualify(string owner, string name) => owner.Length == 0 ? name : $"{owner}.{name}";
        bool Published(int flags, IEnumerable<Annotation> annotations) => FirCallableTypes.Visibility(flags) switch {
            "protected" or "public" => true,
            "internal" => annotations.Any(annotation => Path(annotation.Id) == "kotlin.PublishedApi"),
            _ => false,
        };
        bool VisibleClass(Class klass)
        {
            if (!Published(klass.Flags, klass.ClassAnnotation)) return false;
            var parent = Part(klass.FqName).ParentQualifiedName;
            return parent < 0 || Part(parent).Kind == QualifiedNameTable.Types.QualifiedName.Types.Kind.Package
                || VisibleClass(classes[parent]);
        }

        IEnumerable<Selection> Links(IEnumerable<CompilerPluginData> entries, string reason, bool call,
            bool mutate = false, bool equality = false, bool constructor = false, bool defaults = false,
            MemberSelection? member = null)
        {
            foreach (var entry in entries)
            {
                var role = Name(entry.PluginId);
                if (role == Call && call || role == Mutate && mutate || role == Equality && equality)
                    yield return new(entry.Data.ToStringUtf8(), role, reason, constructor, defaults,
                        role == Call ? member : role == Mutate && member != null ? member with { Accessor = "set", Arity = 1 } : null);
            }
        }

        IEnumerable<Selection> Members(string owner, IEnumerable<Function> functions,
            IEnumerable<Property> properties)
        {
            const int declaresDefault = 1 << 1;
            foreach (var fn in functions.Where(fn => Published(fn.Flags, fn.FunctionAnnotation)))
                foreach (var link in Links(fn.CompilerPluginData, Qualify(owner, Name(fn.Name)), true,
                             equality: true, defaults: fn.ValueParameter.Any(parameter => (parameter.Flags & declaresDefault) != 0),
                             member: new(owner, Name(fn.Name), null, fn.ValueParameter.Count)))
                    yield return link;
            foreach (var property in properties.Where(property => Published(property.Flags, property.PropertyAnnotation)))
            {
                bool Getter() => Published(property.HasGetterFlags ? property.GetterFlags : property.Flags,
                    property.PropertyAnnotation.Concat(property.PropertyGetterAnnotation));
                bool Setter() => Published(property.HasSetterFlags ? property.SetterFlags : property.Flags,
                    property.PropertyAnnotation.Concat(property.PropertySetterAnnotation));
                foreach (var link in Links(property.CompilerPluginData, Qualify(owner, Name(property.Name)), Getter(), Setter(),
                             member: new(owner, Name(property.Name), "get", 0)))
                    yield return link;
            }
        }

        if (fragment.Package is { } package)
            foreach (var link in Members(fragment.FqName, package.Function, package.Property)) yield return link;
        foreach (var klass in fragment.Class.Where(VisibleClass))
        {
            var owner = Path(klass.FqName);
            foreach (var link in Members(owner, klass.Function, klass.Property)) yield return link;
            foreach (var ctor in klass.Constructor.Where(ctor => Published(ctor.Flags, ctor.ConstructorAnnotation)))
                foreach (var link in Links(ctor.CompilerPluginData, $"{owner} constructor", true, constructor: true,
                             member: new(owner, null, null, ctor.ValueParameter.Count))) yield return link;
        }
    }
}
