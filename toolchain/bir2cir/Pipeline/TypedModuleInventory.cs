using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Current declaration inventory after representation placement and ownership
// preparation. Unlike SourceModuleIndex this includes newly materialized owners
// and methods. Later consumers retain only its selected scalar/type facts.
sealed partial class TypedModuleInventory
{
    internal HashSet<string> EmittedTypeFqns { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, TypeNode[]> CalleeTypeParameters { get; }

    internal TypedModuleInventory(IReadOnlyList<BirFileDeclaration> roots)
    {
        foreach (var file in roots)
        {
            // A file facade is an emitted type even though it has no Types row.
            if (file.FileClass.OrDefault() is { Length: > 0 } fileClass)
                EmittedTypeFqns.Add(fileClass);

            // Current typed declaration placement is flat; NestedIn/semantic
            // ownership do not change which declarations this module emits.
            foreach (var type in file.Types.OrEmpty())
            {
                if (!type.Name.HasValue) continue;
                var name = type.Name.Value;
                EmittedTypeFqns.Add(name);
            }
        }
        CalleeTypeParameters = MapVarianceRealign.CollectCalleeTypeParams(roots);
    }
}
