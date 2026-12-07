using DotKt.Bir;
using DotKt.Bir.Lowering;

static partial class ConstructedMemberReturnSubstitution
{
    internal static void SourceSelfTest()
    {
        var ownerVariable = new TypeNode.Tv("type", 0);
        var methodVariable = new TypeNode.Tv("method", 0);
        var argument = new TypeNode.Fqn("System.Int32");
        var open = new TypeNode.Fqn("Probe.Parent`1", [argument]);
        var owner = open with { Assembly = "ProbeProducer" };
        var payload = new TypeNode.Fqn("Probe.Payload`2", [ownerVariable, methodVariable]) { Assembly = "SelectedPayloads" };
        var applied = payload with { Args = [argument, methodVariable] };
        var array = new TypeNode.Array(payload, Rank: 2, SzArray: false);
        var function = new TypeNode.Fn(false, ownerVariable, [payload], Clr: "System.Func", Ctx: [ownerVariable]);
        var pointer = new TypeNode.Ptr(ownerVariable);
        var modifier = new TypeNode.Mod(false, new TypeNode.Fqn("System.Runtime.CompilerServices.CallConvCdecl"), ownerVariable);
        var functionPointer = new TypeNode.FnPtr(9, 0, 1, modifier, [methodVariable]);
        Check(array, array with { Elem = applied });
        Check(function, function with { Ret = argument, Params = [applied], Ctx = [argument] });
        Check(pointer, pointer with { Of = argument });
        Check(functionPointer, functionPointer with { Ret = modifier with { Of = argument } });

        // The same variable can already belong to the caller, as established by its result stamp.
        var caller = new BirNativeInstance { Type = owner, Method = "Read", Ret = array, Sty = array };
        ApplyCall(caller);
        if (!ReferenceEquals(caller.Ret.Value, array) || !ReferenceEquals(caller.Sty.Value, array))
            throw new InvalidOperationException("Constructed return rebound a caller-relative result stamp");
        Console.WriteLine("[constructed member return] self-test OK (exact owner, closed signature shape and caller stamp)");

        void Check(TypeNode declaration, TypeNode expected)
        {
            var reference = BirMemberReference.FromPhysical(new MemberRefNode(MemberRefNode.Kinds.Method,
                owner.Assembly, open, "Read", 1, declaration, MemberRefNode.Instance, []));
            var call = new BirNativeInstance { Type = owner, Method = "Read", Ret = declaration, MemberRef = reference };
            var materialized = call.ToDom();
            ApplyCall(call);
            if (!TypeNodeDataEquality.Equal(call.Ret.Value, expected)
                || !ReferenceEquals(call.Type.Value, owner) || !ReferenceEquals(call.MemberRef.Value, reference))
                throw new InvalidOperationException($"Constructed return lost a selected signature fact: {TypeNode.ToJson(call.Ret.Value)}");
            ApplyCall(materialized);
            if (!TypeNodeDataEquality.Equal(TypeJson.Read(materialized["ret"]), expected))
                throw new InvalidOperationException("Materialized return changed a selected signature fact");
        }
    }
}
