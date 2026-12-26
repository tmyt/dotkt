using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class PhysicalValueCoercion
{
    static void NativeLocalAllocationSelfTest()
    {
        var variable = new TypeNode.Tv("method", 0);
        var integer = new TypeNode.Fqn("kotlin.Int");
        var erased = new TypeNode.Fqn("object");
        (List<IBirStatement> Body, BirParameter[] Parameters, BirCallStatic Call, BirVariable Local) Fixture()
        {
            var parameters = new[] {
                new BirParameter { Name = "generic", Type = erased },
                new BirParameter { Name = "concrete", Type = erased },
                new BirParameter { Name = "reference", Type = new TypeNode.ByRef(variable) },
            };
            BirLocal Input(int i) => new() { Binding = parameters[i].Binding };
            var local = new BirVariable { Name = "generic", Type = erased, Init = Input(0) };
            var call = new BirCallStatic { Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Native")), Method = "Write",
                Sig = new TypeNode[] { new TypeNode.ByRef(variable), new TypeNode.ByRef(integer),
                    new TypeNode.ByRef(variable), new TypeNode.ByRef(variable) },
                Args = new IBirExpression[] { new BirByRefOf { Inner = Input(0) },
                    Input(1), new BirLocal { Binding = local.Binding }, Input(2) } };
            return (new List<IBirStatement> { new BirVariable { Name = "generic", Type = erased }, local,
                new BirExpressionStatement { Expr = call } }, parameters, call, local);
        }

        var early = Fixture();
        TypedPhysicalValueCoercion.AllocateNativeLocals(early.Body.Cast<BirGraphValue>(), early.Parameters,
            early.Body, genericParametersOnly: true);
        if (early.Body.Count != 4 || early.Body[0] is not BirVariable { Type.Value: var earlyType, Init.Value: BirLocal source } earlySlot
            || earlyType != variable || source.Binding.Value != early.Parameters[0].Binding.Value
            || ((BirLocal)((BirByRefOf)early.Call.Args.Value[0]).Inner.Value).Binding.Value != earlySlot.Binding.Value
            || ((BirLocal)early.Call.Args.Value[1]).Binding.Value != early.Parameters[1].Binding.Value
            || ((BirLocal)early.Call.Args.Value[2]).Binding.Value != early.Local.Binding.Value
            || ((BirLocal)early.Call.Args.Value[3]).Binding.Value != early.Parameters[2].Binding.Value
            || early.Local.Type.Value != erased || early.Parameters[0].Type.Value != erased)
            throw new InvalidOperationException("Early native storage allocation changed non-parameter/concrete/already-byref eligibility or incoming parameter identity");

        var full = Fixture();
        TypedPhysicalValueCoercion.AllocateNativeLocals(full.Body.Cast<BirGraphValue>(), full.Parameters, full.Body);
        if (full.Body.Count != 5
            || full.Body[0] is not BirVariable { Type.Value: var first } firstSlot
            || full.Body[1] is not BirVariable { Type.Value: var second } secondSlot
            || first != variable || second != integer || full.Local.Type.Value != variable
            || firstSlot.Binding.Value == secondSlot.Binding.Value
            || ((BirLocal)full.Call.Args.Value[1]).Binding.Value != secondSlot.Binding.Value
            || ((BirLocal)full.Call.Args.Value[3]).Binding.Value != full.Parameters[2].Binding.Value
            || full.Parameters[0].Type.Value != erased || full.Parameters[1].Type.Value != erased)
            throw new InvalidOperationException("Default native storage allocation changed local eligibility, prefix order, selected bindings or published parameter slots");
    }
}
