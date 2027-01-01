#nullable enable
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using System.Text.Json;

namespace DotKt.Toolchain;

// A lossless-enough identity decoder for comparing two parameter TYPE signatures inside one CLR owner. The ordinary
// SignatureDecoder deliberately projects distinct CLR types into shared Kotlin vocabulary (two delegate classes with
// the same Invoke shape, for example), so its KType output cannot prove that an NRT bridge still targets the same
// physical member. This decoder retains CLR names, class/value kind, generic positions, arrays, pointers, byrefs,
// function pointers, and custom modifiers. A false negative merely omits a bridge; a false positive could retarget a
// call, so the comparison is intentionally strict.
internal sealed class RawSignatureTypeProvider<TContext> : ISignatureTypeProvider<string, TContext>
{
    public static RawSignatureTypeProvider<TContext> Instance { get; } = new();

    // A FIR projection already selected a row. Event lowering needs the
    // physical name and receiver kind too, not a portable lookup signature.
    public static string DefinitionReference(MetadataReader reader, EntityHandle handle) =>
        $"{reader.GetGuid(reader.GetModuleDefinition().Mvid):N}:{MetadataTokens.GetToken(handle):X8}";

    public static string EventAccessorReference(MetadataReader reader, MethodDefinitionHandle handle)
    {
        var method = reader.GetMethodDefinition(handle);
        var name = Convert.ToBase64String(Encoding.UTF8.GetBytes(reader.GetString(method.Name)));
        return $"@{name}:{(method.Attributes.HasFlag(MethodAttributes.Static) ? "static" : "instance")}:{DefinitionReference(reader, handle)}";
    }

    // '@' is outside the base64 alphabet of portable native keys.
    internal static bool IsDefinitionReference(string key) => key.StartsWith('@');

    // Field keys are @row; event keys are @name:kind:row. Only the selected
    // row crosses the publication boundary. Its definition supplies the rest.
    internal static string SelectedDefinition(string key) => key[^41..];

    // Owned by an open CLR declaration. The signature shape never contains metadata row
    // numbers; its ordered nominal leaves retain their scopes across inline publication.
    public static string ConstructorKey(MetadataReader reader, MethodDefinitionHandle handle) =>
        DeclarationKey(reader, handle, owner: null);

    public static string FieldKey(MetadataReader reader, FieldDefinitionHandle handle)
    {
        var field = reader.GetFieldDefinition(handle);
        var kind = (field.Attributes & FieldAttributes.Static) != 0 ? "static" : "instance";
        return FieldKey(reader, handle, NominalLeaf(reader, field.GetDeclaringType()), kind);
    }

    // A FieldDef has a storage kind, but a MemberRef describes only the
    // declaring type, name and open field signature (ECMA-335 II.23.2.4).
    internal static string FieldKey(MetadataReader reader, EntityHandle handle,
        (string Scope, string Name) declaring, string? kind = null)
    {
        var leaves = new List<string> { declaring.Scope, declaring.Name };
        var provider = new RawSignatureTypeProvider<TContext>((md, type) =>
        {
            var (scope, name) = NominalLeaf(md, type);
            leaves.Add(scope); leaves.Add(name);
            return "_";
        });
        var (fieldName, signature) = handle.Kind == HandleKind.FieldDefinition
            ? (reader.GetFieldDefinition((FieldDefinitionHandle)handle).Name,
                reader.GetFieldDefinition((FieldDefinitionHandle)handle).DecodeSignature(provider, default(TContext)!))
            : (reader.GetMemberReference((MemberReferenceHandle)handle).Name,
                reader.GetMemberReference((MemberReferenceHandle)handle).DecodeFieldSignature(provider, default(TContext)!));
        var name = Convert.ToBase64String(Encoding.UTF8.GetBytes(reader.GetString(fieldName)));
        return $"{name}:{kind}:{signature}|{JsonSerializer.Serialize(leaves)}";
    }

    public static string MethodKey(MetadataReader reader, MethodDefinitionHandle handle) =>
        MethodKey(reader, handle, NominalLeaf(reader, reader.GetMethodDefinition(handle).GetDeclaringType()));

