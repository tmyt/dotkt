using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;

var checkReference = args.FirstOrDefault() == "--ref";
if (checkReference) args = args[1..];
if (args.Length == 0)
    throw new ArgumentException("Usage: CheckLayouts [--ref] CURRENT [FROZEN ...]");

var failed = false;
foreach (var current in Directory.EnumerateDirectories(args[0], "net*").Order(StringComparer.Ordinal))
{
    var tfm = Path.GetFileName(current);
    using var newer = new LayoutGraph(current);
    if (checkReference)
    {
        using var reference = new LayoutGraph(current, reference: true);
        failed |= Check(reference, newer, $"{tfm} {current} ref -> impl", sameDistribution: true);
    }
    foreach (var snapshot in args.Skip(1))
    {
        var frozen = Path.Combine(snapshot, tfm);
        if (!Directory.Exists(frozen)) continue; // No obligation in a newly added target family.
        using var older = new LayoutGraph(frozen);
        failed |= Check(older, newer, $"{tfm} {frozen} -> {current}");
    }
}
return failed ? 1 : 0;

static bool Check(LayoutGraph older, LayoutGraph newer, string comparison, bool sameDistribution = false)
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
        var expected = JsonSerializer.Serialize(older.Describe(before.Value, [], exposed: true));
        var actual = JsonSerializer.Serialize(newer.Describe(after.Value, [], exposed: true));
        if (expected == actual) continue;
        Console.Error.WriteLine($"Incompatible CLR layout: {key.Display} ({comparison})");
        Console.Error.WriteLine($"  before: {expected}");
        Console.Error.WriteLine($"  after:  {actual}");
        failed = true;
    }
    Console.WriteLine($"CLR layout: compared {count} non-auto public layouts ({comparison})");
    return failed;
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

    internal Definition? Resolve(TypeKey key)
    {
        // An outer type forward also resolves its nested types, even if the
        // assembly does not explicitly export rows for all nested types.
        var visited = new HashSet<TypeKey>();
        while (visited.Add(key))
        {
            if (definitions.TryGetValue(key, out var definition)) return definition;
            var name = key.Name;
            TypeKey target;
            while (!forwarders.TryGetValue(key with { Name = name }, out target))
            {
                var separator = name.LastIndexOf('\0');
                if (separator == name.IndexOf('\0')) return null;
                name = name[..separator];
            }
            key = new(target.Scope, key.Name);
        }
        return null;
    }

    internal object Describe(Definition definition, ImmutableArray<FieldType> arguments, bool exposed)
    {
        if (definition.Layout == TypeAttributes.AutoLayout)
            return "auto";

        var (md, row, _) = definition;
        var layout = row.GetLayout();
        var fields = Fields(definition).Select(handle =>
        {
            var field = md.GetFieldDefinition(handle);
            var visible = exposed && (field.Attributes & FieldAttributes.FieldAccessMask) is
                FieldAttributes.Public or FieldAttributes.Family or FieldAttributes.FamORAssem;
            var signature = field.DecodeSignature(StorageSignature.Instance, arguments);
            return new StorageField(visible ? md.GetString(field.Name) : null,
                definition.Layout == TypeAttributes.ExplicitLayout ? field.GetOffset() : null, Storage(signature, visible));
        }).ToArray();
        if (definition.Layout == TypeAttributes.ExplicitLayout)
            fields = fields.OrderBy(field => field.Offset).ThenBy(field => JsonSerializer.Serialize(field), StringComparer.Ordinal).ToArray();

        object? inherited = null;
        if (!row.BaseType.IsNil)
        {
            var type = row.BaseType.Kind == HandleKind.TypeSpecification
                ? md.GetTypeSpecification((TypeSpecificationHandle)row.BaseType).DecodeSignature(StorageSignature.Instance, arguments)
                : new("class", TypeKey.Read(md, row.BaseType));
            if (type.Key is { } key && !key.IsCoreBase)
                inherited = Resolve(key) is { } parent ? Describe(parent, type.TypeArguments, exposed) : type;
        }
        return new { Kind = definition.Layout.ToString(), Pack = layout.PackingSize, layout.Size, Base = inherited, Fields = fields };
    }

    static IEnumerable<FieldDefinitionHandle> Fields(Definition definition) => definition.Row.GetFields()
        .Where(handle => (definition.Reader.GetFieldDefinition(handle).Attributes & FieldAttributes.Static) == 0);

    object Storage(FieldType type, bool exposed)
    {
        if (type.Key is not { } key || type.Kind != "value")
            return type.Kind == "class" ? "ref" : type.Kind;
        if (Resolve(key) is not { } definition) return type;
        var @base = definition.Row.BaseType;
        if (!@base.IsNil && @base.Kind != HandleKind.TypeSpecification && TypeKey.Read(definition.Reader, @base).IsCoreEnum)
        {
            // Enums occupy their declared underlying instance slot. Their
            // member values are not a layout fact.
            var field = definition.Reader.GetFieldDefinition(Fields(definition).Single());
            return Storage(field.DecodeSignature(StorageSignature.Instance, type.TypeArguments), exposed);
        }
        return Describe(definition, type.TypeArguments, exposed);
    }

    public void Dispose()
    {
        foreach (var image in images) image.Dispose();
    }

    internal readonly record struct Definition(MetadataReader Reader, TypeDefinition Row, TypeKey Key)
    {
        internal TypeAttributes Layout => Row.Attributes & TypeAttributes.LayoutMask;
    }

    sealed record StorageField(string? Name, int? Offset, object Storage);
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

