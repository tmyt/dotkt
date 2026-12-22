#nullable enable
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Immutable;
using KType = DotKt.Klib.Metadata.Type;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Bir;
using DotKt.Klib.Metadata;
using MessagePack;

internal sealed partial class MetadataAttributes
{
    private sealed record DeclarationIndex(Dictionary<int, DeclarationIdentityMetadata> Methods,
        Dictionary<TypeDefinitionHandle, TypeMetadata> Owners,
        Dictionary<MethodDefinitionHandle, (bool Receiver, int Contexts)> Roles);

    internal DeclarationSlotRole SlotRole(ParameterHandle parameter)
    {
        var role = Slot(parameter)?.Role ?? DeclarationSlotRole.Ordinary;
        if (role != DeclarationSlotRole.Ordinary || parameter.IsNil || !IsDotKtAssembly) return role;
        var method = _slotParameterOwners.Value[MetadataTokens.GetRowNumber(parameter)];
        if (!Declarations.Roles.TryGetValue(method, out var roles)) return role;
        int index = _md.GetParameter(parameter).SequenceNumber - 1;
        if (roles.Receiver)
        {
            if (index == 0) return DeclarationSlotRole.ExtensionReceiver;
            index--;
        }
        return (uint)index < (uint)roles.Contexts ? DeclarationSlotRole.ContextParameter : role;
    }

    private DeclarationIndex? _declarations;

    private Dictionary<MethodDefinitionHandle, EventAccessors>? _eventAdders;
    internal IReadOnlyDictionary<MethodDefinitionHandle, EventAccessors> EventAdders =>
        _eventAdders ??= _md.EventDefinitions.Select(handle => _md.GetEventDefinition(handle).GetAccessors())
            .Where(row => !row.Adder.IsNil).ToDictionary(row => row.Adder);

    public bool OwnsKotlinAbi(TypeDefinitionHandle owner) => IsDotKtAssembly
        && TypeFacts(owner) is { } facts && (facts.Role is KotlinTypeRole.Authored or KotlinTypeRole.Implementation
            or KotlinTypeRole.FileFacade || facts.HasFlag(KotlinTypeFlags.ConstructedDispatch) ||
            facts.Representation is not null || facts.Companion is not null || facts.Statics is not null);

    internal TypeMetadata? TypeFacts(TypeDefinitionHandle owner)
    {
        if (owner.IsNil || !IsDotKtAssembly) return null;
        var facts = PhysicalTypeFacts(owner);
        return Declarations.Owners.GetValueOrDefault(owner) ?? facts;
    }

    internal IReadOnlyDictionary<int, TypeMetadata> ReadTypeTable()
    {
        ValidateTypeMetadata();
        return _types.Where(pair => pair.Value is not null).Select(pair => pair.Key)
            .Union(Declarations.Owners.Keys).ToDictionary(h => MetadataTokens.GetToken(h), h => TypeFacts(h)!);
    }

