using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using DotKt.Klib.Metadata;

// The frontend can select these definitions into a user's published code.
// The KLIB identifies the roots; the selected SDK owns their bindings.
internal static class StdlibPortableRoots
{
    const string Call = "dotkt.method";
    const string Construct = "kotlin.new";
    const string Delegate = "kotlin.base";
    const string Mutate = "dotkt.mutator";
    const string Equality = "dotkt.stdlibContractReference";

    sealed record Root(string Key, string Role, string Reason);
    static readonly JsonSerializerOptions Json = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
    };

    internal static void Check(string frontend, string reference, string runtime, string compileInputs, string output, string[] baselines)
    {
        using var privatePe = new PEReader(File.OpenRead(reference));
        using var runtimePe = new PEReader(File.OpenRead(runtime));
        var metadata = privatePe.GetMetadataReader();
        var module = metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
        var shipped = runtimePe.GetMetadataReader();
        var links = StdlibLinkMap.Load(StdlibLinkMap.PathFor(reference), metadata, shipped);
        var definitions = StdlibLinkMap.LoadDefinitions(reference, module);
        static bool IsDefinition(int token, TableIndex table, int count)
        {
            var row = token & 0xffffff;
            return token >>> 24 == (int)table && row > 0 && row <= count;
        }
        bool IsMethod(int token) => IsDefinition(token, TableIndex.MethodDef, metadata.MethodDefinitions.Count);

        using var routes = new StdlibOperationRoutes(metadata, compileInputs);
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
                return (Token: token, selection.Constructor, selection.Defaults,
                    Root: new Root(key.TokenText(), selection.Role, selection.Reason));
            })
            // Only a new writer's roots depend on its current ability to
            // subclass. Never filter a delegation required by an older client.
            .Where(selection => selection.Root.Role != Delegate || routes.CanDelegate(selection.Token))
            .OrderBy(selection => selection.Root.Reason, StringComparer.Ordinal).ToArray();
        var cumulative = new Dictionary<(string Key, string Role), Root>();
        foreach (var (_, _, _, root) in roots)
            cumulative.TryAdd((root.Key, root.Role), root);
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

        foreach (var root in cumulative.Values)
        {
            if (root.Role == Equality) continue;
            var token = candidate[root.Key];
            // Load has checked each nonzero binding against the runtime's
            // corresponding ECMA table. Otherwise ask the candidate compiler.
            try
            {
                if (root.Role == Delegate && !routes.CanDelegate(token))
                    throw new InvalidOperationException("the selected owner can no longer be extended");
                var linked = links.Lookup(token);
                if (linked != 0)
                {
                    if (root.Role is Construct or Delegate)
                        CheckConstruction(shipped, linked, root.Role);
                    continue;
                }
                if (root.Role != StdlibExecutableOperations.Field && routes.Binds(token, root.Role == Delegate)) continue;
                throw new InvalidOperationException("no shipped target or compiler binding");
            }
            catch (InvalidOperationException error)
            {
                Console.Error.WriteLine($"{reference} -> {runtime}: {root.Reason} ({root.Role}) has no current realization for portable stdlib definition {root.Key}: {error.Message}");
                Environment.ExitCode = 1;
            }
        }
        if (Environment.ExitCode != 0) return;

        // Advancing the cumulative pin must not discard keys the current
        // frontend no longer emits but previous writers could publish.
        var ledger = cumulative.Values.OrderBy(root => root.Key, StringComparer.Ordinal)
            .ThenBy(root => root.Role, StringComparer.Ordinal);
        File.WriteAllText(output, JsonSerializer.Serialize(ledger, Json) + "\n");
        Console.WriteLine($"{Path.GetFileName(frontend)}: {currentCount} current and {cumulative.Count - currentCount} retained portable stdlib roots");
    }

    // A surviving constructor row does not imply that the caller may still
    // issue newobj or derive a type and call the base constructor.
    static void CheckConstruction(MetadataReader shipped, int token, string role)
    {
        var constructor = shipped.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(token));
        var type = shipped.GetTypeDefinition(constructor.GetDeclaringType());
        var access = constructor.Attributes & MethodAttributes.MemberAccessMask;
        var accessible = access == MethodAttributes.Public
            || role == Delegate && access is MethodAttributes.Family or MethodAttributes.FamORAssem;
        var forbidden = role == Delegate ? TypeAttributes.Sealed : TypeAttributes.Abstract;
        if (!accessible || (type.Attributes & forbidden) != 0)
            throw new InvalidOperationException($"the shipped constructor no longer supports {role}");
    }

    static IEnumerable<(string Operand, string Role, string Reason, bool Constructor, bool Defaults)> Selections(PackageFragment fragment)
    {
        var classes = fragment.Class.ToDictionary(klass => klass.FqName);
        string Name(int id) => fragment.Strings.String[id];
        QualifiedNameTable.Types.QualifiedName Part(int id) => fragment.QualifiedNames.QualifiedName[id];

        // The qualified-name table explicitly links enclosing source classes.
        // A ClassId identifies a language builtin here, never a physical target.
        string Path(int id) => id < 0 ? "" : Qualify(Path(Part(id).ParentQualifiedName), Name(Part(id).ShortName));
        static string Qualify(string owner, string name) => owner.Length == 0 ? name : $"{owner}.{name}";
        bool Published(int flags, IEnumerable<Annotation> annotations) => FirCallableTypes.Visibility(flags) switch {
            "protected" or "public" => true,
            "internal" => annotations.Any(annotation => Path(annotation.Id) == "kotlin.PublishedApi"),
            _ => false,
        };
        bool VisibleClass(Class klass, bool allowPublished = true)
        {
            if (!Published(klass.Flags, klass.ClassAnnotation)
                || !allowPublished && FirCallableTypes.Visibility(klass.Flags) == "internal") return false;
            var parent = Part(klass.FqName).ParentQualifiedName;
            return parent < 0 || Part(parent).Kind == QualifiedNameTable.Types.QualifiedName.Types.Kind.Package
                || VisibleClass(classes[parent], allowPublished);
        }

        IEnumerable<(string Operand, string Role, string Reason, bool Constructor, bool Defaults)> Links(IEnumerable<CompilerPluginData> entries,
            string reason, bool call, bool mutate = false, bool equality = false, bool constructor = false, bool defaults = false)
        {
            foreach (var entry in entries)
            {
                var role = Name(entry.PluginId);
                if (role == Call && call || role == Mutate && mutate || role == Equality && equality)
                    yield return (entry.Data.ToStringUtf8(), role, reason, constructor, defaults);
            }
        }

        IEnumerable<(string Operand, string Role, string Reason, bool Constructor, bool Defaults)> Members(string owner, IEnumerable<Function> functions,
            IEnumerable<Property> properties)
        {
            const int declaresDefault = 1 << 1;
            foreach (var fn in functions.Where(fn => Published(fn.Flags, fn.FunctionAnnotation)))
                foreach (var link in Links(fn.CompilerPluginData, Qualify(owner, Name(fn.Name)), true,
                             equality: true, defaults: fn.ValueParameter.Any(parameter => (parameter.Flags & declaresDefault) != 0)))
                    yield return link;
            foreach (var property in properties.Where(property => Published(property.Flags, property.PropertyAnnotation)))
            {
                bool Getter() => Published(property.HasGetterFlags ? property.GetterFlags : property.Flags,
                    property.PropertyAnnotation.Concat(property.PropertyGetterAnnotation));
                bool Setter() => Published(property.HasSetterFlags ? property.SetterFlags : property.Flags,
                    property.PropertyAnnotation.Concat(property.PropertySetterAnnotation));
                foreach (var link in Links(property.CompilerPluginData, Qualify(owner, Name(property.Name)), Getter(), Setter()))
                    yield return link;
            }
        }

        if (fragment.Package is { } package)
            foreach (var link in Members(fragment.FqName, package.Function, package.Property)) yield return link;
        foreach (var klass in fragment.Class.Where(klass => VisibleClass(klass)))
        {
            var owner = Path(klass.FqName);
            foreach (var link in Members(owner, klass.Function, klass.Property)) yield return link;
            foreach (var ctor in klass.Constructor.Where(ctor => Published(ctor.Flags, ctor.ConstructorAnnotation)))
                foreach (var link in Links(ctor.CompilerPluginData, $"{owner} constructor", true, constructor: true))
                {
                    // A Kotlin new and a base delegation may have distinct terminal
                    // operands. Keep the use, not the candidate's current modality.
                    const int open = 1, abstractClass = 2, sealedClass = 3;
                    var modality = (klass.Flags >> 4) & 3;
                    if (modality is not (abstractClass or sealedClass) && FirCallableTypes.Visibility(ctor.Flags) != "protected")
                        yield return link with { Role = Construct };
                    // PublishedApi permits calls from inline bodies but does not
                    // make an internal superclass externally inheritable.
                    if (modality is open or abstractClass && VisibleClass(klass, allowPublished: false))
                        yield return link with { Role = Delegate };
                }
        }
    }
}