sealed record FieldType(string Kind, TypeKey? Key = null, FieldType[]? Arguments = null)
{
    internal ImmutableArray<FieldType> TypeArguments => Arguments is null ? [] : [.. Arguments];
}

// The metadata signature decoder identifies storage categories and preserves
// generic argument positions. Reference signatures do not expose the
// referenced object's fields as part of the containing type's storage.
sealed class StorageSignature : ISignatureTypeProvider<FieldType, ImmutableArray<FieldType>>
{
    internal static readonly StorageSignature Instance = new();
    public FieldType GetPrimitiveType(PrimitiveTypeCode code) =>
        new(code is PrimitiveTypeCode.Object or PrimitiveTypeCode.String ? "ref" : code.ToString());
    public FieldType GetTypeFromDefinition(MetadataReader md, TypeDefinitionHandle handle, byte kind) => Nominal(md, handle, kind);
    public FieldType GetTypeFromReference(MetadataReader md, TypeReferenceHandle handle, byte kind) => Nominal(md, handle, kind);
    static FieldType Nominal(MetadataReader md, EntityHandle handle, byte kind) =>
        new(kind == (byte)SignatureTypeKind.ValueType ? "value" : "class", TypeKey.Read(md, handle));
    public FieldType GetTypeFromSpecification(MetadataReader md, ImmutableArray<FieldType> args, TypeSpecificationHandle handle, byte kind) =>
        md.GetTypeSpecification(handle).DecodeSignature(this, args);
    public FieldType GetGenericTypeParameter(ImmutableArray<FieldType> args, int index) =>
        index < args.Length ? args[index] : new($"!{index}");
    public FieldType GetGenericMethodParameter(ImmutableArray<FieldType> args, int index) => new($"!!{index}");
    public FieldType GetGenericInstantiation(FieldType type, ImmutableArray<FieldType> args) => type with { Arguments = [.. args] };
    public FieldType GetArrayType(FieldType element, ArrayShape shape) => new("ref");
    public FieldType GetSZArrayType(FieldType element) => new("ref");
    public FieldType GetByReferenceType(FieldType element) => new("byref");
    public FieldType GetPointerType(FieldType element) => new("pointer");
    public FieldType GetFunctionPointerType(MethodSignature<FieldType> signature) => new("pointer");
    public FieldType GetModifiedType(FieldType modifier, FieldType unmodified, bool required) => unmodified;
    public FieldType GetPinnedType(FieldType element) => element;
}
