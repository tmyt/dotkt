using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class PhysicalDelegateDeclarations
{
    internal static CirTypeDeclaration DefineVariantDelegate(string name, int arity, bool returnsValue,
        int methodSlot, bool shared = false)
    {
        var genericArity = arity + (returnsValue ? 1 : 0);
        var typeParams = new CirTypeParameter[genericArity];
        var parameters = new CirParameter[arity];
        for (var i = 0; i < arity; i++)
        {
            typeParams[i] = new CirTypeParameter { Name = "T" + (i + 1), Variance = "in" };
            parameters[i] = new CirParameter { Name = "p" + (i + 1), Type = new TypeNode.Tv("type", i) };
        }
        if (returnsValue) typeParams[arity] = new CirTypeParameter { Name = "TResult", Variance = "out" };

        return Define(name, "public", typeParams, parameters,
            returnsValue ? new TypeNode.Tv("type", arity) : new TypeNode.Fqn("System.Void"), shared, methodSlot);
    }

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
        CirParameter[] parameters, TypeNode result, bool shared = false,
        OptionalField<int> methodSlot = default)
    {
        OptionalField<string> Key(string role) => shared
            ? OptionalField<string>.Of(DeclarationIdentityBinding.PhysicalOnlyId(name, role)) : default;
        return new CirTypeDeclaration {
            Name = name, Kind = CirTypeKind.Delegate, Vis = visibility, Generated = true, TypeParams = generics,
            DefinitionKey = Key("delegate-type"),
            Ctors = new[] { new CirConstructor {
                Vis = "public", Body = [], DefinitionKey = Key("delegate-constructor"),
                Params = [
                    new CirParameter { Type = new TypeNode.Fqn("System.Object") },
                    new CirParameter { Type = new TypeNode.Fqn("System.IntPtr") },
                ],
            } },
            Methods = new[] { new CirMethod {
                Name = "Invoke", Vis = "public", Static = false, Override = false, Virtual = true,
                Params = parameters, Ret = result, DefinitionKey = Key("delegate-invoke"),
                LocalMethodDefinitionSlot = methodSlot,
            } },
        };
    }
}