    public string? SourceTypeVisibility(TypeDefinitionHandle handle)
    {
        var facts = TypeFacts(handle);
        if (facts?.Visibility is { } visibility) return visibility;
        var definition = _md.GetTypeDefinition(handle);
        return facts?.Role == KotlinTypeRole.Authored &&
            (definition.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.NestedAssembly ? "internal" : null;
    }

    // Origin can refer to the joined FIR name, not just the physical delta.
    internal string? KotlinSourceMethodName(MethodDefinitionHandle method) =>
        Member(method)?.Origin?.ResolveName(_md.GetString(_md.GetMethodDefinition(method).Name), DeclarationIdentity(method));

    internal DeclarationIdentityMetadata? DeclarationIdentity(EntityHandle owner) =>
        !owner.IsNil && owner.Kind == HandleKind.MethodDefinition
            ? ReadIdentityTable().GetValueOrDefault(MetadataTokens.GetToken(owner)) : null;

    internal IReadOnlyDictionary<int, DeclarationIdentityMetadata> ReadIdentityTable() => Declarations.Methods;

    // Slot validation can precede the declaration join. Decode the envelope
    // and its original operands once, before dll2klib edits the fragments.
    internal sealed record FirModule(Header? Header, IReadOnlyList<Fragment> Parts, byte[] Entries)
    {
        internal readonly FirCallableTypes.Link[] Links = Parts.SelectMany(part =>
            new FirCallableTypes(part.Message).Links()).ToArray();
    }

    private FirModule? _module;
    private FirModule Module => LazyInitializer.EnsureInitialized(ref _module, () =>
        !IsStandardLibrary && DefinesTrustedCarrier(CompilerCarrierCatalog.KotlinMetadata)
            ? ParseDeclarations() : new FirModule(null, [], []));

    private DeclarationIndex Declarations =>
        LazyInitializer.EnsureInitialized(ref _declarations, () => IndexDeclarations(Module));

    internal (Header Header, IReadOnlyList<Fragment> Parts) ReadDeclarations()
    {
        var module = Module;
        // dll2klib consumes the links while projecting the KLIB. Index the
        // original rows first; bir2cir needs only this index, not the graph.
        LazyInitializer.EnsureInitialized(ref _declarations, () => IndexDeclarations(module));
        return (module.Header!, module.Parts);
    }

    // Parse the upstream graph in place. Protobuf retains unrecognized fields, and no
    // existing row in the declaration's string, type or qualified-name tables moves.
    private FirModule ParseDeclarations()
    {
        var payload = CarrierPayloads(MetadataTokens.EntityHandle(0x20000001),
            CompilerCarrierCatalog.KotlinMetadata).Single();
        return DecodeDeclarations(payload.Codec, payload.Content);
    }

    internal static FirModule DecodeDeclarations(string codec, byte[] content)
    {
        var reader = new MessagePackReader(BirCarrier.LogicalMessagePack(codec, content, BirCarrier.KlibV1));
        reader.ReadArrayHeader();
        var count = reader.ReadArrayHeader() - 1;
        var header = Header.Parser.ParseFrom(reader.ReadBytes()!.Value.ToArray());
        var parts = new List<Fragment>(count);
        for (var i = 0; i < count; i++)
        {
            var fragment = PackageFragment.Parser.ParseFrom(reader.ReadBytes()!.Value.ToArray());
            KlibStringTables.RestoreIndexedTable(fragment.Strings);
            parts.Add(new Fragment(fragment.FqName, fragment));
        }
        return new(header, parts, reader.ReadBytes()!.Value.ToArray());
    }

    private Dictionary<int, FirMethodTypes>? _firTypes;
    private Dictionary<int, FirMethodTypes> LinkedMethods =>
        LazyInitializer.EnsureInitialized(ref _firTypes, () => Module.Links.Where(HasSlotFrame)
            .ToDictionary(link => link.Operand, link => link.Types!));

    private bool HasSlotFrame(FirCallableTypes.Link link)
    {
        var method = (MethodDefinitionHandle)MetadataTokens.EntityHandle(link.Operand);
        return link.Types != null && !EventAdders.ContainsKey(method);
    }

    private FirMethodTypes? FirTypes(MethodDefinitionHandle method) =>
        LinkedMethods.GetValueOrDefault(MetadataTokens.GetToken(method));

    private DeclarationIndex IndexDeclarations(FirModule module)
    {
        var members = ReadMemberTable();
        var firNames = module.Links.Where(link => link.Name != null &&
                !EventAdders.ContainsKey((MethodDefinitionHandle)MetadataTokens.EntityHandle(link.Operand)))
            .ToDictionary(link => link.Operand, link => link.Name!);
        var entries = new HashSet<int>();
        for (int i = 0; i < module.Entries.Length; i += sizeof(int))
            entries.Add(BinaryPrimitives.ReadInt32LittleEndian(module.Entries.AsSpan(i)));

        // Generated entries point to their source, which can itself be a
        // generated entry (e.g. a continuation of a projected method).
        // A physical-only helper never becomes a callable through this edge.
        string? SourceName(int token)
        {
            if (firNames.TryGetValue(token, out var name)) return name;
            var handle = MetadataTokens.EntityHandle(token);
            if (handle.Kind != HandleKind.MethodDefinition) return null;
            var method = (MethodDefinitionHandle)handle;
            var member = members.GetValueOrDefault(token);
            if (member?.Callable == null && !entries.Contains(token))
                return _md.GetString(_md.GetMethodDefinition(method).Name);
            if (member?.Callable?.DistinctName is { } distinct) return distinct;
            if (member?.Link is { Role: MethodRole.Projection or MethodRole.Continuation } link &&
                SourceName(link.Row()) is { } original) return original;
            return NativePropertyAccessor(method)?.Name ?? _md.GetString(_md.GetMethodDefinition(method).Name);
        }

        DeclarationIdentityMetadata FromRow(int token, DeclarationIdentityMetadata? delta = null)
        {
            var handle = (MethodDefinitionHandle)MetadataTokens.EntityHandle(token);
            delta ??= new(MethodReference(handle));
            if (module.Header == null || delta.DistinctName != null || SourceName(token) is not { } name) return delta;
            return _md.StringComparer.Equals(_md.GetMethodDefinition(handle).Name, name)
                ? delta : delta with { DistinctName = name };
        }

        // An authored top-level class (in particular @ClrClass, which has no
        // Kotlin method links) can itself carry CompilerGenerated. Its exact FIR
        // classifier still wins over the CLR implementation default.
        var classifiers = new HashSet<(string Package, string MetadataName)>();
        var roles = new Dictionary<MethodDefinitionHandle, (bool, int)>();
        var owners = new Dictionary<TypeDefinitionHandle, TypeMetadata>();
        var sourceOwners = new Dictionary<TypeDefinitionHandle, FirOwner?>();
        var links = module.Links;
        var rows = members.Where(pair => pair.Value.Callable != null)
            .ToDictionary(pair => pair.Key, pair => FromRow(pair.Key, pair.Value.Callable));
        // FIR does not describe every callable entry (e.g. a retained
        // override or a lowered dispatch entry). Only the producer knows
        // which of the remaining MethodDefs have Kotlin call semantics.
        foreach (var token in entries)
            rows.Add(token, FromRow(token));
        foreach (var (token, topLevel, name, parameters, primary, receiver, contexts, _, sourceOwner) in links)
        {
            var method = (MethodDefinitionHandle)MetadataTokens.EntityHandle(token);
            var physical = _md.GetMethodDefinition(method);
            var owner = physical.GetDeclaringType();
            if (topLevel) owners[owner] = new(KotlinTypeRole.FileFacade);
            else if ((physical.Attributes & MethodAttributes.Static) == 0)
            {
                owners.TryAdd(owner, new(KotlinTypeRole.Authored));
                if (!sourceOwners.TryAdd(owner, sourceOwner) && sourceOwners[owner] != sourceOwner)
                    sourceOwners[owner] = null;
            }
            // A field-like event uses its add method to select the Event row.
            // It is not the Kotlin property's getter.
            if (EventAdders.ContainsKey(method)) continue;
            if (receiver || contexts != 0)
            {
                var member = Member(method);
                if (((member?.Flags ?? MemberFlags.None) & MemberFlags.PhysicalParameterRoles) == 0)
                    roles[method] = (receiver && member?.CompanionExtension == null, contexts);
            }
            var delta = rows.GetValueOrDefault(token) ?? new DeclarationIdentityMetadata(MethodReference(method));
            var reified = parameters?.Select((p, i) => p.Reified ? i : -1).Where(i => i >= 0).ToArray();
            rows[token] = delta with {
                DistinctName = name != null && !_md.StringComparer.Equals(physical.Name, name) ? name : null,
                ConstructorPrimary = primary ?? delta.ConstructorPrimary,
                Reified = reified is { Length: > 0 } ? reified : delta.Reified,
            };
        }
        foreach (var (_, fragment) in module.Parts)
        {
            var strings = fragment.Strings.String;
            foreach (var type in fragment.Class)
            {
                var names = fragment.QualifiedNames.QualifiedName;
                var q = names[type.FqName];
                if (q.ParentQualifiedName >= 0 &&
                    names[q.ParentQualifiedName].Kind != QualifiedNameTable.Types.QualifiedName.Types.Kind.Package) continue;
                var simple = strings[q.ShortName];
                var arity = type.TypeParameter.Count;
                classifiers.Add((fragment.FqName, arity == 0 ? simple : simple + "`" + arity));
            }
        }
        if (module.Header != null)
        {
            foreach (var handle in _md.TypeDefinitions)
            {
                if (owners.ContainsKey(handle) || _trusted.Value.ByDefinition.ContainsKey(handle) ||
                    !HasFrameworkCompilerGenerated(handle)) continue;
                var def = _md.GetTypeDefinition(handle);
                if (def.GetDeclaringType().IsNil &&
                    classifiers.Contains((_md.GetString(def.Namespace), _md.GetString(def.Name)))) continue;
                owners[handle] = new(KotlinTypeRole.Implementation);
            }
        }
        foreach (var (handle, inferred) in owners.ToArray())
        {
            var physical = PhysicalTypeFacts(handle) ?? new TypeMetadata();
            if (physical.Role != KotlinTypeRole.None) owners[handle] = physical;
            else if (inferred.Role == KotlinTypeRole.Authored && sourceOwners[handle] is { } source)
                owners[handle] = source.Restore(physical);
            else owners[handle] = physical with { Role = inferred.Role };
        }
        return new(rows, owners, roles);
    }
}

// A selected instance MethodDef links its declaring TypeDef to the enclosing
// FIR class. This relation is shared by constructors and ordinary members.
internal sealed class FirOwner(Class declaration, int arity,
    ImmutableSortedDictionary<int, ImmutableArray<TypeNode>>? bounds = null)
{
    private readonly ImmutableSortedDictionary<int, string> variance = declaration.TypeParameter
        .Select((p, i) => (p.Variance, Index: arity - declaration.TypeParameter.Count + i))
        .Where(p => p.Variance != TypeParameter.Types.Variance.Inv)
        .ToImmutableSortedDictionary(p => p.Index, p => p.Variance == TypeParameter.Types.Variance.Out ? "out" : "in");

    internal TypeMetadata Restore(TypeMetadata physical)
    {
        var hierarchy = physical.Hierarchy;
        if (bounds != null)
        {
            // In an expanded frame even an empty row clears physical
            // constraints. An ordinary frame has no such synthetic bounds.
            var defaults = hierarchy?.NullableFrame != null ? bounds :
                bounds.RemoveRange(bounds.Where(p => p.Value.IsEmpty).Select(p => p.Key));
            if (!defaults.IsEmpty)
                hierarchy = (hierarchy ?? new TypeHierarchyMetadata()) with {
                    Bounds = hierarchy?.Bounds is { } delta ? defaults.SetItems(delta) : defaults
                };
        }
        if (!variance.IsEmpty)
            hierarchy = (hierarchy ?? new TypeHierarchyMetadata()) with {
                Variances = hierarchy?.Variances is { } delta ? variance.SetItems(delta) : variance
            };
        return physical with { Role = KotlinTypeRole.Authored, Hierarchy = hierarchy };
    }

    internal TypeMetadata Delta(TypeMetadata source, int physicalArity)
    {
        var hierarchy = source.Hierarchy;
        if ((hierarchy?.NullableFrame?.SourceArity ?? physicalArity) != arity) return source;
        if (bounds != null && hierarchy?.Bounds is { } rows)
        {
            var remaining = rows.RemoveRange(bounds.Where(p => rows.TryGetValue(p.Key, out var row) &&
                row.Length == p.Value.Length && row.Zip(p.Value, TypeNodeDataEquality.Equal).All(equal => equal)).Select(p => p.Key));
            hierarchy = hierarchy with { Bounds = remaining.IsEmpty ? null : remaining };
            if (hierarchy.PartCount == 0) hierarchy = null;
        }
        if (variance.Count > 0)
        {
            if (hierarchy?.Variances is not { } actual || variance.Keys.Any(i => !actual.ContainsKey(i)))
                return source;
            var remaining = actual.RemoveRange(variance.Where(p => actual[p.Key] == p.Value).Select(p => p.Key));
            hierarchy = hierarchy with { Variances = remaining.IsEmpty ? null : remaining };
            if (hierarchy.PartCount == 0) hierarchy = null;
        }
        return source with { Role = KotlinTypeRole.None, Hierarchy = hierarchy };
    }
}

// Both ends project the exact same fragment. Only the writer compares this
// projection with the post-lowering shape; the reader never searches by name.
internal sealed class FirCallableTypes(PackageFragment fragment)
{
    private readonly Dictionary<int, (string Assembly, string? Name)> native = fragment.NativeAuthority.Chunk(3)
        .ToDictionary(p => p[0], p => (fragment.Strings.String[p[1]], p[2] == 0 ? null : fragment.Strings.String[p[2] - 1]));
    private readonly Dictionary<int, string> scopes = fragment.ClassifierAuthority.Chunk(2)
        .ToDictionary(p => p[0], p => fragment.Strings.String[p[1]]);
    private readonly Dictionary<int, Class> classes = fragment.Class.ToDictionary(c => c.FqName);

