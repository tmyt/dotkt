using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

internal sealed partial class StdlibLinkMap
{
    // The ordinal only distinguishes multiple runtime bodies of one selected
    // source. It never pairs slots by order across the two images.
    static string BridgeKey(string id, int ordinal) =>
        DeclarationIdentityBinding.PhysicalOnlyId(id, $"interface-bridge:{ordinal}");

    internal static void AssignBridgeKeys(IEnumerable<BirFileDeclaration> files)
    {
        var counts = new Dictionary<string, int>();
        foreach (var type in files.SelectMany(file => file.Types.OrEmpty()).OfType<BirInterfaceDefinition>())
        foreach (var method in type.Methods.OrEmpty())
        {
            if (method.ClrInterfaceImpls.OrEmpty().Length == 0 ||
                method.RoundtripMemberOrigin.OrDefault()?.SourceDeclaration.OrDefault() is not { } source) continue;
            var ordinal = counts.GetValueOrDefault(source);
            method.DefinitionKey = BridgeKey(source, ordinal);
            counts[source] = ordinal + 1;
        }
    }

    internal static void Generate(string reference, string runtime)
    {
        using var source = new PEReader(File.OpenRead(reference), PEStreamOptions.PrefetchMetadata);
        using var target = new PEReader(File.OpenRead(runtime), PEStreamOptions.PrefetchMetadata);
        var from = source.GetMetadataReader();
        var to = target.GetMetadataReader();
        if (!AssemblyAbiProfile.IsDotKt(from) || !AssemblyAbiProfile.IsDotKt(to))
            throw new InvalidDataException("The stdlib link map requires two DotKt assemblies");
        var shipped = DefinitionRows.Read(runtime, Mvid(to))
            .ToDictionary(pair => (MetadataTokens.EntityHandle(pair.Token).Kind, pair.Key), pair => pair.Token);
        var bridges = new Dictionary<int, int>();
        var rows = Tables.Select(table => new int[from.GetTableRowCount(table) + 1]).ToArray();
        var definitions = new Dictionary<int, StdlibDefinitionKey>();
        var distinctKeys = new HashSet<StdlibDefinitionKey>();
        foreach (var (token, declaration) in DefinitionRows.Read(reference, Mvid(from)))
        {
            var handle = MetadataTokens.EntityHandle(token);
            var rid = MetadataTokens.GetRowNumber(handle);
            var slot = Slot(handle.Kind);
            if (rid == 0 || rid >= rows[slot].Length)
                throw new InvalidDataException($"Invalid selected stdlib definition token 0x{token:X8}");
            // TypeDefs participate in the twin map below, not in external
            // member operands. A compile-only member still needs a key.
            if (handle.Kind is HandleKind.MethodDefinition or HandleKind.FieldDefinition)
            {
                var key = StdlibDefinitionKey.ForMember(handle.Kind, declaration);
                if (!definitions.TryAdd(token, key) || !distinctKeys.Add(key))
                    throw new InvalidDataException($"Ambiguous stdlib definition key for {declaration}");
            }
            // A hoisted instance method is represented by its static helper on the shipped alias.
            var physical = shipped.GetValueOrDefault((handle.Kind, declaration));
            if (handle.Kind == HandleKind.MethodDefinition)
            {
                for (var i = 0; shipped.TryGetValue((handle.Kind, BridgeKey(declaration, i)), out var body); i++)
                    bridges.Add(body, token);
                if (shipped.TryGetValue((handle.Kind, AliasHelperHoist.DeclarationIdentity(declaration)), out var helper))
                {
                    if (physical != 0) throw new InvalidDataException("Conflicting shipped method and alias helper");
                    physical = helper;
                }
            }
            rows[slot][rid] = physical;
        }
        Write(PathFor(reference), from, to, rows, bridges, definitions);
    }
}
