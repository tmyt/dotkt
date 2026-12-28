// Read declaration facts from ECMA metadata. Reflection's unmodified Type view
// does not retain nested custom modifiers or the exact function-pointer header.
#nullable enable
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace DotKt.Bir;

public sealed class NativeSignatureReader
{
    readonly NodeFactory _linkNodes;
    readonly Func<TypeNode, TypeNode>? _project;
    readonly (NativeSignatureReader Reader, Func<TypeNode, TypeNode> CopyType)? _loweringSource;

    public NativeSignatureReader(Func<string, string, TypeNode.Fqn>? nominal = null,
        Func<TypeNode, TypeNode>? project = null) => (_linkNodes, _project) = (new(nominal), project);

    NativeSignatureReader(NativeSignatureReader source, Func<TypeNode, TypeNode> copyType) =>
        (_linkNodes, _loweringSource) = (source._linkNodes, (source, copyType));

    public static (string Scope, string Name) NominalLeaf(MetadataReader md, EntityHandle type)
    {
        // Assembly.GetType consumes reflection names, in which '+' separates nested
        // names and the other special characters must be escaped when literal.
        static string Escape(string name) => name.IndexOfAny(['\\', '+', ',', '[', ']', '*', '&']) < 0
            ? name : string.Concat(name.Select(c => "\\+,[]*&".Contains(c) ? "\\" + c : c.ToString()));
        string name, ns;
        EntityHandle parent;
        if (type.Kind == HandleKind.TypeDefinition)
        {
            var def = md.GetTypeDefinition((TypeDefinitionHandle)type);
            name = Escape(md.GetString(def.Name)); ns = md.GetString(def.Namespace); parent = def.GetDeclaringType();
        }
        else
        {
            var reference = md.GetTypeReference((TypeReferenceHandle)type);
            name = Escape(md.GetString(reference.Name)); ns = md.GetString(reference.Namespace); parent = reference.ResolutionScope;
        }
        if (!parent.IsNil && parent.Kind is HandleKind.TypeReference or HandleKind.TypeDefinition)
        {
            var (scope, enclosing) = NominalLeaf(md, parent);
            return (scope, enclosing + "+" + name);
        }
        var assembly = parent.Kind == HandleKind.AssemblyReference
            ? md.GetAssemblyReference((AssemblyReferenceHandle)parent).GetAssemblyName().FullName
            : md.IsAssembly ? md.GetAssemblyDefinition().GetAssemblyName().FullName
            : "module:" + md.GetString(md.GetModuleDefinition().Name);
        return (assembly!, ns.Length == 0 ? name : Escape(ns) + "." + name);
    }

    // An InterfaceImpl/base edge owns its constructed declaration frame just
    // like a native member signature. Keep both readers on the same provider.
    public static TypeNode Type(MetadataReader reader, EntityHandle handle, TypeNode[]? arguments = null,
        Func<string, string, TypeNode.Fqn>? nominal = null)
    {
        var provider = new Provider<TypeNode>(nominal is null ? NodeFactory.Instance : new NodeFactory(nominal), arguments);
        return ReadType(reader, handle, provider);
    }

    static T ReadType<T>(MetadataReader reader, EntityHandle handle, Provider<T> provider) =>
        handle.Kind switch {
            HandleKind.TypeDefinition => provider.GetTypeFromDefinition(reader, (TypeDefinitionHandle)handle, 0),
            HandleKind.TypeReference => provider.GetTypeFromReference(reader, (TypeReferenceHandle)handle, 0),
            HandleKind.TypeSpecification => provider.GetTypeFromSpecification(reader, reader, (TypeSpecificationHandle)handle, 0),
            _ => throw new InvalidDataException("Native declaration owner is not a type"),
        };

    // The link shape and the scope-sensitive selection evidence use one decoder.
    // Shape may remain in an open declaration frame while Identity is instantiated
    // with the caller's correlated arguments. Nominal heads in the shape retain
    // the selected link scope; emitter inputs do not have the reflection evidence.
    public static ScopedType TypeWithIdentity(MetadataReader reader, EntityHandle handle, ScopedType[] arguments,
        Func<string, string, Type?> nominal, Func<string, Type?> core) =>
        ReadType(reader, handle, new Provider<ScopedType>(new ScopedFactory(nominal, core), arguments));

    // An unresolved metadata leaf still has a declared ECMA scope; an unbound
    // caller symbol does not. Neither is allowed to acquire a namesake TypeDef.
    public readonly record struct NominalOrigin(Type? Definition, string? UnresolvedScope);

