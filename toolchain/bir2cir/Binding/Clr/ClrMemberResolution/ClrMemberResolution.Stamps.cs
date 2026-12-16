using DotKt.Bir.Lowering;

static partial class ClrMemberResolution
{
    public static void CheckStamped(BirFileDeclaration root, string file) => root.Visit(node => {
        if (ForeignDeclarationFacts.Read(node) is { } facts)
            RequireForeignDeclarationStamp(facts.Kind, facts.HasParameterStamp, facts.MemberRef != null, facts.DeclaredReturn != null, file);
    });
}
