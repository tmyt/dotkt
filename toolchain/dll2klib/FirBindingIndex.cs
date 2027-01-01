#nullable enable
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Immutable;
using KType = DotKt.Klib.Metadata.Type;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using DotKt.Bir;
using DotKt.Klib.Metadata;
using MessagePack;

internal sealed partial class MetadataAttributes
{
    private sealed record DeclarationIndex(Dictionary<int, DeclarationIdentityMetadata> Methods,
        Dictionary<TypeDefinitionHandle, (TypeMetadata Facts, SourceClassifier Classifier)> Owners,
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

    // In an ordinary DotKt module the native declarations are explicit FIR
    // selections. All other physical rows belong to this compiler, which
    // does NOT by itself make them Kotlin source declarations.
    public bool OwnsKotlinAbi(TypeDefinitionHandle owner) => IsDotKtAssembly && (IsStandardLibrary
        ? TypeFacts(owner) is { HasKotlinOwnerContract: true } or { Role: KotlinTypeRole.Implementation }
        : !Module.NativeTypes.Contains(MetadataTokens.GetToken(owner)));

    internal SourceClassifier? FirClassifier(TypeDefinitionHandle owner) =>
        IsDotKtAssembly ? Declarations.Owners.GetValueOrDefault(owner).Classifier : null;

    internal TypeDefinitionHandle StaticOwner(TypeDefinitionHandle physical) =>
        IsDotKtAssembly && PhysicalTypeFacts(physical)?.Statics is { } statics
            ? (TypeDefinitionHandle)MetadataTokens.EntityHandle(statics.OwnerToken) : default;

    internal TypeMetadata? TypeFacts(TypeDefinitionHandle owner)
    {
        if (owner.IsNil || !IsDotKtAssembly) return null;
        var owners = Declarations.Owners;
        if (owners.TryGetValue(owner, out var source)) return source.Facts;
        var facts = PhysicalTypeFacts(owner);
        if (facts?.Statics is not { Owner: null } statics) return facts;
        var target = (TypeDefinitionHandle)MetadataTokens.EntityHandle(statics.OwnerToken);
        return facts with { Statics = statics with { Owner = NativeAnnotationValues.QualifiedClassifierName(owners[target].Classifier) } };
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

    internal string? SourceCallableVisibility(EntityHandle handle) =>
        Member(handle)?.Visibility ??
        (handle.Kind == HandleKind.MethodDefinition ? FirTypes((MethodDefinitionHandle)handle)?.Visibility :
            handle.Kind == HandleKind.FieldDefinition && IsDotKtAssembly
                ? Module.Fields.GetValueOrDefault(MetadataTokens.GetToken(handle))?.Visibility : null);

    // Origin can refer to the joined FIR name, not just the physical delta.
    internal string? KotlinSourceMethodName(MethodDefinitionHandle method) =>
        Member(method)?.Origin?.ResolveName(_md.GetString(_md.GetMethodDefinition(method).Name), DeclarationIdentity(method));

    internal DeclarationIdentityMetadata? DeclarationIdentity(EntityHandle owner) =>
        !owner.IsNil && owner.Kind == HandleKind.MethodDefinition
            ? ReadIdentityTable().GetValueOrDefault(MetadataTokens.GetToken(owner)) : null;

    internal IReadOnlyDictionary<int, DeclarationIdentityMetadata> ReadIdentityTable() => Declarations.Methods;

    // Slot validation can precede the declaration join. Decode the envelope
    // and its original operands once, before dll2klib edits the fragments.
    internal sealed record FirModule(Header? Header, IReadOnlyList<Fragment> Parts, byte[] Entries, string? Dialect)
    {
        internal readonly FirCallableTypes.Link[] Links = Parts.SelectMany(part =>
            new FirCallableTypes(part.Message).Links()).ToArray();

        internal readonly Dictionary<int, FirCallableTypes.Field> Fields = Parts.SelectMany(part =>
            new FirCallableTypes(part.Message).FieldLinks()).ToDictionary(link => link.Operand, link => link.Source);

        internal readonly HashSet<int> NativeTypes = Parts.SelectMany(part =>
            part.Message.Class.SelectMany(c => c.CompilerPluginData)
                .Where(d => part.Message.Strings.String[d.PluginId] == "dotkt.nativeType")
                .Select(d => BinaryPrimitives.ReadInt32LittleEndian(d.Data.Span))).ToHashSet();

        // Read the class operands only once, during IndexDeclarations, before
        // the linked fragments are handed to the KLIB projector.
        internal IEnumerable<(int Token, FirOwner Owner)> TypeLinks => Parts.SelectMany(part =>
            new FirCallableTypes(part.Message).TypeLinks());
    }

    // Catalogs share the reader but each projector may edit its own decoded
    // fragments. Retain only the wire bytes for the lifetime of that reader.
    private static readonly ConditionalWeakTable<MetadataReader, byte[]> Resources = new();

    internal static MetadataReader ReadImage(PEReader pe, MetadataReader? snapshot = null)
    {
        var md = snapshot ?? pe.GetMetadataReader();
        if (md.ManifestResources.Count == 0 || !md.IsAssembly) return md;
        foreach (var handle in md.ManifestResources)
        {
            var row = md.GetManifestResource(handle);
            if (!md.StringComparer.Equals(row.Name, CompilerResources.KotlinMetadata)) continue;
            var attributes = new MetadataAttributes(md);
            if (!attributes.IsDotKtAssembly || attributes.IsStandardLibrary) break;
            if (!row.Implementation.IsNil || row.Attributes != ManifestResourceAttributes.Private)
                throw new InvalidDataException("Expected private embedded DotKt metadata");
            var directory = pe.PEHeaders.CorHeader!.ResourcesDirectory;
            var offset = checked((int)row.Offset);
            var blob = pe.GetSectionData(directory.RelativeVirtualAddress).GetReader(offset, directory.Size - offset);
            var bytes = blob.ReadBytes(blob.ReadInt32());
            Resources.Add(md, bytes);
            break;
        }
        return md;
    }

    private FirModule? _module;
    private FirModule Module => LazyInitializer.EnsureInitialized(ref _module, () =>
        Resources.TryGetValue(_md, out var bytes) ? DecodeDeclarations(bytes) : new FirModule(null, [], [], null));

    private DeclarationIndex Declarations =>
        LazyInitializer.EnsureInitialized(ref _declarations, () => IndexDeclarations(Module));

    internal (Header Header, IReadOnlyList<Fragment> Parts, string? Dialect) ReadDeclarations()
    {
        var module = Module;
        // dll2klib consumes the links while projecting the KLIB. Index the
        // original rows first; bir2cir needs only this index, not the graph.
        LazyInitializer.EnsureInitialized(ref _declarations, () => IndexDeclarations(module));
        return (module.Header!, module.Parts, module.Dialect);
    }

    internal const string DefaultV1FirDialect = "2.5.0";

    // The Kotlin protobuf Header does not carry a version. Admit the
    // producer dialect before reading that header or any fragment.
    internal static (string Dialect, int Fragments) ReadFirModulePrefix(ref MessagePackReader reader)
    {
        var count = reader.ReadArrayHeader();
        if (count < 2) throw new InvalidDataException("Incomplete DotKt FIR module");
        var dialect = reader.ReadString();
        // V1 admits the canonical dialects emitted for the stable language
        // versions supported by its compiler (2.2–2.5), not preview formats.
        if (dialect is null || dialect.AsSpan() is not ['2', '.', >= '2' and <= '5', '.', '0'])
            throw new InvalidDataException($"Unsupported DotKt FIR metadata dialect '{dialect}'");
        return (dialect, count - 2);
    }

    // Parse the upstream graph in place. Protobuf retains unrecognized fields, and no
    // existing row in the declaration's string, type or qualified-name tables moves.
    internal static FirModule DecodeDeclarations(byte[] resource)
    {
        ReadOnlyMemory<byte> content = resource[0] switch {
            0 => resource.AsMemory(1),
            1 => BirCarrier.Inflate(resource[1..]),
            _ => throw new InvalidDataException("Unknown DotKt metadata resource encoding"),
        };
        var reader = new MessagePackReader(content);
        reader.ReadArrayHeader();
        var (dialect, count) = ReadFirModulePrefix(ref reader);
        var header = Header.Parser.ParseFrom(reader.ReadBytes()!.Value.ToArray());
        var parts = new List<Fragment>(count);
        for (var i = 0; i < count; i++)
        {
            var fragment = PackageFragment.Parser.ParseFrom(reader.ReadBytes()!.Value.ToArray());
            KlibStringTables.RestoreIndexedTable(fragment.Strings);
            parts.Add(new Fragment(fragment.FqName, fragment));
        }
        return new(header, parts, reader.ReadBytes()!.Value.ToArray(), dialect);
    }

    private Dictionary<int, FirMethodTypes>? _firTypes;
    private Dictionary<int, FirMethodTypes> LinkedMethods =>
        LazyInitializer.EnsureInitialized(ref _firTypes, IndexMethodTypes);

    private Dictionary<int, FirMethodTypes> IndexMethodTypes()
    {
        var rows = new Dictionary<int, FirMethodTypes>();
        foreach (var link in Module.Links)
        {
            var method = (MethodDefinitionHandle)MetadataTokens.EntityHandle(link.Operand);
            if (!EventAdders.TryGetValue(method, out var accessors))
            {
                rows.Add(link.Operand, link.Types);
                continue;
            }
            var subscription = link.Types.EventAccessor(handler: true);
            rows.Add(link.Operand, subscription);
            if (!accessors.Remover.IsNil) rows.Add(MetadataTokens.GetToken(accessors.Remover), subscription);
            if (!accessors.Raiser.IsNil) rows.Add(MetadataTokens.GetToken(accessors.Raiser), link.Types.EventAccessor(handler: false));
        }
        return rows;
    }

    private FirMethodTypes? FirTypes(MethodDefinitionHandle method) =>
        LinkedMethods.GetValueOrDefault(MetadataTokens.GetToken(method));

    private DeclarationIndex IndexDeclarations(FirModule module)
    {
        DeclarationIdentityMetadata FromRow(int token, DeclarationIdentityMetadata? delta = null)
        {
            var handle = (MethodDefinitionHandle)MetadataTokens.EntityHandle(token);
            delta ??= new(MethodReference(handle));
            return delta.DistinctName == null && NativePropertyAccessor(handle) is { } property
                ? delta with { DistinctName = property.Name } : delta;
        }

        var roles = new Dictionary<MethodDefinitionHandle, (bool, int)>();
        var owners = new Dictionary<TypeDefinitionHandle, (TypeMetadata, SourceClassifier)>();
        foreach (var (token, source) in module.TypeLinks)
        {
            var owner = (TypeDefinitionHandle)MetadataTokens.EntityHandle(token);
            var physical = PhysicalTypeFacts(owner) ?? new TypeMetadata();
            owners.Add(owner, (source.Restore(physical), source.Classifier));
        }
        var links = module.Links;
        var members = ReadMemberTable();
        var rows = new Dictionary<int, DeclarationIdentityMetadata>();
        if (IsStandardLibrary)
            foreach (var method in _md.MethodDefinitions)
                if (Has(method, CompilerCarrierCatalog.StdlibCallable))
                {
                    var token = MetadataTokens.GetToken(method);
                    rows.Add(token, FromRow(token, members.GetValueOrDefault(token)?.Callable));
                }
        // FIR does not describe every callable entry (e.g. a retained
        // override or a lowered dispatch entry). Only the producer knows
        // which of the remaining MethodDefs have Kotlin call semantics.
        for (int i = 0; i < module.Entries.Length; i += sizeof(int))
        {
            var token = BinaryPrimitives.ReadInt32LittleEndian(module.Entries.AsSpan(i));
            rows.Add(token, FromRow(token, members.GetValueOrDefault(token)?.Callable));
        }
        foreach (var (token, parameters, primary, receiver, contexts, types) in links)
        {
            var name = types.Name;
            var method = (MethodDefinitionHandle)MetadataTokens.EntityHandle(token);
            var physical = _md.GetMethodDefinition(method);
            // A field-like event uses its add method to select the Event row.
            // It is not the Kotlin property's getter.
            if (EventAdders.ContainsKey(method)) continue;
            if (receiver || contexts != 0)
            {
                var member = Member(method);
                if (((member?.Flags ?? MemberFlags.None) & MemberFlags.PhysicalParameterRoles) == 0)
                    roles[method] = (receiver, contexts);
            }
            var delta = members.GetValueOrDefault(token)?.Callable ?? new DeclarationIdentityMetadata(MethodReference(method));
            var reified = parameters?.Select((p, i) => p.Reified ? i : -1).Where(i => i >= 0).ToArray();
            rows[token] = delta with {
                DistinctName = name != null && !_md.StringComparer.Equals(physical.Name, name) ? name : null,
                ConstructorPrimary = primary,
                Reified = reified is { Length: > 0 } ? reified : null,
            };
        }
        return new(rows, owners, roles);
    }
}

// One class row linked directly to its TypeDef, independent of any methods.
internal sealed class FirOwner(Class declaration, int arity,
    ImmutableSortedDictionary<int, ImmutableArray<TypeNode>>? bounds = null, CompanionTypeMetadata? companion = null,
    RichEnumMetadata? richEnum = null)
{
    internal SourceClassifier Classifier { get; init; } = null!;
    internal string? UnderlyingProperty { get; init; }
    internal ImmutableArray<TypeNode?> Supertypes { get; init; } = [];
    internal IReadOnlyList<TypeNode>? DeclaredBounds(int index) =>
        bounds != null && bounds.TryGetValue(index, out var row) ? row : null;
    internal string Name => NativeAnnotationValues.QualifiedClassifierName(Classifier);
    // The visibility bits belong to the linked FIR class, even when its
    // TypeDef is widened for a published API or CLR nesting.
    private readonly string? visibility = FirCallableTypes.Visibility(declaration.Flags);
    // A value object has both flags.
    private readonly KotlinTypeFlags flags =
        (((declaration.Flags >> 6) & 7) is 5 or 6 ? KotlinTypeFlags.Object : KotlinTypeFlags.None) |
        ((declaration.Flags & (1 << 13)) != 0 ? KotlinTypeFlags.Value : KotlinTypeFlags.None);
    private readonly int? innerCaptured = (declaration.Flags & (1 << 9)) != 0 ? arity - declaration.TypeParameter.Count : null;

    private readonly ImmutableSortedDictionary<int, string> variance = declaration.TypeParameter
        .Select((p, i) => (p.Variance, Index: arity - declaration.TypeParameter.Count + i))
        .Where(p => p.Variance != TypeParameter.Types.Variance.Inv)
        .ToImmutableSortedDictionary(p => p.Index, p => p.Variance == TypeParameter.Types.Variance.Out ? "out" : "in");

    // Intern type *values* inside one selected declaration and binder frame.
    // The base and interface edges (including order and multiplicity) were
    // already selected by lowering. An index never identifies a CLR row.
    private static readonly IEqualityComparer<TypeNode> ExactData =
        EqualityComparer<TypeNode>.Create(TypeNodeDataEquality.Equal, t => t.GetHashCode());

    private TypeHierarchyMetadata ShareParents(TypeHierarchyMetadata hierarchy)
    {
        if (Supertypes.IsEmpty || hierarchy.Base == null && hierarchy.Interfaces.IsDefaultOrEmpty) return hierarchy;
        var pool = new Dictionary<TypeNode, int>(ExactData);
        for (int i = 0; i < Supertypes.Length; ++i)
            if (Supertypes[i] is { } type) pool.TryAdd(type, i);
        var links = ImmutableSortedDictionary.CreateBuilder<int, int>();
        bool Shared(TypeNode type, int position)
        {
            if (!pool.TryGetValue(type, out var index)) return false;
            links.Add(position, index);
            return true;
        }
        var parent = hierarchy.Base;
        if (parent != null && Shared(parent, 0)) parent = null;
        var interfaces = hierarchy.Interfaces;
        if (!interfaces.IsDefaultOrEmpty)
            interfaces = [.. interfaces.Where((type, index) => !Shared(type, index + 1))];
        return links.Count == 0 ? hierarchy : hierarchy with {
            Base = parent, Interfaces = interfaces, FirParents = links.ToImmutable()
        };
    }

    internal TypeMetadata Restore(TypeMetadata physical)
    {
        if (richEnum != null) physical = physical with { RichEnum = richEnum };
        if (physical.ValueStorage is { Property: null } storage)
            physical = physical with { ValueStorage = storage with { Property = UnderlyingProperty } };
        // The definition edge is independent of how its binders were lowered.
        var sharedFrame = !physical.HasFlag(KotlinTypeFlags.IndependentFrame);
        var hierarchy = physical.Hierarchy;
        if (hierarchy?.FirParents is { } links)
        {
            var parent = hierarchy.Base;
            var interfaces = hierarchy.Interfaces.IsDefault ? ImmutableArray.CreateBuilder<TypeNode>() : hierarchy.Interfaces.ToBuilder();
            foreach (var (position, index) in links)
                if (position == 0) parent = Supertypes[index]!;
                else interfaces.Insert(position - 1, Supertypes[index]!);
            hierarchy = hierarchy with { Base = parent, Interfaces = interfaces.ToImmutable(), FirParents = null };
        }
        if (sharedFrame && bounds != null)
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
        if (sharedFrame && !variance.IsEmpty)
            hierarchy = (hierarchy ?? new TypeHierarchyMetadata()) with {
                Variances = hierarchy?.Variances is { } delta ? variance.SetItems(delta) : variance
            };
        return physical with {
            Role = physical.Role == KotlinTypeRole.None ? KotlinTypeRole.Authored : physical.Role,
            Flags = physical.Flags | flags, InnerCaptured = physical.InnerCaptured ?? innerCaptured,
            Hierarchy = hierarchy, Companion = physical.Companion ?? companion,
            Visibility = physical.Visibility ?? (physical.Companion == null && companion == null ? visibility : null)
        };
    }

    internal TypeMetadata Delta(TypeMetadata source, int physicalArity, bool changedBinders = false)
    {
        if (richEnum != null) source = source with { RichEnum = null };
        var hierarchy = source.Hierarchy;
        var sharedFrame = !changedBinders && (hierarchy?.NullableFrame?.SourceArity ?? physicalArity) == arity;
        if (sharedFrame && hierarchy != null) hierarchy = ShareParents(hierarchy);
        if (sharedFrame && hierarchy?.Variances is { } actual)
        {
            var remaining = actual.RemoveRange(variance.Where(p => actual.GetValueOrDefault(p.Key) == p.Value).Select(p => p.Key));
            hierarchy = hierarchy with { Variances = remaining.IsEmpty ? null : remaining };
            if (hierarchy.PartCount == 0) hierarchy = null;
        }
        return source with {
            Role = source.Role == KotlinTypeRole.Authored ? KotlinTypeRole.None : source.Role,
            Flags = (source.Flags & ~flags) | (sharedFrame ? KotlinTypeFlags.None : KotlinTypeFlags.IndependentFrame),
            InnerCaptured = source.InnerCaptured == innerCaptured ? null : source.InnerCaptured,
            Hierarchy = hierarchy, Companion = source.Companion == companion ? null : source.Companion,
            Visibility = source.Visibility == visibility ? null : source.Visibility };
    }
}

// Both ends project the exact same fragment. Only the writer compares this
// projection with the post-lowering shape; the reader never searches by name.
internal sealed class FirCallableTypes(PackageFragment fragment)
{
    internal static string? Visibility(int flags) => (flags & 0xE) switch {
        0 => "internal", 2 => "private", 4 => "protected", 6 => "public", _ => null
    };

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

    internal sealed record Link(int Operand, IList<TypeParameter>? TypeParameters,
        bool? Primary, bool Receiver, int Contexts, FirMethodTypes Types);
    internal sealed record Field(TypeNode? Type, string? Visibility, int ContextCount = 0);

    internal IEnumerable<(int Operand, FirOwner Owner)> TypeLinks()
    {
        foreach (var owner in fragment.Class)
        {
            var link = owner.CompilerPluginData.FirstOrDefault(d => fragment.Strings.String[d.PluginId] == "dotkt.type");
            if (link == null) continue;
            var token = BinaryPrimitives.ReadInt32LittleEndian(link.Data.Span);
            if (token == 0) continue;
            var frame = Frame(owner);
            // Enclosing parameters have their own type tables. Only this
            // class's declared bounds belong to its table and its suffix.
            var read = Types(owner.TypeTable, frame, []);
            var bounds = ImmutableSortedDictionary.CreateBuilder<int, ImmutableArray<TypeNode>>();
            for (var i = frame.Count - owner.TypeParameter.Count; i < frame.Count; i++)
                if (Bounds(frame[i], read) is { } row) bounds.Add(i, [.. row]);
            CompanionTypeMetadata? companion = null;
            if (((owner.Flags >> 6) & 7) == 6 && Visibility(owner.Flags) is { } visibility)
            {
                var qualified = fragment.QualifiedNames.QualifiedName[owner.FqName];
                companion = new(Qualified(fragment, qualified.ParentQualifiedName).Name,
                    fragment.Strings.String[qualified.ShortName], visibility);
            }
            var rich = owner.CompilerPluginData.SingleOrDefault(d => fragment.Strings.String[d.PluginId] == "dotkt.richEnum");
            var path = Qualified(fragment, owner.FqName, includeTopLevel: true).Path!;
            yield return (token, new FirOwner(owner, frame.Count, bounds.Count == 0 ? null : bounds.ToImmutable(),
                companion, rich == null ? null : new(
                    [.. owner.EnumEntry.Select(entry => fragment.Strings.String[entry.Name])], rich.Data.ToByteArray())) {
                Classifier = new(path.PackageName, path.OwnerPath, path.Name),
                Supertypes = [.. owner.Supertype.Select(t => read(t, 0)), .. owner.SupertypeId.Select(id => read(null, id))],
                UnderlyingProperty = owner.HasInlineClassUnderlyingPropertyName
                    ? fragment.Strings.String[owner.InlineClassUnderlyingPropertyName] : null
            });
        }
    }

    internal IEnumerable<(int Operand, Field Source)> FieldLinks()
    {
        foreach (var source in Fields(fragment.Package.Property, null)) yield return source;
        foreach (var owner in fragment.Class)
            foreach (var source in Fields(owner.Property, owner)) yield return source;

        IEnumerable<(int, Field)> Fields(IEnumerable<Property> properties, Class? owner)
        {
            foreach (var property in properties)
            foreach (var data in property.CompilerPluginData)
            {
                if (fragment.Strings.String[data.PluginId] != "dotkt.field") continue;
                var token = BinaryPrimitives.ReadInt32LittleEndian(data.Data.Span);
                if (token == 0) continue;
                var table = owner == null ? fragment.Package.TypeTable : owner.TypeTable;
                var read = Types(table, Frame(owner), property.TypeParameter);
                var type = property.ReturnType ?? table.Type[property.ReturnTypeId];
                yield return (token, new(read(property.ReturnType, property.ReturnTypeId), Visibility(property.Flags), ContextCount(type)));
            }
        }
    }

    internal IEnumerable<Link> Links()
    {
        foreach (var link in Members(fragment.Package.Function, fragment.Package.Property, null)) yield return link;
        foreach (var owner in fragment.Class)
        {
            var frame = Frame(owner);
            foreach (var link in Members(owner.Function, owner.Property, owner)) yield return link;
            foreach (var ctor in owner.Constructor)
                foreach (var (operand, _) in Operands(ctor.CompilerPluginData))
                    yield return new(operand, null, (ctor.Flags & (1 << 4)) == 0, false, 0,
                        Method(ctor.Flags, owner.TypeTable, frame, [], null, -1, ctor.ValueParameter, null, -1));
        }
    }

    private IEnumerable<Link> Members(IEnumerable<Function> functions, IEnumerable<Property> properties, Class? owner)
    {
        var strings = fragment.Strings.String;
        var table = owner == null ? fragment.Package.TypeTable : owner.TypeTable;
        var frame = Frame(owner);
        foreach (var fn in functions)
            foreach (var (operand, _) in Operands(fn.CompilerPluginData))
                yield return new(operand, fn.TypeParameter, null,
                    fn.HasReceiverTypeId || fn.ReceiverType != null, fn.ContextParameter.Count,
                    Method(fn.Flags, fn.TypeTable ?? table, frame, fn.TypeParameter,
                        fn.ReceiverType, fn.HasReceiverTypeId ? fn.ReceiverTypeId : -1,
                        fn.ContextParameter.Concat(fn.ValueParameter), fn.ReturnType, fn.ReturnTypeId,
                        name: strings[fn.Name], suspend: (fn.Flags & (1 << 13)) != 0,
                        companion: fn.CompanionExtensionReceiverType,
                        companionId: fn.HasCompanionExtensionReceiverTypeId ? fn.CompanionExtensionReceiverTypeId : -1));
        foreach (var property in properties)
            foreach (var (operand, setter) in Operands(property.CompilerPluginData))
                yield return new(operand, property.TypeParameter, null,
                    property.HasReceiverTypeId || property.ReceiverType != null, property.ContextParameter.Count,
                    Method(setter && property.HasSetterFlags ? property.SetterFlags :
                            !setter && property.HasGetterFlags ? property.GetterFlags : property.Flags,
                        table, frame, property.TypeParameter,
                        property.ReceiverType, property.HasReceiverTypeId ? property.ReceiverTypeId : -1,
                        property.ContextParameter, property.ReturnType, property.ReturnTypeId, strings[property.Name],
                        accessor: setter ? "set" : "get",
                        companion: property.CompanionExtensionReceiverType,
                        companionId: property.HasCompanionExtensionReceiverTypeId ? property.CompanionExtensionReceiverTypeId : -1));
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
    internal static (string Name, TypeNode.SourceClassifier? Path) Qualified(PackageFragment fragment, int index,
        bool includeTopLevel = false)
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
        if (classes < 2 && !includeTopLevel) return (name, null);
        var path = parts.ToArray();
        var boundary = path.Length - classes;
        return (name, new(string.Join(".", path, 0, boundary), path[boundary..^1], path[^1]));
    }

    private bool IsBuiltin(int index) => scopes.GetValueOrDefault(index) is null or MetadataAttributes.StdlibClassifierAssembly &&
        !native.ContainsKey(index);

    private int ContextCount(KType type)
    {
        foreach (var annotation in type.TypeAnnotation)
            if (IsBuiltin(annotation.Id) && Qualified(fragment, annotation.Id).Name == "kotlin.ContextFunctionTypeParams")
                return (int)annotation.Argument.Single().Value.IntValue;
        return 0;
    }

    private Func<KType?, int, TypeNode?> Types(TypeTable? table, IList<TypeParameter> owner, IList<TypeParameter> method)
    {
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
                var external = native.TryGetValue(type.ClassName, out var selected);
                var (name, path) = Qualified(fragment, type.ClassName, includeTopLevel: selected.Name != null);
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
                if (external)
                {
                    node = new TypeNode.Fqn(selected.Name ?? name, args.Length == 0 ? null : args)
                        { Assembly = selected.Assembly, Classifier = path };
                }
                else if (IsBuiltin(type.ClassName) && name == "kotlin.Array" && args.Length == 1)
                    node = new TypeNode.Array(args[0]);
                else if (IsBuiltin(type.ClassName) && name == "kotlin.clr.ClrRef" && args.Length == 1)
                    node = new TypeNode.ByRef(args[0]);
                else if (IsBuiltin(type.ClassName) && args.Length != 0 && name == "kotlin.Function" + (args.Length - 1))
                {
                    // Kotlin's SUSPEND_TYPE flag owns this encoding. A plain
                    // function accepting a Continuation is still a plain function.
                    bool suspend = (type.Flags & 1) != 0;
                    if (suspend)
                    {
                        if (args.Length < 2 || args[^2] is not TypeNode.Fqn { Args: [var result] }) return null;
                        args[^2] = result;
                        args = args[..^1];
                    }
                    node = args.Length > 1 && type.TypeAnnotation.Any(a => IsBuiltin(a.Id) &&
                        Qualified(fragment, a.Id).Name == "kotlin.ExtensionFunctionType")
                        ? new TypeNode.Fn(suspend, args[^1], args[1..^1], args[0])
                        : new TypeNode.Fn(suspend, args[^1], args[..^1]);
                }
                else
                {
                    var ordinary = new TypeNode.Fqn(name, args.Length == 0 ? null : args) { Classifier = path };
                    // Match kotc's intrinsic vocabulary only for the actual stdlib.
                    // An authored classifier with the same ClassId keeps its scope.
                    node = scope == fragment.DeclaringAssembly ? ordinary with { ProducerRelative = true } :
                        scope == null || scope == MetadataAttributes.StdlibClassifierAssembly && name is
                            ("kotlin.Unit" or "kotlin.Nothing" or "kotlin.Any" or "kotlin.String" or
                             "kotlin.Boolean" or "kotlin.Char" or "kotlin.Byte" or "kotlin.Short" or
                             "kotlin.Int" or "kotlin.Long" or "kotlin.Float" or "kotlin.Double" or
                             "kotlin.UByte" or "kotlin.UShort" or "kotlin.UInt" or "kotlin.ULong" or
                             "kotlin.BooleanArray" or "kotlin.CharArray" or "kotlin.ByteArray" or "kotlin.ShortArray" or
                             "kotlin.IntArray" or "kotlin.LongArray" or "kotlin.FloatArray" or "kotlin.DoubleArray" or
                             "kotlin.UByteArray" or "kotlin.UShortArray" or "kotlin.UIntArray" or "kotlin.ULongArray" or
                             "kotlin.clr.Span")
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

    private FirMethodTypes Method(int flags, TypeTable? table, IList<TypeParameter> owner, IList<TypeParameter> method,
        KType? receiver, int receiverId, IEnumerable<ValueParameter> values, KType? resultType, int resultId,
        string? name = null, string? accessor = null, bool suspend = false,
        KType? companion = null, int companionId = -1)
    {
        var read = Types(table, owner, method);
        Dictionary<int, int>? contexts = null;
        TypeNode? Slot(KType? value, int id, int sequence)
        {
            var count = ContextCount(value ?? table!.Type[id]);
            if (count != 0) (contexts ??= new())[sequence] = count;
            return read(value, id);
        }
        var parameters = new List<TypeNode?>();
        // KLIB 2.5 distinguishes the static extension target from an invocation receiver.
        var companionType = companionId >= 0 || companion != null ? read(companion, companionId) : null;
        if (receiverId >= 0 || receiver != null) parameters.Add(Slot(receiver, receiverId, 1));
        foreach (var parameter in values)
        {
            var type = Slot(parameter.Type, parameter.TypeId, parameters.Count + 1);
            // FIR exposes a vararg as Array<out E>. The invocation slot is
            // the array of the declared element; ordinary projections remain.
            if (type is TypeNode.Array { Elem: TypeNode.Projection { Variance: "out" } } &&
                (parameter.VarargElementType != null || parameter.HasVarargElementTypeId))
                type = read(parameter.VarargElementType, parameter.VarargElementTypeId) is { } element
                    ? new TypeNode.Array(element) : null;
            parameters.Add(type);
        }
        // A constructor has no logical result slot or method binders.
        if (resultType == null && resultId < 0)
            return new(null, null, parameters.All(p => p != null) ? parameters.Select(p => p!).ToArray() : null,
                Visibility: Visibility(flags), FunctionContexts: contexts);
        var result = Slot(resultType, resultId, accessor == "set" ? parameters.Count + 1 : 0);
        if (accessor == "set")
        {
            parameters.Add(result);
            result = new TypeNode.Fqn("kotlin.Unit");
        }
        var signature = result != null && parameters.All(p => p != null)
            ? new DeclarationIdentitySignature(parameters.ToArray()!, result) : null;
        var bounds = new Dictionary<int, TypeNode[]>();
        for (int i = 0; i < method.Count; ++i)
            if (Bounds(method[i], read) is { } types) bounds.Add(i, types);
        return new(signature, bounds, SuspendResult: suspend ? result : null, Visibility: Visibility(flags),
            Name: name, AccessorKind: accessor, CompanionReceiver: companionType as TypeNode.Fqn, Modality: (flags >> 4) & 3,
            FunctionContexts: contexts);
    }
}
