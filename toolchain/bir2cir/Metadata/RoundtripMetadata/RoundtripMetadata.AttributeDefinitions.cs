using DotKt.Cir;

static partial class RoundtripMetadata
{
    internal static void PruneAttributeDefinitions(List<CirFile> files, CirFile definitions)
    {
        var fileClasses = CirFileDeclaration.MaterializedFileClasses(files.Select(file => file.Model).ToArray());
        var candidates = definitions.Model.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<CirTypeDeclaration>();
        var references = new CirTypeReferences(name =>
        {
            if (candidates.TryGetValue(name, out var definition) && used.Add(name)) pending.Enqueue(definition);
        });

        // Unmaterialized file facades contribute no type attributes. Treat
        // split CIR inputs as one facade for this decision, just as emission does.
        var definitionsIndex = files.IndexOf(definitions);
        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            var model = file.Model;
            if (model.Attrs.HasValue && !fileClasses.Contains(model.FileClass))
                files[index] = file = file with { Model = model with { Attrs = default } };
            references.Visit(index == definitionsIndex ? file.Model with { Types = [] } : file.Model);
        }
        while (pending.TryDequeue(out var definition)) references.Visit(definition);
        files[definitionsIndex] = definitions with
        {
            Model = definitions.Model with { Types = definitions.Model.Types.Where(type => used.Contains(type.Name)).ToArray() },
        };
    }
}
