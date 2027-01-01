using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

internal static class PublishedLayouts
{
    internal static void Compare(string current, string[] replaced, string? targetProject = null)
    {
        using var newer = new LayoutGraph(current);
        using var platform = targetProject == null ? null : new ConsumerFrameworkReferences(targetProject);
        var failed = false;
        if (platform == null)
        {
            using var reference = new LayoutGraph(current, reference: true);
            failed = Check(reference, newer, $"{current} ref -> impl", sameDistribution: true, platform);
        }
        foreach (var frozen in replaced)
        {
            using var older = new LayoutGraph(frozen);
            failed |= Check(older, newer, $"{frozen} -> {current}", sameDistribution: false, platform);
        }
        if (failed) Environment.ExitCode = 1;
    }

    static bool Check(LayoutGraph older, LayoutGraph newer, string comparison, bool sameDistribution,
        ConsumerFrameworkReferences? platform)
    {
        var count = 0;
        var failed = false;
        var roots = sameDistribution ? older.UserTypes.Union(newer.UserTypes) : older.PublicTypes;
        foreach (var key in roots.OrderBy(key => key.Display, StringComparer.Ordinal))
        {
            var before = older.Resolve(key);
            var after = newer.Resolve(key);
            // API compatibility owns missing public types. A destination outside
            // the captured closure is not a layout we can inspect.
            if (before == null || after == null ||
                before.Value.Layout == TypeAttributes.AutoLayout &&
                (!sameDistribution || after.Value.Layout == TypeAttributes.AutoLayout)) continue;
            count++;
            // An old signature may use an assembly which now forwards the type.
            // Compare both signatures in the candidate's binding graph.
            var expected = older.Describe(before.Value, newer, platform);
            var actual = newer.Describe(after.Value, newer, platform);
            var sameStorage = expected.Storage == actual.Storage;
            var lost = expected.Fields.Except(actual.Fields).ToArray();
            var added = sameDistribution ? actual.Fields.Except(expected.Fields).ToArray() : [];
            if (sameStorage && lost.Length == 0 && added.Length == 0) continue;
            Console.Error.WriteLine($"Incompatible CLR layout: {key.Display} ({comparison})");
            if (!sameStorage)
            {
                Console.Error.WriteLine($"  before: {expected.Storage.Replace('\0', '/')}");
                Console.Error.WriteLine($"  after:  {actual.Storage.Replace('\0', '/')}");
            }
            foreach (var field in lost) Console.Error.WriteLine($"  unavailable field binding: {field.ToString().Replace('\0', '/')}");
            foreach (var field in added) Console.Error.WriteLine($"  additional field binding: {field.ToString().Replace('\0', '/')}");
            failed = true;
        }
        if (sameDistribution && count == 0)
            throw new InvalidOperationException($"No public fixture layout compared: {comparison}");
        Console.WriteLine($"CLR layout: compared {count} non-auto public layouts ({comparison})");
        return failed;
    }
}

sealed class LayoutGraph : IDisposable
{
    readonly List<PEReader> images = [];
    readonly Dictionary<TypeKey, Definition> definitions = [];
    readonly Dictionary<TypeKey, TypeKey> forwarders = [];
    internal HashSet<TypeKey> PublicTypes { get; } = [];
    internal HashSet<TypeKey> UserTypes { get; } = [];

