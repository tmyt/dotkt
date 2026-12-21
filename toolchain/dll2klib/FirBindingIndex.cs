#nullable enable
using System.Buffers;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Bir;
using DotKt.Klib.Metadata;
using MessagePack;

internal sealed partial class MetadataAttributes
{
    private IReadOnlyDictionary<int, DeclarationIdentityMetadata>? _identities;

    private Dictionary<MethodDefinitionHandle, EventAccessors>? _eventAdders;
    internal IReadOnlyDictionary<MethodDefinitionHandle, EventAccessors> EventAdders =>
        _eventAdders ??= _md.EventDefinitions.Select(handle => _md.GetEventDefinition(handle).GetAccessors())
            .Where(row => !row.Adder.IsNil).ToDictionary(row => row.Adder);

    internal DeclarationIdentityMetadata? DeclarationIdentity(EntityHandle owner) =>
        !owner.IsNil && owner.Kind == HandleKind.MethodDefinition
            ? ReadIdentityTable().GetValueOrDefault(MetadataTokens.GetToken(owner)) : null;

    internal IReadOnlyDictionary<int, DeclarationIdentityMetadata> ReadIdentityTable() =>
        LazyInitializer.EnsureInitialized(ref _identities, () => IndexDeclarations(
            !IsStandardLibrary && DefinesTrustedCarrier(CompilerCarrierCatalog.KotlinMetadata)
                ? ParseDeclarations() : (null, [], [])));

    internal (Header Header, IReadOnlyList<Fragment> Parts) ReadDeclarations()
    {
        var module = ParseDeclarations();
        // dll2klib consumes the links while projecting the KLIB. Index the
        // original rows first; bir2cir needs only this index, not the graph.
        LazyInitializer.EnsureInitialized(ref _identities, () => IndexDeclarations(module));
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

    private Dictionary<int, DeclarationIdentityMetadata> IndexDeclarations(
        (Header? Header, IReadOnlyList<Fragment> Parts, byte[] Entries) module)
    {
        DeclarationIdentityMetadata FromRow(int token, DeclarationIdentityMetadata? delta = null)
        {
            var handle = (MethodDefinitionHandle)MetadataTokens.EntityHandle(token);
            delta ??= new(MethodReference(handle));
            return module.Header != null && delta.DistinctName == null && NativePropertyAccessor(handle) is { } property
                ? delta with { DistinctName = property.Name } : delta;
        }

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
                bool? primary = null)
            {
                foreach (var link in data)
                {
                    if (strings[link.PluginId] is not ("dotkt.binding" or "dotkt.setter")) continue;
                    var token = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(link.Data.Span);
                    if (token == 0) continue;
                    var method = (MethodDefinitionHandle)MetadataTokens.EntityHandle(token);
                    // A field-like event uses its add method to select the Event row.
                    // It is not the Kotlin property's getter.
                    if (EventAdders.ContainsKey(method)) continue;
                    var physical = _md.GetMethodDefinition(method);
                    var delta = rows.GetValueOrDefault(token) ?? new DeclarationIdentityMetadata(MethodReference(method));
                    var reified = parameters?.Select((p, i) => p.Reified ? i : -1).Where(i => i >= 0).ToArray();
                    rows[token] = delta with {
                        DistinctName = name != null && !_md.StringComparer.Equals(physical.Name, name) ? name : null,
                        ConstructorPrimary = primary ?? delta.ConstructorPrimary,
                        Reified = reified is { Length: > 0 } ? reified : delta.Reified,
                    };
                }
            }

            void Members(IEnumerable<Function> functions, IEnumerable<Property> properties)
            {
                foreach (var fn in functions) Add(fn.CompilerPluginData, strings[fn.Name], fn.TypeParameter);
                foreach (var property in properties) Add(property.CompilerPluginData, strings[property.Name], property.TypeParameter);
            }

            Members(fragment.Package.Function, fragment.Package.Property);
            foreach (var type in fragment.Class)
            {
                Members(type.Function, type.Property);
                foreach (var ctor in type.Constructor)
                    Add(ctor.CompilerPluginData, null, null, primary: (ctor.Flags & (1 << 4)) == 0);
            }
        }
        return rows;
    }
}
