using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RuntimeMethodDefinitions
{
    internal static void ForwarderGuardSelfTest()
    {
        var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location]);
        var self = new TypeNode.Fqn("TestList") { LocalDefinition = true };
        var obj = new TypeNode.Fqn("System.Object");
        var integer = new TypeNode.Fqn("System.Int32");
        var boolean = new TypeNode.Fqn("System.Boolean");
        var face = ReferenceMetadataIndex.ClrDefinitionType(typeof(IList<>)) with { Args = [obj] };
        var carrier = new TypeNode.Fqn("LocalGuardContract");
        var cachedSlot = new BirFunctionDeclaration { Name = "checkGet", Ret = boolean };
        var insertSlot = new BirFunctionDeclaration { Name = "checkInsert", Ret = boolean };
        var getSlot = Slot("get_Item", [integer], obj);
        var addSlot = Slot("Insert", [integer, obj], new TypeNode.Fqn("void"));
        var getter = Forwarder(getSlot);
        var insert = Forwarder(addSlot);
        var getTarget = UsesForwarder(self, getSlot, getter, null, refs);
        var insertTarget = UsesForwarder(self, addSlot, insert, null, refs);
        var getCache = new BirConditional { Type = integer, Cond = getTarget, Then = Number(1), Else = Number(2) };
        var insertCondition = new BirConditional { Type = boolean, Cond = Face(), Then = insertTarget, Else = Flag(false) };
        var getterGuard = Guard(cachedSlot, new BirIf { Branches = new[] { new BirBranch { Cond = Face(), Body =
            new IBirStatement[] { new BirSetField { OwnerType = self, Recv = new BirThis(), Name = "cache", Value = getCache } } } } });
        var insertGuard = Guard(insertSlot, new BirIf { Branches = new[] { new BirBranch { Cond = insertCondition, Body =
            new IBirStatement[] { new BirReturn { Value = Flag(true) } } } } });
        var owner = new BirClassDefinition {
            Name = self.Name, Interfaces = new TypeNode[] { face, carrier }, Methods = new[] { getter, insert, getterGuard, insertGuard },
        };
        FastPathKnownForwarders([new BirFileDeclaration { Types = new IBirTypeDeclaration[] { owner } }], refs);

        VerifyExactReceiver(getCache.Cond.Value, getTarget);
        VerifyExactReceiver(insertCondition.Then.Value, insertTarget);
        Console.WriteLine("[known list forwarders] self-test OK (local guard slots, getter cache, insert condition)");

        void VerifyExactReceiver(IBirExpression value, BirCallInstance fallback)
        {
            if (value is not BirConditional {
                    Cond.Value: BirBinaryOperation {
                        Lhs.Value: BirCallInstance { MemberRef.Value.Name.Value: "GetType", Recv.Value: BirThis },
                        Rhs.Value: BirClassReference { Type.Value: var token },
                    },
                    Then.Value: BirConstant { Value.Value: BirLiteral.BooleanLiteral { Value: true } },
                    Else.Value: var slowPath,
                } || token != self || !ReferenceEquals(slowPath, fallback))
                throw new InvalidOperationException("A local list proof did not retain its exact receiver token and delegates");
        }

        BirMethodImpl Slot(string name, TypeNode[] parameters, TypeNode result) => new() {
            Owner = face, Member = name, Arity = 0, Params = parameters, Ret = result,
            MemberRef = BirMemberReference.FromPhysical(ClrMemberReferences.MemberRefOf(refs, null,
                typeof(IList<>).GetMethod(name)!, MemberRefNode.Kinds.Method, typeof(IList<>), [obj])),
        };
        BirFunctionDeclaration Forwarder(BirMethodImpl slot) => new() {
            Name = "forward" + slot.Member.Value, Ret = slot.Ret, Body = new IBirStatement[] { new BirReturn() },
            Params = slot.Params.Value.Select(type => new BirParameter { Type = type }).ToArray(),
            ClrInterfaceImpls = new[] { slot },
        };
        BirFunctionDeclaration Guard(BirFunctionDeclaration contract, IBirStatement body) => new() {
            Name = contract.Name, Generated = true, Ret = boolean, Body = new[] { body },
            ClrInterfaceImpls = new[] { new BirMethodImpl { Owner = carrier, LocalMethodDefinition = IdentityOf(contract) } },
        };
        BirBinaryOperation Face() => new() {
            Op = "==", Lhs = new BirLocal { Binding = new BirLocalBinding() }, Rhs = new BirClassReference { Type = face },
        };
        BirConstant Number(int value) => new() { Type = integer, Value = new BirLiteral.IntegerLiteral(value) };
        BirConstant Flag(bool value) => new() { Type = boolean, Value = new BirLiteral.BooleanLiteral(value) };
    }
}
