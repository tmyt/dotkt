using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class EnumMemberBinding
{
    public static BirFileDeclaration Apply(BirFileDeclaration root, HashSet<string> basicEnums,
        Func<string, string, string, int, bool, bool> selectsStdlib)
    {
        Walk(root);
        return root;

        BirGraphValue Walk(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return node;
            node = Rebind(node);
            node.VisitChildSlots(slot => slot.Replace(Walk(slot.Value)));
            return node;
        }
        BirGraphValue Rebind(BirGraphValue node)
        {
            if (node is not BirCallInstance { Method.HasValue: true, Recv.HasValue: true } call) return node;
            var owner = (call.OwnerType.OrDefault() as TypeNode.Fqn)?.Name;
            if (owner == "kotlin.Enum" && AnySlotRebind.IsVirtualToString(call))
                return AnySlotRebind.FromCall(call, consumeAnySlot: true);
            if (call.Prop.OrDefault() == "get" && EnumValueLowering.SelectedEnumProperty(call, selectsStdlib) == "ordinal")
                // Bind before constrained-member selection: Enum<T>.ordinal is
                // Kotlin declaration order, not a System.Enum.get_ordinal slot.
                return LocalRuntimeStaticCalls.KotlinCall(RuntimeOwner, "kotlinEnumOrdinal",
                    new TypeNode.Fn(false, new TypeNode.Fqn("kotlin.Int"), [new TypeNode.Fqn("kotlin.Any")]),
                    new TypeNode.Fqn("System.Int32"), [new TypeNode.Fqn("System.Object")], call.Recv.Value);
            // Only the selected Any-slot fact classifies the call; its slot spelling is decoded from that fact.
            if (owner == null || !basicEnums.Contains(owner) || !call.AnySlot.OrDefault()) return call;
            var slot = ObjectSlotRename.SlotOf(call.Method.Value);
            if (!AnySlotRebind.HasObjectSlotArity(slot, call.Args.OrEmpty().Length))
                throw new InvalidOperationException($"bir2cir: enum Any slot '{owner}.{slot}' has a non-slot arity");
            return AnySlotRebind.FromCall(call, consumeAnySlot: false);
        }
    }
}