    public sealed class ScopedType : IEquatable<ScopedType>
    {
        public TypeNode Shape { get; }
        public TypeNode Identity { get; }
        public ImmutableArray<NominalOrigin> Origins { get; }
        public ImmutableArray<ScopedType> Arguments { get; }

        ScopedType(TypeNode shape, TypeNode identity, ImmutableArray<NominalOrigin> origins,
            ImmutableArray<ScopedType> arguments = default) =>
            (Shape, Identity, Origins, Arguments) = (shape, identity, origins, arguments.IsDefault ? [] : arguments);

        public ScopedType WithShape(TypeNode shape) => new(shape, Identity, Origins, Arguments);
        public bool Equals(ScopedType? other) => other is not null && Identity == other.Identity
            && Origins.SequenceEqual(other.Origins);
        public override bool Equals(object? other) => other is ScopedType value && Equals(value);
        public override int GetHashCode()
        {
            var hash = new HashCode(); hash.Add(Identity);
            foreach (var origin in Origins) hash.Add(origin);
            return hash.ToHashCode();
        }

        internal static ScopedType Nominal(string name, Type? definition, string? scope = null, bool primitive = false)
        {
            var exact = definition?.FullName ?? name;
            var assembly = definition?.Assembly.GetName().Name
                ?? (scope is not null && !scope.StartsWith("module:", StringComparison.Ordinal)
                    ? new AssemblyName(scope).Name : null);
            return new(new TypeNode.Fqn(exact) { Assembly = primitive ? null : assembly },
                new TypeNode.Fqn(exact), [new(definition, definition == null ? scope : null)]);
        }

        internal static ScopedType Compose(Func<TypeNode[], TypeNode> construct, ScopedType[] children,
            ScopedType[]? arguments = null) => new(construct(children.Select(child => child.Shape).ToArray()),
                construct(children.Select(child => child.Identity).ToArray()),
                children.SelectMany(child => child.Origins).ToImmutableArray(), arguments?.ToImmutableArray() ?? []);

        public static ScopedType Owner(Type definition, ScopedType[] arguments) => Compose(
            nodes => ((TypeNode.Fqn)nodes[0]) with { Args = nodes.Length == 1 ? null : nodes[1..] },
            [Nominal(definition.FullName!, definition), .. arguments], arguments);

        // An unbound source TV stays its original symbol. Only a uniquely bound
        // caller leaf receives a definition; an ambiguous unscoped FQN stays opaque.
        // This walks an existing typed value, not a second metadata decoder.
        public static ScopedType Bind(TypeNode type, Func<TypeNode.Fqn, Type?> definition,
            Func<TypeNode, TypeNode.Fqn?> nominalRepresentation)
        {
            ScopedType Child(TypeNode value) => Bind(value, definition, nominalRepresentation);
            ScopedType Make(Func<TypeNode[], TypeNode> build, params ScopedType[] children) =>
                Compose(build, children).WithShape(type);
            ScopedType Named(TypeNode.Fqn named)
            {
                var arguments = named.Args?.Select(Child).ToArray();
                return Compose(nodes => ((TypeNode.Fqn)nodes[0]) with { Args = nodes.Length == 1 ? null : nodes[1..] },
                    [Nominal(named.Name, definition(named)), .. arguments ?? []], arguments).WithShape(type);
            }
            if (nominalRepresentation(type) is { } representation) return Named(representation);
            return type switch {
                TypeNode.Fqn named => Named(named),
                TypeNode.Tv or TypeNode.Star => new(type, type, []),
                TypeNode.Array array => Make(nodes => array with { Elem = nodes[0] }, Child(array.Elem)),
                TypeNode.ByRef reference => Make(nodes => reference with { Of = nodes[0] }, Child(reference.Of)),
                TypeNode.Ptr pointer => Make(nodes => pointer with { Of = nodes[0] }, Child(pointer.Of)),
                TypeNode.Nullable nullable => Make(nodes => nullable with { Of = nodes[0] }, Child(nullable.Of)),
                TypeNode.Oblivious oblivious => Make(nodes => oblivious with { Of = nodes[0] }, Child(oblivious.Of)),
                TypeNode.Projection projection => Make(nodes => projection with { Of = nodes[0] }, Child(projection.Of)),
                TypeNode.Mod modifier => Make(nodes => modifier with { M = nodes[0], Of = nodes[1] },
                    Child(modifier.M), Child(modifier.Of)),
                TypeNode.FnPtr pointer => Make(nodes => pointer with { Ret = nodes[0], Params = nodes[1..] },
                    [Child(pointer.Ret), .. pointer.Params.Select(Child)]),
                TypeNode.Fn function => Make(nodes => function with {
                    Ret = nodes[0], Params = nodes.Skip(1).Take(function.Params.Length).ToArray(),
                    Recv = function.Recv is null ? null : nodes[1 + function.Params.Length],
                    Ctx = function.Ctx is null ? null : nodes[(1 + function.Params.Length + (function.Recv is null ? 0 : 1))..],
                }, [Child(function.Ret), .. function.Params.Select(Child),
                    .. function.Recv is null ? [] : new[] { Child(function.Recv) },
                    .. (function.Ctx ?? []).Select(Child)]),
                _ => throw new InvalidDataException("Unknown native source type shape"),
            };
        }
    }

