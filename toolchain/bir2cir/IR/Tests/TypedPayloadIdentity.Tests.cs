using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class LexicalDeclarationIds
{
    internal static void SelfTest()
    {
        const string id = "lifted:1";
        var foreign = new TypeNode.Fqn("Facade") { KotlinAssembly = "Producer" };
        var original = new BirValueBlock {
            Stmts = new IBirStatement[] {
                new BirLocalFunction { Id = "local", Decl = new BirFunctionDeclaration {
                    Name = "lambda", Generated = true, Static = true, DeclarationId = id, Params = Array.Empty<BirParameter>(),
                    Body = new IBirStatement[] {
                        new BirExpressionStatement { Expr = new BirCallStatic { Target = BirStaticTarget.Kotlin(id) } },
                        new BirExpressionStatement { Expr = new BirCallStatic {
                            Target = BirStaticTarget.Kotlin(id, owner: foreign) } },
                        new BirExpressionStatement { Expr = new BirLocalFunctionReference { Id = "local" } },
                        new BirExpressionStatement { Expr = new BirCallInstance { Target = BirInstanceTarget.Kotlin(default, id) } },
                        new BirExpressionStatement { Expr = new BirNewBoundDelegate { DeclarationId = id } },
                        new BirExpressionStatement { Expr = new BirCallStatic {
                            Target = BirStaticTarget.Kotlin(id, nativeMethodKey: "selected-native") } },
                        new BirExpressionStatement { Expr = new BirCallStatic {
                            Target = BirStaticTarget.Kotlin(id, externalMember: new BirExternalMemberBinding { Owner = SourceDeclarationType.Create(foreign), Member = "External" }) } },
                    },
                } },
                new BirExpressionStatement { Expr = new BirCallLocal { Id = "local" } },
            },
            Result = new BirNewDelegate { DeclarationId = id },
        };
        var first = (BirValueBlock)original.DeepClone();
        var second = (BirValueBlock)original.DeepClone();
        var protocol = (BirCallStatic)ExecutableBirCodec.ReadExpression(BirCarrier.JsonV1,
            """{"k":"callStatic","target":{"kind":"await","owner":null,"declarationId":"lifted:1","awaitProtocol":"task","awaitResult":{"t":"fqn","name":"Result"}},"method":"await","args":[]}"""u8.ToArray());
        Freshen(first, protocol);
        foreach (var codec in new[] { BirCarrier.JsonV1, BirCarrier.MessagePackV1 })
        {
            var restored = (BirCallStatic)ExecutableBirCodec.ReadExpression(codec, ExecutableBirCodec.EncodeExpression(codec, protocol));
            if (restored.Target.Kind.Value != "await" || restored.DeclarationId.Value != id)
                throw new InvalidOperationException("Freshening captured an await protocol as a local lift");
        }
        Freshen(second);
        BirLocalFunction Local(BirValueBlock block) => (BirLocalFunction)block.Stmts.Value[0];
        var local = Local(first);
        var body = local.Decl.Value.Body.Value.Cast<BirExpressionStatement>().Select(value => value.Expr.Value).ToArray();
        var firstId = local.Decl.Value.DeclarationId.Value;
        if (firstId == id || firstId == Local(second).Decl.Value.DeclarationId.Value
            || ((BirNewDelegate)first.Result.Value).DeclarationId.Value != firstId
            || ((BirCallStatic)body[0]).DeclarationId.Value != firstId
            || ((BirCallStatic)body[1]).DeclarationId.Value != id || ((BirCallStatic)body[1]).Owner.Value != foreign
            || Local(original).Decl.Value.DeclarationId.Value != id
            || local.Id.Value == "local" || local.Id.Value == Local(second).Id.Value
            || ((BirLocalFunctionReference)body[2]).Id.Value != local.Id.Value
            || ((BirCallInstance)body[3]).DeclarationId.Value != id || ((BirNewBoundDelegate)body[4]).DeclarationId.Value != id
            || ((BirCallStatic)body[5]).DeclarationId.Value != id || ((BirCallStatic)body[6]).DeclarationId.Value != id
            || ((BirCallLocal)((BirExpressionStatement)first.Stmts.Value[1]).Expr.Value).Id.Value != local.Id.Value)
            throw new InvalidOperationException("Cloned generated declaration identities lost their exact graph edges");
        Console.WriteLine("[lexical declaration ids] self-test OK (owning generated clones, recursion, foreign same-ID references)");
    }
}