    // BIR numbers captured type variables outermost first. A nested (non-inner)
    // declaration starts a fresh frame, even if its enclosing class is generic.
    private IList<TypeParameter> Frame(Class? owner)
    {
        const int inner = 1 << 9;
        if (owner == null) return [];
        if ((owner.Flags & inner) == 0) return owner.TypeParameter;
        var parent = fragment.QualifiedNames.QualifiedName[owner.FqName].ParentQualifiedName;
        return [.. Frame(classes[parent]), .. owner.TypeParameter];
    }

    internal sealed record Link(int Operand, bool TopLevel, string? Name, IList<TypeParameter>? TypeParameters,
        bool? Primary, bool Receiver, int Contexts, FirMethodTypes? Types, FirOwner? Owner = null);

    internal IEnumerable<Link> Links()
    {
        foreach (var link in Members(fragment.Package.Function, fragment.Package.Property, null)) yield return link;
        foreach (var owner in fragment.Class)
        {
            var frame = Frame(owner);
            // Enclosing parameters have their own type tables. Only this
            // class's declared bounds belong to its table and its suffix.
            var read = Types(owner.TypeTable, frame, []);
            var bounds = ImmutableSortedDictionary.CreateBuilder<int, ImmutableArray<TypeNode>>();
            for (var i = frame.Count - owner.TypeParameter.Count; i < frame.Count; i++)
                if (Bounds(frame[i], read) is { } row) bounds.Add(i, [.. row]);
            var source = new FirOwner(owner, frame.Count, bounds.Count == 0 ? null : bounds.ToImmutable());
            foreach (var link in Members(owner.Function, owner.Property, owner)) yield return link with { Owner = source };
            foreach (var ctor in owner.Constructor)
                foreach (var (operand, _) in Operands(ctor.CompilerPluginData))
                    yield return new(operand, false, null, null, (ctor.Flags & (1 << 4)) == 0, false, 0,
                        Method(owner.TypeTable, frame, [], null, -1, ctor.ValueParameter, null, -1), source);
        }
    }