    interface IFactory<T>
    {
        T Compose(Func<TypeNode[], TypeNode> construct, T[] children, T[]? arguments = null);
        T Nominal(MetadataReader reader, EntityHandle handle);
        T Primitive(string name);
    }

    sealed class NodeFactory(Func<string, string, TypeNode.Fqn>? nominal = null,
        Func<MetadataReader, EntityHandle, TypeNode.Fqn>? resolveDefinition = null) : IFactory<TypeNode>
    {
        internal static readonly NodeFactory Instance = new();
        public TypeNode Compose(Func<TypeNode[], TypeNode> construct, TypeNode[] children, TypeNode[]? arguments = null) => construct(children);
        public TypeNode Nominal(MetadataReader reader, EntityHandle handle)
        {
            if (resolveDefinition is not null) return resolveDefinition(reader, handle);
            var leaf = NominalLeaf(reader, handle);
            return nominal?.Invoke(leaf.Scope, leaf.Name) ?? new TypeNode.Fqn(leaf.Name);
        }
        public TypeNode Primitive(string name) => new TypeNode.Fqn(name);
    }

    sealed class ScopedFactory(Func<string, string, Type?> nominal, Func<string, Type?> core) : IFactory<ScopedType>
    {
        public ScopedType Compose(Func<TypeNode[], TypeNode> construct, ScopedType[] children, ScopedType[]? arguments = null) =>
            ScopedType.Compose(construct, children, arguments);
        public ScopedType Nominal(MetadataReader reader, EntityHandle handle)
        {
            var leaf = NominalLeaf(reader, handle);
            return ScopedType.Nominal(leaf.Name, nominal(leaf.Scope, leaf.Name), leaf.Scope);
        }
        public ScopedType Primitive(string name) => ScopedType.Nominal(name, core(name), primitive: true);
    }
    public sealed record Signature(TypeNode Return, TypeNode[] Parameters);

    // The occurrence is selected by the attribute's parent, not by comparing
    // signatures. Keep the row's own type/method variables and nominal scope.
    internal static TypeNode DeclarationSlot(MetadataReader reader, EntityHandle owner, int sequence = 0)
    {
        var provider = new Provider<TypeNode>(new NodeFactory((scope, name) =>
            new TypeNode.Fqn(name) { Assembly = new AssemblyName(scope).Name }), exactArrayShape: true);
        if (owner.Kind == HandleKind.FieldDefinition)
            return reader.GetFieldDefinition((FieldDefinitionHandle)owner).DecodeSignature(provider, reader);
        var signature = ReadDeclaration(reader, owner, provider);
        return sequence == 0 ? signature.ReturnType : signature.ParameterTypes[sequence - 1];
    }

    public static MethodSignature<TypeNode> Declaration(MetadataReader reader, EntityHandle method,
        TypeNode[]? arguments = null, Func<string, string, TypeNode.Fqn>? nominal = null) =>
        ReadDeclaration(reader, method,
            new Provider<TypeNode>(nominal is null ? NodeFactory.Instance : new NodeFactory(nominal), arguments));

    public static MethodSignature<TypeNode> ResolvedDeclaration(MetadataReader reader, EntityHandle method,
        Func<MetadataReader, EntityHandle, TypeNode.Fqn> resolveDefinition,
        TypeNode[]? typeArguments = null, TypeNode[]? methodArguments = null) =>
        ReadDeclaration(reader, method, new Provider<TypeNode>(new NodeFactory(resolveDefinition: resolveDefinition),
            typeArguments, methodArguments: methodArguments));

