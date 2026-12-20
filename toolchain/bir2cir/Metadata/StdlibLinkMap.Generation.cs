using DotKt.Cir;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

internal sealed partial class StdlibLinkMap
{
    internal static void Generate(string reference, string runtime)
    {
        using var source = new PEReader(File.OpenRead(reference), PEStreamOptions.PrefetchMetadata);
        using var target = new PEReader(File.OpenRead(runtime), PEStreamOptions.PrefetchMetadata);
        var from = source.GetMetadataReader();
        var to = target.GetMetadataReader();
        var shipped = DefinitionRows.Read(runtime, Mvid(to))
            .ToDictionary(pair => (MetadataTokens.EntityHandle(pair.Token).Kind, pair.Key), pair => pair.Token);
        var rows = Tables.Select(table => new int[from.GetTableRowCount(table) + 1]).ToArray();
        foreach (var (token, declaration) in DefinitionRows.Read(reference, Mvid(from)))
        {
            var handle = MetadataTokens.EntityHandle(token);
            // A hoisted instance method is represented by its static helper on the shipped alias.
            var physical = shipped.GetValueOrDefault((handle.Kind, declaration));
            if (handle.Kind == HandleKind.MethodDefinition &&
                shipped.TryGetValue((handle.Kind, AliasHelperHoist.DeclarationIdentity(declaration)), out var helper))
            {
                if (physical != 0) throw new InvalidDataException("Conflicting shipped method and alias helper");
                physical = helper;
            }
            rows[Slot(handle.Kind)][MetadataTokens.GetRowNumber(handle)] = physical;
        }
        Write(PathFor(reference), from, to, rows);
    }
}
