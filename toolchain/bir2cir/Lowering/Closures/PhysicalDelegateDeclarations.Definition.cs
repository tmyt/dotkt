using DotKt.Bir;
using DotKt.Cir;

sealed partial class PhysicalDelegateDeclarations
{
    internal static CirTypeDeclaration Define(string name, string visibility, CirTypeParameter[] generics,
        CirParameter[] parameters, TypeNode result, bool shared = false, bool release = false)
    {
        OptionalField<AttributeApplication[]> Identity(string role) => shared
            ? OptionalField<AttributeApplication[]>.Of([
                RoundtripMetadata.PhysicalDeclarationIdentity(DeclarationIdentityBinding.PhysicalOnlyId(name, role), release),
            ])
            : default;
        return new CirTypeDeclaration {
            Name = name, Kind = CirTypeKind.Delegate, Vis = visibility, Generated = true, TypeParams = generics,
            Attrs = Identity("delegate-type"),
            Ctors = new[] { new CirConstructor {
                Vis = "public", Body = [], Attrs = Identity("delegate-constructor"), Params = [
                    new CirParameter { Type = new TypeNode.Fqn("System.Object") },
                    new CirParameter { Type = new TypeNode.Fqn("System.IntPtr") },
                ],
            } },
            Methods = new[] { new CirMethod {
                Name = "Invoke", Vis = "public", Static = false, Override = false, Virtual = true,
                Params = parameters, Ret = result, Attrs = Identity("delegate-invoke"),
            } },
        };
    }
}
