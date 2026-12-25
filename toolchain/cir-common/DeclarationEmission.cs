using System;
using System.Collections.Generic;
using System.Linq;

namespace DotKt.Cir;

// Physical declaration selection shared by the backend tools, not part of the CIR model contract.
internal static class DeclarationEmission
{
    internal static CirFileDeclaration ReferenceView(CirFileDeclaration file) =>
        file.Types.Any(type => type.ImplementationOnly.OrDefault())
            ? file with { Types = file.Types.Where(type => !type.ImplementationOnly.OrDefault()).ToArray() }
            : file;

    internal static HashSet<string> MaterializedFileClasses(IReadOnlyList<CirFileDeclaration> files)
    {
        var enclosing = files.SelectMany(file => file.Types)
            .Where(type => type.NestedIn.HasValue).Select(type => type.NestedIn.Value)
            .ToHashSet(StringComparer.Ordinal);
        return files.Where(file => file.Methods.Length != 0 || file.Fields.Length != 0 || enclosing.Contains(file.FileClass))
            .Select(file => file.FileClass).ToHashSet(StringComparer.Ordinal);
    }
}
