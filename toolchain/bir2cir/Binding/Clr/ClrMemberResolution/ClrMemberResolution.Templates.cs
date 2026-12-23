using DotKt.Bir;

static partial class ClrMemberResolution
{
    const string SpreadOwner = "System.Collections.Generic.List";
    const string NullableFqn = "System.Nullable`1";

    static InvalidOperationException Missing(string owner, string member) =>
        new($"bir2cir: '{owner}.{member}' does not resolve to one declaration for spreadConcat");

    static bool IsFunctionShape(TypeNode type) => type switch
    {
        TypeNode.Fn => true,
        TypeNode.Nullable n => IsFunctionShape(n.Of),
        TypeNode.Oblivious o => IsFunctionShape(o.Of),
        _ => false,
    };

}