    public static TypeNode ResolvedType(MetadataReader reader, EntityHandle type,
        Func<MetadataReader, EntityHandle, TypeNode.Fqn> resolveDefinition, TypeNode[]? typeArguments = null,
        TypeNode[]? methodArguments = null) =>
        ReadType(reader, type, new Provider<TypeNode>(new NodeFactory(resolveDefinition: resolveDefinition),
            typeArguments, methodArguments: methodArguments));

    public static MethodSignature<ScopedType> DeclarationWithIdentity(MetadataReader reader, EntityHandle method,
        ScopedType[] arguments, Func<string, string, Type?> nominal, Func<string, Type?> core) =>
        ReadDeclaration(reader, method, new Provider<ScopedType>(new ScopedFactory(nominal, core), arguments));

    static MethodSignature<T> ReadDeclaration<T>(MetadataReader reader, EntityHandle method, Provider<T> provider) =>
        method.Kind == HandleKind.MethodDefinition
            ? reader.GetMethodDefinition((MethodDefinitionHandle)method).DecodeSignature(provider, reader)
            : reader.GetMemberReference((MemberReferenceHandle)method).DecodeMethodSignature(provider, reader);
    readonly Dictionary<(string Path, Guid Mvid, int Token), Signature> _methods = new();
    readonly Dictionary<(string Path, Guid Mvid, int Token), TypeNode> _fields = new();

    // Reuse the fixed decoder without exposing its mutable type trees to lowering.
    internal NativeSignatureReader ForLowering(Func<TypeNode, TypeNode> copyType) =>
        new(_loweringSource?.Reader ?? this, copyType);

    public static bool ContainsPointer(Type type) => type.IsFunctionPointer
        || type.HasElementType && ContainsPointer(type.GetElementType()!)
        || type.IsConstructedGenericType && type.GetGenericArguments().Any(ContainsPointer);

    public Signature? Method(MethodBase method)
    {
        if (!(method is MethodInfo info && ContainsPointer(info.ReturnType))
            && !method.GetParameters().Any(parameter => ContainsPointer(parameter.ParameterType))) return null;
        return ExactMethod(method);
    }

    public Signature ExactMethod(MethodBase method)
    {
        try { return ReadExactMethod(method); }
        catch (UnrepresentableArrayShape ex) { throw new InvalidDataException(ex.Message, ex); }
    }

    Signature ReadExactMethod(MethodBase method) =>
        ReadExactMethod((method.Module.FullyQualifiedName, method.Module.ModuleVersionId, method.MetadataToken));

    Signature ReadExactMethod((string Path, Guid Mvid, int Token) key)
    {
        if (_methods.TryGetValue(key, out var cached)) return cached;
        var result = _loweringSource is { } source
            ? CopySignature(source.Reader.ReadExactMethod(key), source.CopyType)
            : DecodeMethod(key.Path, key.Token);
        _methods.Add(key, result);
        return result;
    }

    static Signature CopySignature(Signature signature, Func<TypeNode, TypeNode> copyType)
    {
        var ret = copyType(signature.Return);
        var parameters = new TypeNode[signature.Parameters.Length];
        for (var i = 0; i < parameters.Length; i++) parameters[i] = copyType(signature.Parameters[i]);
        return new(ret, parameters);
    }

