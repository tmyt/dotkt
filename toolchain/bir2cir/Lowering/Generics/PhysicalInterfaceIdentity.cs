using DotKt.Bir;
using DotKt.Cir;

// Different source contracts can project to the same constructed CLR interface.
// Emit one InterfaceImpl row per physical identity, after source facts are frozen.
static class PhysicalInterfaceIdentity
{
    static TypeNode[] Unique(IEnumerable<TypeNode> interfaces, ReferenceMetadataIndex refs)
    {
        var seen = new HashSet<TypeNode>();
        return interfaces.Where(face => seen.Add(
            ClrMemberResolution.SelectedPhysicalSlotKey(face, refs, valueShape: true))).ToArray();
    }

    internal static CirFileDeclaration[] ApplyAll(IReadOnlyList<CirFileDeclaration> roots, ReferenceMetadataIndex refs)
    {
        CirTypeDeclaration Project(CirTypeDeclaration type)
        {
            if (!type.Interfaces.HasValue) return type;
            return type with { Interfaces = Unique(type.Interfaces.Value, refs) };
        }
        return roots.Select(root => root with { Types = root.Types.Select(Project).ToArray() }).ToArray();
    }

    internal static void SelfTest()
    {
        TypeNode Face(string assembly, string element) => new TypeNode.Fqn("Example.IFace",
            [new TypeNode.Fqn(element)]) { Assembly = assembly };
        var first = Face("First", "System.String");
        var same = Face("First", "string");
        var otherScope = Face("Second", "System.String");
        var otherArgument = Face("First", "System.Int32");
        var unique = Unique([first, same, otherScope, otherArgument], null);
        if (unique.Length != 3 || !ReferenceEquals(unique[0], first)
            || !ReferenceEquals(unique[1], otherScope) || !ReferenceEquals(unique[2], otherArgument))
            throw new InvalidOperationException("Physical interface identity lost scope or construction");
    }
}