    internal LayoutGraph(string directory, bool reference = false)
    {
        try
        {
            foreach (var file in new[] { "AbiProducer.dll", "AbiMiddle.dll", "DotKt.Stdlib.dll" })
            {
                var user = file != "DotKt.Stdlib.dll";
                var path = Path.Combine(directory, reference && user ? "ref" : "", file);
                var image = new PEReader(File.OpenRead(path));
                images.Add(image);
                var md = image.GetMetadataReader();
                var scope = AssemblyScope.From(md.GetAssemblyDefinition().GetAssemblyName());
                foreach (var handle in md.TypeDefinitions)
                {
                    var key = TypeKey.Read(md, handle);
                    definitions.Add(key, new(md, md.GetTypeDefinition(handle), key));
                    if (Visible(md, handle)) Publish(key);
                }
                foreach (var handle in md.ExportedTypes)
                {
                    if (ForwardedType(md, handle) is not { } target) continue;
                    var source = target with { Scope = scope };
                    forwarders.Add(source, target);
                    Publish(source);
                }

                void Publish(TypeKey key)
                {
                    PublicTypes.Add(key);
                    if (user) UserTypes.Add(key);
                }
            }
            // A forwarder applies to nested types even if only the outer
            // type has an ExportedType row. Publish the old spellings too.
            var visible = definitions.Keys.Where(PublicTypes.Contains).ToLookup(key => key.Scope);
            foreach (var alias in forwarders.Keys)
            {
                if (Resolve(alias) is not { } target) continue;
                var prefix = target.Key.Name + '\0';
                foreach (var child in visible[target.Key.Scope])
                {
                    if (!child.Name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    var inherited = alias with { Name = alias.Name + child.Name[target.Key.Name.Length..] };
                    PublicTypes.Add(inherited);
                    if (UserTypes.Contains(alias)) UserTypes.Add(inherited);
                }
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    static bool Visible(MetadataReader md, TypeDefinitionHandle handle)
    {
        var definition = md.GetTypeDefinition(handle);
        return (definition.Attributes & TypeAttributes.VisibilityMask) switch
        {
            TypeAttributes.Public => true,
            TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem
                => Visible(md, definition.GetDeclaringType()),
            _ => false,
        };
    }

    static TypeKey? ForwardedType(MetadataReader md, ExportedTypeHandle handle)
    {
        var exported = md.GetExportedType(handle);
        var implementation = exported.Implementation;
        var name = md.GetString(exported.Name);
        if (implementation.Kind == HandleKind.ExportedType)
            return ForwardedType(md, (ExportedTypeHandle)implementation)?.Nested(name);
        if (implementation.Kind != HandleKind.AssemblyReference || !exported.IsForwarder) return null;
        return TypeKey.Top(AssemblyScope.From(md.GetAssemblyReference((AssemblyReferenceHandle)implementation).GetAssemblyName()),
            md.GetString(exported.Namespace), name);
    }

    internal Definition? Resolve(TypeKey key) => ResolveForwarding(key) is { } canonical
        && definitions.TryGetValue(canonical, out var definition) ? definition : null;

    TypeKey? ResolveForwarding(TypeKey key)
    {
        // An outer type forward also resolves its nested types, even if the
        // assembly does not explicitly export rows for all nested types.
        var visited = new HashSet<TypeKey>();
        while (visited.Add(key))
        {
            if (definitions.ContainsKey(key)) return key;
            var name = key.Name;
            TypeKey target;
            while (!forwarders.TryGetValue(key with { Name = name }, out target))
            {
                var separator = name.LastIndexOf('\0');
                if (separator == name.IndexOf('\0')) return key;
                name = name[..separator];
            }
            key = new(target.Scope, key.Name);
        }
        return null;
    }

    internal LayoutDescription Describe(Definition root, LayoutGraph bindings, ConsumerFrameworkReferences? platform)
    {
        var associations = new HashSet<FieldBinding>();
        var ancestors = new Stack<TypeKey>();

        string Signature(FieldType type)
        {
            var nominal = "";
            if (type.Key is { } key)
            {
                // Framework definitions supply only a nominal leaf. They do
                // not participate in the captured storage graph.
                var (scope, name) = type.Reference is { } reference &&
                    platform?.Select(reference.Reader, reference.Handle) is { } selected
                    ? TypeKey.Read(selected.Reader, selected.Handle)
                    : bindings.ResolveForwarding(key) ?? key;
                nominal = Product(scope.Name, scope.Culture, scope.PublicKeyToken, scope.Module ?? "", name);
            }
            return Product(type.Kind, type.Detail, nominal, Product(type.TypeArguments.Select(Signature)));
        }

        string DefinitionStorage(Definition definition, ImmutableArray<FieldType> arguments, string? path, bool dependency)
        {
            if (definition.Layout == TypeAttributes.AutoLayout) return "auto";

            ancestors.Push(definition.Key);
            var (md, row, _) = definition;
            var layout = row.GetLayout();
            var explicitLayout = definition.Layout == TypeAttributes.ExplicitLayout;
            var fields = Fields(definition).Select((handle, ordinal) =>
            {
                var field = md.GetFieldDefinition(handle);
                var slot = explicitLayout ? field.GetOffset() : ordinal;
                var signature = field.DecodeSignature(StorageSignature.Instance, arguments);
                string? child = null;
                if (path != null && (field.Attributes & FieldAttributes.FieldAccessMask) is
                    FieldAttributes.Public or FieldAttributes.Family or FieldAttributes.FamORAssem)
                {
                    var name = md.GetString(field.Name);
                    var type = Signature(signature);
                    associations.Add(new(path, name, type, slot));
                    child = Product(path, "field", name, type, slot.ToString());
                }
                return (Slot: slot, Shape: Storage(signature, child, dependency));
            }).ToArray();
            if (explicitLayout)
                fields = fields.OrderBy(field => field.Slot).ThenBy(field => field.Shape, StringComparer.Ordinal).ToArray();

            var inherited = "";
            if (!row.BaseType.IsNil)
            {
                var type = row.BaseType.Kind == HandleKind.TypeSpecification
                    ? md.GetTypeSpecification((TypeSpecificationHandle)row.BaseType).DecodeSignature(StorageSignature.Instance, arguments)
                    : StorageSignature.Nominal(md, row.BaseType, (byte)SignatureTypeKind.Class);
                if (type.Key is { } key && !key.IsCoreBase)
                    inherited = Resolve(key) is { } parent
                        ? DefinitionStorage(parent, type.TypeArguments, path == null ? null : Product(path, "base"), dependency)
                        : Product("opaque base", Signature(type));
            }
            ancestors.Pop();
            return Product(definition.Layout.ToString(), layout.PackingSize.ToString(), layout.Size.ToString(),
                InlineArrayLength(md, row)?.ToString() ?? "", inherited,
                Product(fields.Select(field => Product(field.Slot.ToString(), field.Shape))));
        }

        string Storage(FieldType type, string? path, bool dependency)
        {
            switch (type.Kind)
            {
                case "class" or "Object" or "String" or "array" or "vector": return "ref";
                case "function pointer": return "pointer";
                case "pinned" or "optional modifier" or "required modifier":
                    return Storage(type.TypeArguments[^1], path, dependency);
            }
            if (type.Key is not { } key || type.Kind != "value") return type.Kind;
            if (Resolve(key) is not { } definition || dependency && ancestors.Contains(definition.Key))
            {
                // We cannot tell how an external value definition uses its
                // arguments. Preserve the nominal construction and their
                // captured ABI conservatively, not an estimated runtime size.
                // A type can appear in an opaque wrapper's argument without
                // embedding itself. Stop revisiting that definition's fields.
                return Product("opaque value", Signature(type),
                    Product(type.TypeArguments.Select(argument => Storage(argument, null, dependency: true))));
            }
            var @base = definition.Row.BaseType;
            if (!@base.IsNil && @base.Kind != HandleKind.TypeSpecification && TypeKey.Read(definition.Reader, @base).IsCoreEnum)
            {
                // Enum values are not layout facts, but their underlying slot is.
                var field = definition.Reader.GetFieldDefinition(Fields(definition).Single());
                return Storage(field.DecodeSignature(StorageSignature.Instance, type.TypeArguments), path, dependency);
            }
            return DefinitionStorage(definition, type.TypeArguments, path, dependency);
        }

        return new(DefinitionStorage(root, [], path: "", dependency: false), associations);
    }

    // Length-prefixed atoms keep nested and literal names unambiguous without
    // inheriting a general-purpose serializer's tree-depth limit.
    static string Product(params string[] parts) => Product((IEnumerable<string>)parts);
    static string Product(IEnumerable<string> parts)
    {
        var product = new StringBuilder();
        foreach (var part in parts) product.Append(part.Length).Append(':').Append(part);
        return product.ToString();
    }

    static int? InlineArrayLength(MetadataReader md, TypeDefinition row)
    {
        foreach (var handle in row.GetCustomAttributes())
        {
            var attribute = md.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
            var constructor = md.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (constructor.Parent.Kind != HandleKind.TypeReference || !md.StringComparer.Equals(constructor.Name, ".ctor")
                || !TypeKey.Read(md, constructor.Parent).IsFrameworkInlineArray) continue;
            var signature = constructor.DecodeMethodSignature(StorageSignature.Instance, []);
            var blob = md.GetBlobReader(attribute.Value);
            if (!signature.Header.IsInstance || signature.ReturnType.Kind != "Void"
                || signature.ParameterTypes is not [{ Kind: "Int32" }]
                || blob.Length != 8 || blob.ReadUInt16() != 1)
                throw new BadImageFormatException("Invalid InlineArrayAttribute metadata");
            var length = blob.ReadInt32();
            if (length <= 0 || blob.ReadUInt16() != 0) throw new BadImageFormatException("Invalid inline array length or arguments");
            return length;
        }
        return null;
    }

    static IEnumerable<FieldDefinitionHandle> Fields(Definition definition) => definition.Row.GetFields()
        .Where(handle => (definition.Reader.GetFieldDefinition(handle).Attributes & FieldAttributes.Static) == 0);

    public void Dispose()
    {
        foreach (var image in images) image.Dispose();
    }

    internal readonly record struct Definition(MetadataReader Reader, TypeDefinition Row, TypeKey Key)
    {
        internal TypeAttributes Layout => Row.Attributes & TypeAttributes.LayoutMask;
    }

    internal readonly record struct FieldBinding(string Parent, string Name, string Signature, int Slot);
    internal sealed record LayoutDescription(string Storage, HashSet<FieldBinding> Fields);
}

readonly record struct AssemblyScope(string Name, string Culture, string PublicKeyToken, string? Module = null)
{
    internal static AssemblyScope From(AssemblyName name) => new(name.Name!.ToUpperInvariant(),
        (name.CultureName ?? "").ToUpperInvariant(), Convert.ToHexString(name.GetPublicKeyToken() ?? []));
}

// Metadata names cannot contain NUL. Use it as a separator so namespaces,
// nested names and literal dots/plus signs can never collide in a lookup.
readonly record struct TypeKey(AssemblyScope Scope, string Name)
{
    internal static TypeKey Top(AssemblyScope scope, string ns, string name) => new(scope, ns + '\0' + name);
    internal TypeKey Nested(string name) => this with { Name = Name + '\0' + name };
    internal string Display => $"[{Scope.Name}, {Scope.Culture}, {Scope.PublicKeyToken}] {Name.Replace('\0', '/')}";

    bool IsCore => Scope.Name is "SYSTEM.RUNTIME" or "SYSTEM.PRIVATE.CORELIB" or "MSCORLIB" or "NETSTANDARD";
    internal bool IsCoreBase => IsCore && Name is "System\0Object" or "System\0ValueType" or "System\0Enum";
    internal bool IsCoreEnum => IsCore && Name == "System\0Enum";
    internal bool IsFrameworkInlineArray => Name == "System.Runtime.CompilerServices\0InlineArrayAttribute" && Scope is
        { Name: "SYSTEM.RUNTIME", PublicKeyToken: "B03F5F7F11D50A3A", Culture: "", Module: null } or
        { Name: "SYSTEM.PRIVATE.CORELIB", PublicKeyToken: "7CEC85D7BEA7798E", Culture: "", Module: null };

    internal static TypeKey Read(MetadataReader md, EntityHandle handle)
    {
        if (handle.Kind == HandleKind.TypeDefinition)
        {
            var type = md.GetTypeDefinition((TypeDefinitionHandle)handle);
            var enclosing = type.GetDeclaringType();
            return enclosing.IsNil
                ? Top(AssemblyScope.From(md.GetAssemblyDefinition().GetAssemblyName()), md.GetString(type.Namespace), md.GetString(type.Name))
                : Read(md, enclosing).Nested(md.GetString(type.Name));
        }
        var reference = md.GetTypeReference((TypeReferenceHandle)handle);
        var scope = reference.ResolutionScope;
        if (scope.Kind == HandleKind.TypeReference)
            return Read(md, scope).Nested(md.GetString(reference.Name));
        var assembly = AssemblyScope.From(scope.Kind == HandleKind.AssemblyReference
            ? md.GetAssemblyReference((AssemblyReferenceHandle)scope).GetAssemblyName()
            : md.GetAssemblyDefinition().GetAssemblyName());
        if (scope.Kind == HandleKind.ModuleReference)
            // This graph contains assemblies, not netmodules. Do not
            // accidentally resolve a namesake in the manifest module.
            assembly = assembly with { Module = md.GetString(md.GetModuleReference((ModuleReferenceHandle)scope).Name) };
        return Top(assembly, md.GetString(reference.Namespace), md.GetString(reference.Name));
    }
}

sealed record FieldType(string Kind, TypeKey? Key = null, FieldType[]? Arguments = null, string Detail = "",
    (MetadataReader Reader, TypeReferenceHandle Handle)? Reference = null)
{
    internal ImmutableArray<FieldType> TypeArguments => Arguments is null ? [] : [.. Arguments];
}

// Decode the field identity first; storage can erase distinctions such as
// reference targets, enum names, modifiers, and array ranks later.
sealed class StorageSignature : ISignatureTypeProvider<FieldType, ImmutableArray<FieldType>>
{
    internal static readonly StorageSignature Instance = new();
    public FieldType GetPrimitiveType(PrimitiveTypeCode code) => new(code.ToString());
    public FieldType GetTypeFromDefinition(MetadataReader md, TypeDefinitionHandle handle, byte kind) => Nominal(md, handle, kind);
    public FieldType GetTypeFromReference(MetadataReader md, TypeReferenceHandle handle, byte kind) => Nominal(md, handle, kind);
    internal static FieldType Nominal(MetadataReader md, EntityHandle handle, byte kind) =>
        new(kind == (byte)SignatureTypeKind.ValueType ? "value" : "class", TypeKey.Read(md, handle),
            Reference: handle.Kind == HandleKind.TypeReference ? (md, (TypeReferenceHandle)handle) : null);
    public FieldType GetTypeFromSpecification(MetadataReader md, ImmutableArray<FieldType> args, TypeSpecificationHandle handle, byte kind) =>
        md.GetTypeSpecification(handle).DecodeSignature(this, args);
    public FieldType GetGenericTypeParameter(ImmutableArray<FieldType> args, int index) =>
        index < args.Length ? args[index] : new($"!{index}");
    public FieldType GetGenericMethodParameter(ImmutableArray<FieldType> args, int index) => new($"!!{index}");
    public FieldType GetGenericInstantiation(FieldType type, ImmutableArray<FieldType> args) => type with { Arguments = [.. args] };
    public FieldType GetArrayType(FieldType element, ArrayShape shape) => new("array", Arguments: [element],
        Detail: $"{shape.Rank};{string.Join(',', shape.Sizes)};{string.Join(',', shape.LowerBounds)}");
    public FieldType GetSZArrayType(FieldType element) => new("vector", Arguments: [element]);
    public FieldType GetByReferenceType(FieldType element) => new("byref", Arguments: [element]);
    public FieldType GetPointerType(FieldType element) => new("pointer", Arguments: [element]);
    public FieldType GetFunctionPointerType(MethodSignature<FieldType> signature) => new("function pointer",
        Arguments: [signature.ReturnType, .. signature.ParameterTypes],
        Detail: $"{signature.Header.RawValue};{signature.GenericParameterCount};{signature.RequiredParameterCount}");
    public FieldType GetModifiedType(FieldType modifier, FieldType unmodified, bool required) =>
        new(required ? "required modifier" : "optional modifier", Arguments: [modifier, unmodified]);
    public FieldType GetPinnedType(FieldType element) => new("pinned", Arguments: [element]);
}