    Signature DecodeMethod(string path, int token)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var signature = reader.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(token))
            .DecodeSignature(new Provider<TypeNode>(_linkNodes), reader);
        return _project is null
            ? new Signature(signature.ReturnType, signature.ParameterTypes.ToArray())
            : new Signature(_project(signature.ReturnType), signature.ParameterTypes.Select(_project).ToArray());
    }

    // A native shape with no TypeNode representation cannot match an
    // exact TypeNode signature. Do not suppress bad metadata or missing types.
    public Signature? TryExactMethod(MethodBase method)
    {
        try { return ReadExactMethod(method); }
        catch (UnrepresentableArrayShape) { return null; }
    }

    internal sealed class UnrepresentableArrayShape()
        : NotSupportedException("Bounded native array signatures are not supported by the target persisted encoder");

    public TypeNode? Field(FieldInfo field)
    {
        if (!ContainsPointer(field.FieldType)) return null;
        return ExactField(field);
    }

    public TypeNode ExactField(FieldInfo field) =>
        ReadExactField((field.Module.FullyQualifiedName, field.Module.ModuleVersionId, field.MetadataToken));

    TypeNode ReadExactField((string Path, Guid Mvid, int Token) key)
    {
        if (_fields.TryGetValue(key, out var cached)) return cached;
        var type = _loweringSource is { } source
            ? source.CopyType(source.Reader.ReadExactField(key))
            : DecodeField(key.Path, key.Token);
        _fields.Add(key, type);
        return type;
    }

    TypeNode DecodeField(string path, int token)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        return reader.GetFieldDefinition((FieldDefinitionHandle)MetadataTokens.Handle(token))
            .DecodeSignature(new Provider<TypeNode>(_linkNodes, exactArrayShape: true), reader);
    }

    sealed class Provider<T>(IFactory<T> factory, T[]? arguments = null, bool exactArrayShape = false,
        T[]? methodArguments = null) : ISignatureTypeProvider<T, MetadataReader>
    {
        public T GetArrayType(T element, ArrayShape shape)
        {
            if (exactArrayShape)
                return factory.Compose(nodes => TypeNode.ArrayFromWire(nodes[0], shape.Rank,
                    shape.Sizes.ToArray(), shape.LowerBounds.ToArray()), [element]);
            if (shape.Sizes.Length != 0 || shape.LowerBounds.Any(bound => bound != 0))
                throw new UnrepresentableArrayShape();
            return factory.Compose(nodes => TypeNode.Array.General(nodes[0], shape.Rank), [element]);
        }
        public T GetSZArrayType(T element) => factory.Compose(nodes => new TypeNode.Array(nodes[0]), [element]);
        public T GetByReferenceType(T element) => factory.Compose(nodes => new TypeNode.ByRef(nodes[0]), [element]);
        public T GetPointerType(T element) => factory.Compose(nodes => new TypeNode.Ptr(nodes[0]), [element]);
        public T GetModifiedType(T modifier, T type, bool required) => factory.Compose(nodes => new TypeNode.Mod(required, nodes[0], nodes[1]), [modifier, type]);
        public T GetPinnedType(T element) => element;
        public T GetFunctionPointerType(MethodSignature<T> signature) => factory.Compose(nodes => new TypeNode.FnPtr(
            signature.Header.RawValue, signature.GenericParameterCount, signature.RequiredParameterCount,
            nodes[0], nodes[1..]), [signature.ReturnType, .. signature.ParameterTypes]);
        public T GetGenericMethodParameter(MetadataReader reader, int index) =>
            methodArguments is not null && index < methodArguments.Length ? methodArguments[index]
                : factory.Compose(_ => new TypeNode.Tv("method", index), []);
        public T GetGenericTypeParameter(MetadataReader reader, int index) =>
            arguments is not null && index < arguments.Length ? arguments[index] : factory.Compose(_ => new TypeNode.Tv("type", index), []);
        public T GetGenericInstantiation(T generic, ImmutableArray<T> arguments) => factory.Compose(nodes => nodes[0] is TypeNode.Fqn named
            ? named with { Args = nodes[1..] }
            : throw new InvalidDataException("Native generic signature has no named definition"), [generic, .. arguments], arguments.ToArray());
        public T GetPrimitiveType(PrimitiveTypeCode code) => factory.Primitive(code switch {
            PrimitiveTypeCode.Void => "System.Void", PrimitiveTypeCode.Boolean => "System.Boolean",
            PrimitiveTypeCode.Char => "System.Char", PrimitiveTypeCode.SByte => "System.SByte",
            PrimitiveTypeCode.Byte => "System.Byte", PrimitiveTypeCode.Int16 => "System.Int16",
            PrimitiveTypeCode.UInt16 => "System.UInt16", PrimitiveTypeCode.Int32 => "System.Int32",
            PrimitiveTypeCode.UInt32 => "System.UInt32", PrimitiveTypeCode.Int64 => "System.Int64",
            PrimitiveTypeCode.UInt64 => "System.UInt64", PrimitiveTypeCode.Single => "System.Single",
            PrimitiveTypeCode.Double => "System.Double", PrimitiveTypeCode.String => "System.String",
            PrimitiveTypeCode.Object => "System.Object", PrimitiveTypeCode.IntPtr => "System.IntPtr",
            PrimitiveTypeCode.UIntPtr => "System.UIntPtr", PrimitiveTypeCode.TypedReference => "System.TypedReference",
            _ => throw new InvalidDataException($"Unknown native signature primitive {code}"),
        });
        public T GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte kind) => factory.Nominal(reader, handle);
        public T GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte kind) => factory.Nominal(reader, handle);
        public T GetTypeFromSpecification(MetadataReader reader, MetadataReader context, TypeSpecificationHandle handle, byte kind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, reader);
    }
}
