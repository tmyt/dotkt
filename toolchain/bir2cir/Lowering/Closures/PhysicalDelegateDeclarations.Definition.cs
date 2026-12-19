using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class PhysicalDelegateDeclarations
{
    internal static BirMemberReference SelectLocalMember(CirTypeDeclaration owner, TypeNode.Fqn application, bool constructor)
    {
        if (owner.Name != application.Name || owner.TypeParams.OrEmpty().Length != (application.Args?.Length ?? 0))
            throw new InvalidOperationException("A local delegate application disagrees with its selected TypeDef");
        var invoke = owner.Methods.Value.Single();
        return new BirMemberReference {
            DeclaringType = application,
            Kind = constructor ? MemberRefNode.Kinds.Ctor : MemberRefNode.Kinds.Method,
            Name = constructor ? MemberRefNode.CtorName : invoke.Name,
            GenericArity = 0, CallingConvention = MemberRefNode.Instance,
            LocalDelegateSlot = constructor ? 0 : invoke.LocalMethodDefinitionSlot.Value,
            ParameterTypes = (constructor ? owner.Ctors.Value.Single().Params : invoke.Params)
                .Select(parameter => parameter.Type).ToArray(),
            ReturnType = constructor ? MemberRefNode.Void : invoke.Ret,
        };
    }

    internal static CirTypeDeclaration Define(string name, string visibility, CirTypeParameter[] generics,
        CirParameter[] parameters, TypeNode result, bool shared = false, bool release = false,
        OptionalField<int> methodSlot = default)
    {
        (OptionalField<string> Key, OptionalField<AttributeApplication[]> Attrs) Identity(string role)
        {
            if (!shared) return default;
            var key = DeclarationIdentityBinding.PhysicalOnlyId(name, role);
            return (key, new[] { RoundtripMetadata.PhysicalDeclarationIdentity(key, release) });
        }
        var type = Identity("delegate-type");
        var constructor = Identity("delegate-constructor");
        var invoke = Identity("delegate-invoke");
        return new CirTypeDeclaration {
            Name = name, Kind = CirTypeKind.Delegate, Vis = visibility, Generated = true, TypeParams = generics,
            DefinitionKey = type.Key, Attrs = type.Attrs,
            Ctors = new[] { new CirConstructor {
                Vis = "public", Body = [], DefinitionKey = constructor.Key, Attrs = constructor.Attrs,
                Params = [
                    new CirParameter { Type = new TypeNode.Fqn("System.Object") },
                    new CirParameter { Type = new TypeNode.Fqn("System.IntPtr") },
                ],
            } },
            Methods = new[] { new CirMethod {
                Name = "Invoke", Vis = "public", Static = false, Override = false, Virtual = true,
                Params = parameters, Ret = result, DefinitionKey = invoke.Key, Attrs = invoke.Attrs,
                LocalMethodDefinitionSlot = methodSlot,
            } },
        };
    }
}