    public static string MethodKey(MetadataReader reader, EntityHandle handle, (string Scope, string Name) owner)
    {
        var name = reader.GetString(handle.Kind switch
        {
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)handle).Name,
            HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)handle).Name,
            _ => throw new ArgumentException("Expected a method reference or definition.", nameof(handle)),
        });
        // Signature equality alone does not identify a method: distinct members
        // of the same TypeDef can have the same signature. Escape delimiters in
        // the physical name without depending on its projected Kotlin spelling.
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(name)) + ":" + DeclarationKey(reader, handle, owner);
    }

    internal static string MethodKeyName(string key) =>
        Encoding.UTF8.GetString(Convert.FromBase64String(key[(IsDefinitionReference(key) ? 1 : 0)..key.IndexOf(':')]));

    internal static (string Scope, string Name) MethodKeyOwner(string key)
    {
        var leaves = JsonSerializer.Deserialize<string[]>(key.AsSpan(key.IndexOf('|') + 1))!;
        if (leaves.Length < 2) throw new FormatException("native method key has no declaring type");
        return (leaves[0], leaves[1]);
    }

    internal static bool MethodKeyIsInstance(string key)
    {
        var signature = key.AsSpan(key.IndexOf(':') + 1);
        if (IsDefinitionReference(key)) return signature.StartsWith("instance:", StringComparison.Ordinal);
        signature = signature[(signature.IndexOf(':') + 1)..]; // generic arity
        var lengthDelimiter = signature.IndexOf(':');
        var returnLength = int.Parse(signature[..lengthDelimiter], System.Globalization.CultureInfo.InvariantCulture);
        signature = signature[(lengthDelimiter + 1 + returnLength + 1)..];
        return new SignatureHeader(byte.Parse(signature[..signature.IndexOf(':')],
            System.Globalization.CultureInfo.InvariantCulture)).IsInstance;
    }

    static string DeclarationKey(MetadataReader reader, EntityHandle handle, (string Scope, string Name)? owner)
    {
        var leaves = new List<string>();
        if (owner is { } declaring)
        {
            leaves.Add(declaring.Scope); leaves.Add(declaring.Name);
        }
        var provider = new RawSignatureTypeProvider<TContext>((md, type) =>
        {
            var (scope, name) = NominalLeaf(md, type);
            leaves.Add(scope); leaves.Add(name);
            return "_";
        });
        var signature = handle.Kind switch
        {
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)handle)
                .DecodeSignature(provider, default(TContext)!),
            HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)handle)
                .DecodeMethodSignature(provider, default(TContext)!),
            _ => throw new ArgumentException("Expected a method reference or definition.", nameof(handle)),
        };
        var shape = SignatureKey(signature, includeReturn: owner != null);
        return leaves.Count == 0 ? shape : shape + "|" + JsonSerializer.Serialize(leaves);
    }

    static string SignatureKey(MethodSignature<string> signature, bool includeReturn)
    {
        var shape = FormattableString.Invariant($"{signature.Header.RawValue}:{signature.RequiredParameterCount}:")
            + string.Concat(signature.ParameterTypes.Select(slot => FormattableString.Invariant($"{slot.Length}:{slot}")));
        return includeReturn
            ? FormattableString.Invariant($"{signature.GenericParameterCount}:{signature.ReturnType.Length}:{signature.ReturnType}:") + shape
            : shape;
    }

    internal static (string Scope, string Name) NominalLeaf(MetadataReader md, EntityHandle type) =>
        DotKt.Bir.NativeSignatureReader.NominalLeaf(md, type);

    // Exact keys are the fast path. Distinct scopes only denote the same type if the
    // consumer's reference universe can prove it (e.g. an actual CLR type forwarder).
    public static bool SameDeclaration(string left, string right, Func<string, string, string, bool> sameDefinition)
    {
        if (left == right) return true;
        var split = left.IndexOf('|');
        if (split < 0 || split != right.IndexOf('|') || !left.AsSpan(0, split).SequenceEqual(right.AsSpan(0, split))) return false;
        var a = JsonSerializer.Deserialize<string[]>(left.AsSpan(split + 1))!;
        var b = JsonSerializer.Deserialize<string[]>(right.AsSpan(split + 1))!;
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i += 2)
            if (a[i + 1] != b[i + 1] || a[i] != b[i] && !sameDefinition(a[i + 1], a[i], b[i])) return false;
        return true;
    }
    private readonly Func<MetadataReader, EntityHandle, string>? _typeIdentity;
    readonly ImmutableArray<string> _ownerArguments;
    public RawSignatureTypeProvider(Func<MetadataReader, EntityHandle, string>? typeIdentity = null,
        ImmutableArray<string> ownerArguments = default) =>
        (_typeIdentity, _ownerArguments) = (typeIdentity, ownerArguments);

    // A base edge is a nominal type or GENERICINST. Decode its arguments with the same
    // scoped identity provider as a candidate method; method variables never use this frame.
    internal ImmutableArray<string> BaseArguments(MetadataReader reader, EntityHandle edge, TContext context)
    {
        if (edge.Kind != HandleKind.TypeSpecification) return [];
        var blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)edge).Signature);
        if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance ||
            blob.ReadSignatureTypeCode() != SignatureTypeCode.TypeHandle)
            throw new BadImageFormatException("Expected a constructed CLR base type");
        blob.ReadTypeHandle();
        var args = ImmutableArray.CreateBuilder<string>(blob.ReadCompressedInteger());
        var decoder = new System.Reflection.Metadata.Ecma335.SignatureDecoder<string,TContext>(this, reader, context);
        while (args.Count < args.Capacity) args.Add(decoder.DecodeType(ref blob));
        return args.MoveToImmutable();
    }

    internal static string ScopedReferenceIdentity(MetadataReader reader, TypeReferenceHandle handle)
    {
        var reference = reader.GetTypeReference(handle);
        var scope = reference.ResolutionScope;
        string identity;
        if (scope.Kind == HandleKind.TypeReference)
            identity = ScopedReferenceIdentity(reader, (TypeReferenceHandle)scope);
        else if (scope.Kind == HandleKind.AssemblyReference)
        {
            var assembly = reader.GetAssemblyReference((AssemblyReferenceHandle)scope);
            var name = new AssemblyName(reader.GetString(assembly.Name))
            {
                Version = assembly.Version,
                CultureName = reader.GetString(assembly.Culture),
                ContentType = (assembly.Flags & AssemblyFlags.WindowsRuntime) != 0
                    ? AssemblyContentType.WindowsRuntime : AssemblyContentType.Default,
                Flags = (assembly.Flags & AssemblyFlags.Retargetable) != 0
                    ? AssemblyNameFlags.Retargetable : AssemblyNameFlags.None,
            };
            var key = reader.GetBlobBytes(assembly.PublicKeyOrToken);
            if ((assembly.Flags & AssemblyFlags.PublicKey) != 0) name.SetPublicKey(key);
            else name.SetPublicKeyToken(key);
            identity = "assembly:" + name.FullName;
        }
        else
            identity = "module:" + reader.GetGuid(reader.GetModuleDefinition().Mvid) + ":" +
                (scope.Kind == HandleKind.ModuleReference
                    ? reader.GetString(reader.GetModuleReference((ModuleReferenceHandle)scope).Name)
                    : scope.Kind.ToString());
        return JsonSerializer.Serialize(new[] { identity, reader.GetString(reference.Namespace), reader.GetString(reference.Name) });
    }

    public string GetArrayType(string elementType, ArrayShape shape) =>
        $"array[{shape.Rank};{string.Join(",", shape.Sizes)};{string.Join(",", shape.LowerBounds)}]<{elementType}>";
    public string GetByReferenceType(string elementType) => $"byref<{elementType}>";
    public string GetFunctionPointerType(MethodSignature<string> signature) =>
        $"fnptr[{signature.Header.RawValue};{signature.GenericParameterCount};{signature.RequiredParameterCount}]" +
        $"({string.Join(",", signature.ParameterTypes)})->{signature.ReturnType}";
    public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) =>
        $"{genericType}<{string.Join(",", typeArguments)}>";
    public string GetGenericMethodParameter(TContext genericContext, int index) => $"!!{index}";
    public string GetGenericTypeParameter(TContext genericContext, int index) =>
        !_ownerArguments.IsDefaultOrEmpty ? _ownerArguments[index] : $"!{index}";
    public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) =>
        $"{(isRequired ? "modreq" : "modopt")}<{modifier}>({unmodifiedType})";
    public string GetPinnedType(string elementType) => $"pinned<{elementType}>";
    public string GetPointerType(string elementType) => $"ptr<{elementType}>";
    public string GetPrimitiveType(PrimitiveTypeCode typeCode) => $"primitive:{(int)typeCode}";
    public string GetSZArrayType(string elementType) => $"szarray<{elementType}>";
    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
        _typeIdentity is null ? $"{rawTypeKind}:def:{DefinitionName(reader, handle)}"
            : $"{rawTypeKind}:type:{_typeIdentity(reader, handle)}";
    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) =>
        _typeIdentity is null ? $"{rawTypeKind}:ref:{ReferenceName(reader, handle)}"
            : $"{rawTypeKind}:type:{_typeIdentity(reader, handle)}";
    public string GetTypeFromSpecification(
        MetadataReader reader,
        TContext genericContext,
        TypeSpecificationHandle handle,
        byte rawTypeKind) =>
        _typeIdentity is null
            ? $"{rawTypeKind}:spec:{reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext)}"
            : reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

    private static string DefinitionName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var definition = reader.GetTypeDefinition(handle);
        var simple = reader.GetString(definition.Name);
        var parent = definition.GetDeclaringType();
        if (!parent.IsNil) return DefinitionName(reader, parent) + "+" + simple;
        var ns = reader.GetString(definition.Namespace);
        return string.IsNullOrEmpty(ns) ? simple : ns + "." + simple;
    }

    private static string ReferenceName(MetadataReader reader, TypeReferenceHandle handle)
    {
        var reference = reader.GetTypeReference(handle);
        var simple = reader.GetString(reference.Name);
        if (reference.ResolutionScope.Kind == HandleKind.TypeReference)
            return ReferenceName(reader, (TypeReferenceHandle)reference.ResolutionScope) + "+" + simple;
        var ns = reader.GetString(reference.Namespace);
        var name = string.IsNullOrEmpty(ns) ? simple : ns + "." + simple;
        var scope = reference.ResolutionScope.Kind switch
        {
            HandleKind.AssemblyReference =>
                "asm:" + reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)reference.ResolutionScope).Name),
            HandleKind.ModuleReference =>
                "module:" + reader.GetString(reader.GetModuleReference((ModuleReferenceHandle)reference.ResolutionScope).Name),
            HandleKind.ModuleDefinition => "module:self",
            _ => reference.ResolutionScope.Kind.ToString(),
        };
        return scope + ":" + name;
    }
}
