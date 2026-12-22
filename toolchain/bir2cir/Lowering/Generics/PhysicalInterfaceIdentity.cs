using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Different source contracts can project to the same constructed CLR interface.
// Emit one InterfaceImpl row per physical identity, after source facts are frozen.
static class PhysicalInterfaceIdentity
{
    static TypeNode[] Unique(TypeNode[] interfaces, ReferenceMetadataIndex refs, out int[] rows)
    {
        var seen = new Dictionary<TypeNode, int>();
        var result = new List<TypeNode>();
        rows = new int[interfaces.Length];
        for (var i = 0; i < interfaces.Length; i++)
        {
            var face = interfaces[i];
            var key = ClrMemberResolution.SelectedPhysicalSlotKey(face, refs, valueShape: true);
            if (seen.TryAdd(key, result.Count)) result.Add(face);
            rows[i] = seen[key];
        }
        return result.Count == interfaces.Length ? interfaces : result.ToArray();
    }

    internal static void ApplyAll(IEnumerable<BirFileDeclaration> roots, ReferenceMetadataIndex refs)
    {
        foreach (var type in roots.SelectMany(file => file.Types.OrEmpty()))
        {
            if (type.Interfaces.OrEmpty() is not { Length: > 1 } interfaces) continue;
            var unique = Unique(interfaces, refs, out var rows);
            if (unique == interfaces) continue;
            type.Interfaces = unique;
            if (type.RoundtripTypeFacts?.Hierarchy is { InterfaceRows.IsDefaultOrEmpty: false } hierarchy)
                type.RoundtripTypeFacts = type.RoundtripTypeFacts with {
                    Hierarchy = hierarchy with {
                        InterfaceRows = [.. hierarchy.InterfaceRows.Select(i => i < 0 ? i : rows[i])]
                    }
                };
        }
    }

    internal static void SelfTest()
    {
        TypeNode Face(string assembly, string element) => new TypeNode.Fqn("Example.IFace",
            [new TypeNode.Fqn(element)]) { Assembly = assembly };
        var first = Face("First", "System.String");
        var same = Face("First", "string");
        var otherScope = Face("Second", "System.String");
        var otherArgument = Face("First", "System.Int32");
        var unique = Unique([first, same, otherScope, otherArgument], null, out var rows);
        if (unique.Length != 3 || !ReferenceEquals(unique[0], first)
            || !rows.SequenceEqual([0, 0, 1, 2])
            || !ReferenceEquals(unique[1], otherScope) || !ReferenceEquals(unique[2], otherArgument))
            throw new InvalidOperationException("Physical interface identity lost scope or construction");
    }
}