    private IEnumerable<Link> Members(IEnumerable<Function> functions, IEnumerable<Property> properties, Class? owner)
    {
        var strings = fragment.Strings.String;
        var table = owner == null ? fragment.Package.TypeTable : owner.TypeTable;
        var frame = Frame(owner);
        foreach (var fn in functions)
            foreach (var (operand, _) in Operands(fn.CompilerPluginData))
                yield return new(operand, owner == null, strings[fn.Name], fn.TypeParameter, null,
                    fn.HasReceiverTypeId || fn.ReceiverType != null, fn.ContextParameter.Count,
                    Method(fn.TypeTable ?? table, frame, fn.TypeParameter,
                        fn.ReceiverType, fn.HasReceiverTypeId ? fn.ReceiverTypeId : -1,
                        fn.ContextParameter.Concat(fn.ValueParameter), fn.ReturnType, fn.ReturnTypeId,
                        suspend: (fn.Flags & (1 << 13)) != 0));
        foreach (var property in properties)
            foreach (var (operand, setter) in Operands(property.CompilerPluginData))
                yield return new(operand, owner == null, strings[property.Name], property.TypeParameter, null,
                    property.HasReceiverTypeId || property.ReceiverType != null, property.ContextParameter.Count,
                    Method(table, frame, property.TypeParameter,
                        property.ReceiverType, property.HasReceiverTypeId ? property.ReceiverTypeId : -1,
                        property.ContextParameter, property.ReturnType, property.ReturnTypeId, setter));
    }

