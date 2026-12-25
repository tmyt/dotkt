using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RuntimeMethodDefinitions
{
    // These are the operands selected by UsesForwarder, not a second lookup.
    // A copy that introduces new MethodDefs cannot acquire the original proof.
    internal sealed record ForwarderGuard(BirMethodImpl Slot, TypeNode Face,
        MethodDefinitionIdentity Forwarder);

    internal static void FastPathKnownForwarders(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs)
    {
        var objectType = new TypeNode.Fqn("System.Object");
        var boolType = new TypeNode.Fqn("System.Boolean");
        foreach (var owner in roots.SelectMany(root => root.Types.OrEmpty()).OfType<BirClassDefinition>())
        {
            if (owner.Abstract.OrDefault() || owner.Interfaces.OrEmpty().Length == 0 ||
                TypeParameterFrame.Count(owner) != 0) continue;
            var self = new TypeNode.Fqn(owner.Name.Value) { LocalDefinition = true };
            foreach (var method in owner.Methods.OrEmpty())
                if (method.Generated.OrDefault() && !method.Static.OrDefault() &&
                    method.ClrInterfaceImpls.OrEmpty().Any(HasSelectedDeclaration))
                    foreach (var statement in method.Body.OrEmpty()) Walk((BirGraphValue)statement);

            void Walk(BirGraphValue node) => node.VisitChildSlots(child =>
            {
                var value = child.Value;
                // Do not carry the receiver of the containing bridge into
                // another executable declaration or a retained closure body.
                if (value is IBirTypeDeclaration or BirFunctionDeclaration or BirLocalFunction
                    or BirInlineLambda or BirNewSuspendLambda or BirClosureDefinition) return;
                if (value is not BirCallInstance { ForwarderGuard: { } proof } comparison)
                {
                    Walk(value);
                    return;
                }
                comparison.ForwarderGuard = null;
                if (!ProvesDirectForwarder(owner, proof, refs)) return;
                // Keep the enclosing face test and the fallback on other
                // receivers. Kotlin modality is not a promise of CLR sealing.
                child.Replace(new BirConditional {
                    Type = boolType,
                    Cond = new BirBinaryOperation {
                        Op = "==",
                        Lhs = ClrMemberResolution.CompilerCoreInstanceCall(refs, objectType,
                            "GetType", new BirThis(), [], []),
                        Rhs = new BirClassReference { Type = self },
                    },
                    Then = new BirConstant { Type = boolType, Value = new BirLiteral.BooleanLiteral(true) },
                    Else = comparison,
                });
            });
        }
    }

    static bool HasSelectedDeclaration(BirMethodImpl slot) =>
        slot.MemberRef.HasValue || slot.LocalMethodDefinition != null;

    static bool ProvesDirectForwarder(BirClassDefinition owner, ForwarderGuard proof, ReferenceMetadataIndex refs)
    {
        TypeNode Key(TypeNode face) => ClrMemberResolution.SelectedPhysicalSlotKey(face, refs, linkedDefinition: true, valueShape: true);
        var face = Key(proof.Face);
        bool open = false;
        BirGraphNameFields.VisitTypeNodes(face, node => open |= node is TypeNode.Tv or TypeNode.Star or TypeNode.Projection);
        if (open || owner.Interfaces.OrEmpty().Count(implemented => Key(implemented) == face) != 1) return false;

        // Use the actual owning MethodDefs and resolved declarations after
        // interface additions, replacement and deduplication. A MethodImpl on
        // a base/other view or a name-compatible implicit slot is not evidence.
        var implementations = (from method in owner.Methods.OrEmpty()
            from slot in method.ClrInterfaceImpls.OrEmpty()
            where slot.Owner.HasValue && Key(slot.Owner.Value) == face
            where ClrMemberResolution.SameSelectedMethodImplDeclaration(proof.Slot, slot, refs)
            select (method, slot)).Take(2).ToArray();
        return implementations is [{ method: var body, slot.MemberRef.HasValue: true }]
            && ReferenceEquals(body.LocalMethodDefinition, proof.Forwarder)
            && !body.Static.OrDefault() && !body.Abstract.OrDefault() && body.Body.HasValue;
    }
}
