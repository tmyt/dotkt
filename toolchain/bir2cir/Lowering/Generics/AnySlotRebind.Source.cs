using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class AnySlotRebind
{
    public static BirFileDeclaration Apply(BirFileDeclaration root, Dictionary<string, TypeInfo> types,
        ReferenceMetadataIndex references)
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
            // Only the selected-member fact makes a call an Any slot. A member that merely
            // shares an Object slot's spelling keeps its own selected declaration.
            if (node is not BirCallInstance call || !call.AnySlot.OrDefault()) return node;
            var slot = ObjectSlotRename.SlotOf(call.Method.OrDefault());
            var superCall = call.Super.OrDefault();
            var owner = call.OwnerType.OrDefault() is TypeNode.Fqn selected && BirTypeLowering.UsesCompilerVocabulary(selected)
                ? selected.Name : null;
            if (IsVirtualToString(call))
            {
                if (call.OwnerType.OrDefault() is TypeNode.Fqn ownerType
                    && (ownerType.DeclarationAssembly != null || !types.ContainsKey(ownerType.Name))
                    && references.TryReferenceExistentialCarrier(ownerType, out _) && call.Recv.HasValue)
                    return FromCall(call, consumeAnySlot: true);
                if (!AliasHelperHoist.UsesNativeArrayObjectSlot(owner, true)) call.Target = call.Target.ConsumeObjectSlot();
            }
            if (owner == null || !types.ContainsKey(owner) || ResolvesSlot(types, owner, slot)) return call;
            if (superCall)
            {
                call.Target = call.Target.WithOwnerType(new TypeNode.Fqn("kotlin.Any"));
                return call;
            }
            if (!call.Recv.HasValue || !HasObjectSlotArity(slot, call.Args.OrEmpty().Length))
                throw new InvalidOperationException($"bir2cir: Any slot '{owner}.{slot}' has no receiver or a non-slot arity");
            return FromCall(call, consumeAnySlot: true);
        }
    }

    // Call classification owns whether the retained Any-slot intent survives.
    // A shape change transfers each actual operand once, retaining only the
    // node-local result fact and the explicitly selected semantic marker.
    internal static BirObjectMethod FromCall(BirCallInstance call, bool consumeAnySlot)
        => new() {
            Method = call.Method,
            Recv = call.Recv,
            Arg = call.Method.OrDefault() == "Equals" && call.Args.HasValue && call.Args.Value.Length > 0
                ? OptionalField<IBirExpression>.Of(call.Args.Value[0]) : default,
            Sty = call.Sty,
            AnySlot = consumeAnySlot ? default : call.AnySlot,
        };
}