    private IEnumerable<(int Token, bool Setter)> Operands(IEnumerable<CompilerPluginData> data)
    {
        foreach (var link in data)
            if (fragment.Strings.String[link.PluginId] is "dotkt.binding" or "dotkt.setter")
            {
                var token = BinaryPrimitives.ReadInt32LittleEndian(link.Data.Span);
                if (token != 0) yield return (token, fragment.Strings.String[link.PluginId] == "dotkt.setter");
            }
    }

    // The FIR row already records ClassId's package/class boundary.
    // Preserve it for nested classifiers, independently of their CLR spelling.
    internal static (string Name, TypeNode.SourceClassifier? Path) Qualified(PackageFragment fragment, int index)
    {
        var parts = new Stack<string>();
        var classes = 0;
        while (index >= 0)
        {
            var q = fragment.QualifiedNames.QualifiedName[index];
            if (q.Kind == QualifiedNameTable.Types.QualifiedName.Types.Kind.Class) classes++;
            parts.Push(fragment.Strings.String[q.ShortName]);
            index = q.ParentQualifiedName;
        }
        var name = string.Join('.', parts);
        if (classes < 2) return (name, null);
        var path = parts.ToArray();
        var boundary = path.Length - classes;
        return (name, new(string.Join(".", path, 0, boundary), path[boundary..^1], path[^1]));
    }

