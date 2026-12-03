using DotKt.Cir;

static partial class RoundtripMetadata
{
    internal static void PruneAttributeDefinitions(List<CirFile> files, CirFile definitions)
    {
        var fileClasses = CirFileDeclaration.MaterializedFileClasses(files.Select(file => file.Model).ToArray());
        var facadeOwners = new HashSet<string>(StringComparer.Ordinal);
        // Own facade metadata in exactly one fragment, independent of the
        // order in which a driver passes the output paths to ilemit.
        foreach (var index in Enumerable.Range(0, files.Count).OrderBy(index => files[index].OutputName, StringComparer.Ordinal))
        {
            var file = files[index];
            var ownsFacade = fileClasses.Contains(file.Model.FileClass) && facadeOwners.Add(file.Model.FileClass);
            if (!ownsFacade && file.Model.Attrs.HasValue)
                files[index] = file with { Model = file.Model with { Attrs = default } };
        }

        var definitionsIndex = files.IndexOf(definitions);
        var candidates = definitions.Model.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var implementation = Reachable(includeBodies: true);
        var reference = Reachable(includeBodies: false);
        files[definitionsIndex] = definitions with
        {
            Model = definitions.Model with {
                Types = definitions.Model.Types.Where(type => implementation.Contains(type.Name))
                    .Select(type => reference.Contains(type.Name) ? type : type with { ImplementationOnly = true }).ToArray(),
            },
        };

        HashSet<string> Reachable(bool includeBodies)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Queue<CirTypeDeclaration>();
            var references = new CirTypeReferences(name =>
            {
                if (candidates.TryGetValue(name, out var definition) && used.Add(name)) pending.Enqueue(definition);
            }, includeBodies);

            for (var index = 0; index < files.Count; index++)
                references.Visit(index == definitionsIndex ? files[index].Model with { Types = [] } : files[index].Model);
            while (pending.TryDequeue(out var definition)) references.Visit(definition);
            return used;
        }
    }
}
