#nullable enable
using System.Buffers;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Bir;
using DotKt.Klib.Metadata;
using MessagePack;

internal sealed partial class MetadataAttributes
{
    private sealed record DeclarationIndex(Dictionary<int, DeclarationIdentityMetadata> Methods,
        Dictionary<TypeDefinitionHandle, KotlinTypeRole> Owners);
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
        if ((facts == null || facts.Role == KotlinTypeRole.None) &&
            Declarations.Owners.TryGetValue(owner, out var role))
            return (facts ?? new TypeMetadata()) with { Role = role };
        return facts;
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

    private DeclarationIndex Declarations =>
        LazyInitializer.EnsureInitialized(ref _declarations, () => IndexDeclarations(
            !IsStandardLibrary && DefinesTrustedCarrier(CompilerCarrierCatalog.KotlinMetadata)
                ? ParseDeclarations() : (null, [], [])));

    internal (Header Header, IReadOnlyList<Fragment> Parts) ReadDeclarations()
    {
        var module = ParseDeclarations();
        // dll2klib consumes the links while projecting the KLIB. Index the
        // original rows first; bir2cir needs only this index, not the graph.
        LazyInitializer.EnsureInitialized(ref _declarations, () => IndexDeclarations(module));
        return (module.Header!, module.Parts);
    }

    // Parse the upstream graph in place. Protobuf retains unrecognized fields, and no
    // existing row in the declaration's string, type or qualified-name tables moves.
    private (Header? Header, IReadOnlyList<Fragment> Parts, byte[] Entries) ParseDeclarations()
    {
        var payload = CarrierPayloads(MetadataTokens.EntityHandle(0x20000001),
            CompilerCarrierCatalog.KotlinMetadata).Single();
        var reader = new MessagePackReader(BirCarrier.LogicalMessagePack(payload.Codec, payload.Content, BirCarrier.KlibV1));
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
        return (header, parts, reader.ReadBytes()!.Value.ToArray());
    }

    private DeclarationIndex IndexDeclarations(
        (Header? Header, IReadOnlyList<Fragment> Parts, byte[] Entries) module)
    {
        DeclarationIdentityMetadata FromRow(int token, DeclarationIdentityMetadata? delta = null)
        {
            var handle = (MethodDefinitionHandle)MetadataTokens.EntityHandle(token);
            delta ??= new(MethodReference(handle));
            return module.Header != null && delta.DistinctName == null && NativePropertyAccessor(handle) is { } property
                ? delta with { DistinctName = property.Name } : delta;
        }

        var owners = new Dictionary<TypeDefinitionHandle, KotlinTypeRole>();
        var rows = ReadMemberTable().Where(pair => pair.Value.Callable != null)
            .ToDictionary(pair => pair.Key, pair => FromRow(pair.Key, pair.Value.Callable));
        // FIR does not describe every callable entry (e.g. a retained
        // override or a lowered dispatch entry). Only the producer knows
        // which of the remaining MethodDefs have Kotlin call semantics.
        for (int i = 0; i < module.Entries.Length; i += sizeof(int))
        {
            var token = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(module.Entries.AsSpan(i));
            rows.Add(token, FromRow(token));
        }
        foreach (var (_, fragment) in module.Parts)
        {
            var strings = fragment.Strings.String;
            void Add(IEnumerable<CompilerPluginData> data, string? name, IEnumerable<TypeParameter>? parameters,
                bool? primary = null, bool topLevel = false)
            {
                foreach (var link in data)
                {
                    if (strings[link.PluginId] is not ("dotkt.binding" or "dotkt.setter")) continue;
                    var token = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(link.Data.Span);
                    if (token == 0) continue;
                    var method = (MethodDefinitionHandle)MetadataTokens.EntityHandle(token);
                    var physical = _md.GetMethodDefinition(method);
                    if (topLevel) owners[physical.GetDeclaringType()] = KotlinTypeRole.FileFacade;
                    else if ((physical.Attributes & MethodAttributes.Static) == 0)
                        owners.TryAdd(physical.GetDeclaringType(), KotlinTypeRole.Authored);
                    // A field-like event uses its add method to select the Event row.
                    // It is not the Kotlin property's getter.
                    if (EventAdders.ContainsKey(method)) continue;
                    var delta = rows.GetValueOrDefault(token) ?? new DeclarationIdentityMetadata(MethodReference(method));
                    var reified = parameters?.Select((p, i) => p.Reified ? i : -1).Where(i => i >= 0).ToArray();
                    rows[token] = delta with {
                        DistinctName = name != null && !_md.StringComparer.Equals(physical.Name, name) ? name : null,
                        ConstructorPrimary = primary ?? delta.ConstructorPrimary,
                        Reified = reified is { Length: > 0 } ? reified : delta.Reified,
                    };
                }
            }

            void Members(IEnumerable<Function> functions, IEnumerable<Property> properties, bool topLevel)
            {
                foreach (var fn in functions) Add(fn.CompilerPluginData, strings[fn.Name], fn.TypeParameter, topLevel: topLevel);
                foreach (var property in properties) Add(property.CompilerPluginData, strings[property.Name], property.TypeParameter, topLevel: topLevel);
            }

            Members(fragment.Package.Function, fragment.Package.Property, true);
            foreach (var type in fragment.Class)
            {
                Members(type.Function, type.Property, false);
                foreach (var ctor in type.Constructor)
                    Add(ctor.CompilerPluginData, null, null, primary: (ctor.Flags & (1 << 4)) == 0);
            }
        }
        return new(rows, owners);
    }
}