    private Func<KType?, int, TypeNode?> Types(TypeTable? table, IList<TypeParameter> owner, IList<TypeParameter> method)
    {
        (string Name, TypeNode.SourceClassifier? Path) Qualified(int index) => FirCallableTypes.Qualified(fragment, index);
        TypeNode? Type(KType? value, int id)
        {
            var type = value ?? table!.Type[id];
            TypeNode? node = null;
            if (type.HasTypeParameterName || type.HasTypeParameter)
            {
                node = Variable(method, "method") ?? Variable(owner, "type");
                TypeNode? Variable(IList<TypeParameter> parameters, string scope)
                {
                    for (int i = parameters.Count - 1; i >= 0; i--)
                        if (type.HasTypeParameterName ? parameters[i].Name == type.TypeParameterName : parameters[i].Id == type.TypeParameter)
                            return new TypeNode.Tv(scope, i);
                    return null;
                }
            }
            else if (type.HasClassName)
            {
                var (name, path) = Qualified(type.ClassName);
                // Constructed applications, unlike binders, use Kotlin's own-then-enclosing order.
                var arguments = type.Argument.AsEnumerable();
                for (var part = type; part.OuterType != null || part.HasOuterTypeId;)
                {
                    part = part.OuterType ?? table!.Type[part.OuterTypeId];
                    arguments = arguments.Concat(part.Argument);
                }
                var projected = arguments.ToArray();
                var args = new TypeNode[projected.Length];
                for (int j = 0; j < args.Length; j++)
                {
                    var a = projected[j];
                    if (a.Projection == KType.Types.Argument.Types.Projection.Star) args[j] = new TypeNode.Star();
                    else if (Type(a.Type, a.TypeId) is { } argument) args[j] = a.Projection switch
                    {
                        KType.Types.Argument.Types.Projection.In => new TypeNode.Projection("in", argument),
                        KType.Types.Argument.Types.Projection.Out => new TypeNode.Projection("out", argument),
                        _ => argument,
                    };
                    else return null;
                }
                var scope = scopes.GetValueOrDefault(type.ClassName);
                if (native.TryGetValue(type.ClassName, out var selected))
                {
                    if (selected.Name != null && path == null)
                    {
                        var split = name.LastIndexOf('.');
                        path = new(split < 0 ? "" : name[..split], [], name[(split + 1)..]);
                    }
                    node = new TypeNode.Fqn(selected.Name ?? name, args.Length == 0 ? null : args)
                        { Assembly = selected.Assembly, Classifier = path };
                }
                else if (name == "kotlin.Array" && args.Length == 1 && scope is null or MetadataAttributes.StdlibClassifierAssembly)
                    node = new TypeNode.Array(args[0]);
                else if (args.Length != 0 && name == "kotlin.Function" + (args.Length - 1))
                    node = args.Length > 1 && type.TypeAnnotation.Any(a => Qualified(a.Id).Name == "kotlin.ExtensionFunctionType")
                        ? new TypeNode.Fn(false, args[^1], args[1..^1], args[0])
                        : new TypeNode.Fn(false, args[^1], args[..^1]);
                else
                {
                    var ordinary = new TypeNode.Fqn(name, args.Length == 0 ? null : args) { Classifier = path };
                    // BirEmitter.sourceClassifierType leaves only the compiler's
                    // scalar vocabulary unqualified here, not arbitrary stdlib types.
                    node = scope == fragment.DeclaringAssembly ? ordinary with { ProducerRelative = true } :
                        scope == null || scope == MetadataAttributes.StdlibClassifierAssembly && name is
                            ("kotlin.Unit" or "kotlin.Nothing" or "kotlin.Any" or "kotlin.String" or
                             "kotlin.Boolean" or "kotlin.Char" or "kotlin.Byte" or "kotlin.Short" or
                             "kotlin.Int" or "kotlin.Long" or "kotlin.Float" or "kotlin.Double" or
                             "kotlin.UByte" or "kotlin.UShort" or "kotlin.UInt" or "kotlin.ULong")
                        ? ordinary : ordinary with { KotlinAssembly = scope };
                }
            }
            if (node == null) return null;
            return type.Nullable || value == null && table!.FirstNullable >= 0 && id >= table.FirstNullable
                ? new TypeNode.Nullable(node) : node;
        }

        return Type;
    }

