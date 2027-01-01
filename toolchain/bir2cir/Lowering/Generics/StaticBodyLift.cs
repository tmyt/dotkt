using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Moving a member implementation to an explicit-receiver static method
// changes its lexical frame, never the identity of a selected declaration.
static class StaticBodyLift
{
    // Descriptor ownership comes from the maintained model. In particular new's
    // argTypes are lexical, whereas memberSignature and ordinary call sig are not.
    internal static void RewriteLexicalTypes(BirGraphValue node, Func<TypeNode, TypeNode> rewrite)
    {
        if (node is IBirExecutablePayload or BirMemberReference) return;
        static bool Moves(BirGenericFrameRole role) => role is not (BirGenericFrameRole.ReferencedDeclaration
            or BirGenericFrameRole.ResolvedDeclaration or BirGenericFrameRole.OverrideDeclaration
            or BirGenericFrameRole.FrozenSourceFact or BirGenericFrameRole.StorageSourceType);
        node.RewriteGenericFrameInPlace((role, type) => Moves(role) ? rewrite(type) : type,
            (role, child) => {
                // Unbound ingredients still name the enclosing lexical types;
                // dense declarations have already bound their captured frame.
                if (Moves(role) && (role != BirGenericFrameRole.SyntheticDeclaration || !ClosureSynthesis.HasPreboundFrame(child)))
                    RewriteLexicalTypes(child, rewrite);
            });
    }

    internal static void RewriteThis(BirGraphValue node, BirParameter self)
    {
        if (node is IBirExecutablePayload) return;
        void Rewrite(BirGraphSlot slot)
        {
            // The explicit parameter already owns the lifted frame. A lexical
            // super call needs that receiver type to build its nonvirtual relay.
            if (slot.Value is BirThis) slot.Replace(new BirLocal {
                Binding = self.Binding, Outer = self.Outer, Sty = BirGraphValue.CopyType(self.Type.Value),
            });
            else RewriteThis(slot.Value, self);
        }
        if (node is BirNewSuspendLambda or BirInlineLambda) node.VisitCurrentFrameSlots(Rewrite);
        else node.VisitOwnChildSlots((_, role, slot) => {
            // Capture operands belong to this receiver; the synthesized
            // declaration has its own receiver and lexical bindings.
            if (role != BirGenericFrameRole.SyntheticDeclaration) Rewrite(slot);
        });
    }
}