    private static TypeNode[]? Bounds(TypeParameter p, Func<KType?, int, TypeNode?> read)
    {
        var types = p.UpperBound.Select(b => read(b, 0)).Concat(p.UpperBoundId.Select(id => read(null, id))).ToArray();
        return types.Any(t => t == null) ? null : types.Select(t => t!).ToArray();
    }

    private FirMethodTypes Method(TypeTable? table, IList<TypeParameter> owner, IList<TypeParameter> method,
        KType? receiver, int receiverId, IEnumerable<ValueParameter> values, KType? resultType, int resultId,
        bool setter = false, bool suspend = false)
    {
        var Type = Types(table, owner, method);
        var parameters = new List<TypeNode?>();
        if (receiverId >= 0 || receiver != null) parameters.Add(Type(receiver, receiverId));
        foreach (var parameter in values)
        {
            var type = Type(parameter.Type, parameter.TypeId);
            // FIR exposes a vararg as Array<out E>. The invocation slot is
            // the array of the declared element; ordinary projections remain.
            if (type is TypeNode.Array { Elem: TypeNode.Projection { Variance: "out" } } &&
                (parameter.VarargElementType != null || parameter.HasVarargElementTypeId))
                type = Type(parameter.VarargElementType, parameter.VarargElementTypeId) is { } element
                    ? new TypeNode.Array(element) : null;
            parameters.Add(type);
        }
        // A constructor has no logical result slot or method binders.
        if (resultType == null && resultId < 0)
            return new(null, null, parameters.All(p => p != null) ? parameters.Select(p => p!).ToArray() : null);
        var result = Type(resultType, resultId);
        if (setter)
        {
            parameters.Add(result);
            result = new TypeNode.Fqn("kotlin.Unit");
        }
        var signature = result != null && parameters.All(p => p != null)
            ? new DeclarationIdentitySignature(parameters.ToArray()!, result) : null;
        var bounds = new Dictionary<int, TypeNode[]>();
        for (int i = 0; i < method.Count; ++i)
        {
            if (Bounds(method[i], Type) is not { } types) return new(signature, null, SuspendResult: suspend ? result : null);
            bounds.Add(i, types);
        }
        return new(signature, bounds, SuspendResult: suspend ? result : null);
    }
}
