using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// FBoundStarProjectionErasure gives Kotlin's G<*> / erased G<T> cast a physical non-generic
// compiler-generated existential interface. Calls through a local stored in that representation must target its exact interface
// slot, including its deterministic owner-T-dependent bridge name. Leaving the original G<T>
// MemberRef on that existential receiver is invalid CLR IL.
//
// This is an explicit physical-slot binding pass: it consumes the synthesized interface's actual method
// table (or reference metadata), and ilemit merely emits the owner/member recorded here.
// Inherited members and substituted CLR property nodes retain their frontend-selected identity;
// the physical interface graph supplies reachable declarations, not Kotlin override precedence.
static partial class ExistentialReceiverBinding
{
    public sealed class Index
    {
        internal readonly Dictionary<string, List<Member>> Members = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, List<PrivateMember>> PrivateMembers = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, TypeNode.Fqn> SemanticOwnerByPhysical = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, TypeNode.Fqn[]> Bases = new(StringComparer.Ordinal);
        internal readonly Dictionary<FieldDefinitionIdentity, TypeNode> Fields = new();
        internal IReadOnlyDictionary<string, string> SourceDeclarations = new Dictionary<string, string>();
        internal IReadOnlyDictionary<string, SupertypeGraph.Def> SourceHierarchy;
    }

    internal sealed record Member(string Name, string SourceName, string AccessorKind,
        TypeNode[] Parameters, TypeNode Return, int GenericArity, string DeclarationId = null,
        TypeNode[] SignatureParameters = null, string SourceDeclarationId = null, MethodDefinitionIdentity LocalDefinition = null,
        ReferenceMetadataIndex.MetadataMethodSlot[] NativeAccessors = null)
    {
        public int ParamCount => Parameters.Length;
    }

    internal sealed record PrivateMember(FBoundStarProjectionErasure.PrivateAccessSlot Access, Member Slot);

    sealed record SlotSelection(TypeNode.Fqn Owner, Member Slot, bool PrivateAccess = false)
    {
        internal BirCallInstance Bind(BirGraphValue use, IBirExpression[] arguments)
        {
            if (Slot.DeclarationId == null && Slot.LocalDefinition == null)
                throw new InvalidOperationException($"Selected carrier slot '{Owner.Name}.{Slot.Name}' has no declaration");
            BirCallInstance call;
            switch (use)
            {
                case BirCallInstance invocation:
                    call = invocation;
                    break;
                case BirPropertyGet get:
                    call = new BirCallInstance { Recv = get.Recv, Args = arguments,
                        Ret = get.Ret, Sty = get.Sty, Super = get.Super, ResolvedMemberParams = get.ResolvedMemberParams,
                        ResolvedMemberReturn = get.ResolvedMemberReturn, _foreignDeclarationSignature = get._foreignDeclarationSignature,
                    };
                    get.Recv = default;
                    break;
                case BirPropertySet set:
                    call = new BirCallInstance { Recv = set.Recv, Args = arguments,
                        Sty = set.Sty, Super = set.Super, ResolvedMemberParams = set.ResolvedMemberParams,
                        ResolvedMemberReturn = set.ResolvedMemberReturn, _foreignDeclarationSignature = set._foreignDeclarationSignature,
                    };
                    set.Recv = default; set.Value = default;
                    break;
                default: throw new InvalidOperationException("Unexpected existential receiver operation");
            }
            var owner = BirGraphValue.CopyType(Owner);
            if (PrivateAccess)
                call.Recv = new BirCast { Type = owner, E = call.Recv, _exactBridgeCast = true };
            call.Target = Slot.DeclarationId is string id ? BirInstanceTarget.Kotlin(owner, id) : BirInstanceTarget.Lowered(owner);
            call.Method = Slot.Name;
            call.LocalMethodDefinition = Slot.LocalDefinition;
            call.MemberRef = default; call.MemberVisibility = default; call.MemberOwnerTypeParams = default;
            if (Slot.Parameters != null) call.Sig = Slot.Parameters.Select(BirGraphValue.CopyType).ToArray();
            if ((Slot.SignatureParameters ?? Slot.Parameters) is { } signature)
                call.CalleeParams = signature.Select(BirGraphValue.CopyType).ToArray();
            call.Virtual = true;
            return call;
        }
    }

    static void ValidateSlotShape(SlotSelection selected, string sourceMethod, string accessorKind, int parameters, int arity)
    {
        var slot = selected.Slot;
        if (slot.ParamCount != parameters || slot.GenericArity != arity || slot.AccessorKind != accessorKind && accessorKind != null)
            throw new InvalidOperationException($"bir2cir: existential slot '{selected.Owner.Name}.{slot.Name}' "
                + $"does not have the shape of its selected call '{sourceMethod}'");
    }

    // The use's selected declaration (its id, the exact local MethodDef, or a CLR accessor on its constructed
    // declaring type) names the slot. The receiver graph only locates the carrier that publishes
    // it; a name, signature or nearest-level preference never selects one.
    static SlotSelection SelectSlot(Index index, ReferenceMetadataIndex refs, TypeNode.Fqn receiverType,
        TypeNode.Fqn authoredOwner, string sourceMethod, string accessorKind, int pc, int ga,
        string selectedId, MethodDefinitionIdentity selectedDefinition = null,
        TypeNode.Fqn selectedSourceOwner = null,
        ReferenceMetadataIndex.MetadataMethodSlot? selectedNativeAccessor = null,
        MethodDefinitionIdentity selectedSourceDefinition = null)
    {
        {
            var visited = new HashSet<TypeNode.Fqn>();
            var frontier = new List<TypeNode.Fqn> { receiverType };
            var candidates = new List<SlotSelection>();
            while (frontier.Count != 0 && candidates.Count == 0)
            {
                var next = new List<TypeNode.Fqn>();
                foreach (var owner in frontier)
                {
                    if (!visited.Add(owner)) continue;
                    if (owner.DeclarationAssembly == null && index.Members.TryGetValue(owner.Name, out var members))
                        candidates.AddRange(members
                            .Where(m => selectedDefinition != null ? m.LocalDefinition == selectedDefinition
                                : selectedId != null ? m.DeclarationId == selectedId || m.SourceDeclarationId == selectedId
                                : selectedNativeAccessor is { } accessor && m.NativeAccessors?.Contains(accessor) == true)
                            .Select(member => new SlotSelection(owner, member)));
                    else if ((owner.DeclarationAssembly != null || !index.Bases.ContainsKey(owner.Name))
                        && selectedDefinition == null && selectedId != null && TryReferenceSlot(owner, out var referencedOwner, out var referencedSlot))
                        candidates.Add(new(referencedOwner, referencedSlot));
                    // This is an implementation capability, not an interface inheritance edge.
                    // A value stored through the public carrier can still use a producer-only slot
                    // of its selected local source declaration (e.g. after lifting a lexical this).
                    if (owner.DeclarationAssembly == null && index.PrivateMembers.TryGetValue(owner.Name, out var privateMembers))
                        candidates.AddRange(privateMembers.Where(member => member.Access.Selects(selectedId, selectedSourceDefinition))
                            .Select(member => new SlotSelection(member.Access.AccessOwner, member.Slot, PrivateAccess: true)));
                    if (owner.DeclarationAssembly == null && index.Bases.TryGetValue(owner.Name, out var parents)) next.AddRange(parents);
                    else if (refs.TryReferenceTypeShape(owner, out _, out _, out var baseType, out var interfaces))
                    {
                        if (baseType != null) next.Add(baseType);
                        next.AddRange(interfaces);
                    }
                }
                frontier = next;
            }
            // Duplicate roots may describe the same physical slot. Coalesce only a structurally identical CLR
            // descriptor. TypeNode.ToString() is not an identity for nested generic arguments, and a MethodDef's
            // return participates in its signature, so either shortcut could hide a genuinely ambiguous slot here.
            for (var i = candidates.Count - 1; i >= 0; i--)
                if (candidates.Take(i).Any(existing => existing.Owner == candidates[i].Owner
                        && SamePhysicalSlot(existing.Slot, candidates[i].Slot)))
                    candidates.RemoveAt(i);
            if (candidates.Count > 1)
                throw new InvalidOperationException($"bir2cir: existential receiver call '{receiverType.Name}.{sourceMethod}' "
                    + $"reaches {candidates.Count} distinct slots of its selected declaration");
            if (candidates.Count == 1)
            {
                ValidateSlotShape(candidates[0], sourceMethod, accessorKind, pc, ga);
                return candidates[0];
            }
        }
        bool TryReferenceSlot(TypeNode.Fqn referencedReceiver, out TypeNode.Fqn declaringOwner, out Member slot)
        {
            declaringOwner = null;
            slot = null;
            if (!refs.TryReferenceExistentialDeclaration(referencedReceiver, out var sourceOwner)) return false;
            var semanticOwner = authoredOwner != null
                && (SameReferenceDeclaration(authoredOwner, sourceOwner, refs)
                    || refs.TryReferenceExistentialCarrier(authoredOwner, out var authoredCarrier)
                        && SameReferenceDeclaration(authoredCarrier, referencedReceiver, refs))
                ? sourceOwner with { Args = authoredOwner.Args } : sourceOwner;
            // Splicing can retain a base member's declaration identity while projecting its receiver owner.
            // That selected declaration, not the receiver classifier, owns the existential slot.
            if ((selectedSourceOwner ?? refs.SelectedReferenceMemberOwner(selectedId)) is { } selectedOwner)
                semanticOwner = selectedOwner;
            if (selectedId != null && refs.TryStarProjectionMember(semanticOwner, accessorKind, ga, pc, selectedId, null,
                    out var erasedOwner, out var erasedMethod, out var erasedSignature, out _,
                    out var erasedResult, out var selection)
                && IsReachableReferenceCarrier(referencedReceiver, erasedOwner, refs))
            {
                declaringOwner = erasedOwner;
                slot = new Member(erasedMethod, sourceMethod, accessorKind,
                    erasedSignature.Select(SignatureValueTypes.Of).ToArray(), erasedResult, ga, selection.Slot,
                    SignatureParameters: erasedSignature);
                return true;
            }
            // A non-generic base has no carrier of its own. Its declaration
            // can still have a published slot on the receiver's carrier.
            if (selectedId != null && !SameReferenceDeclaration(semanticOwner, sourceOwner, refs) &&
                refs.TryInheritedStarSlot(referencedReceiver, selectedId, ga, pc, out declaringOwner, out var inherited, out _))
            {
                // A referenced existential slot is physical-only: its published id is its declaration identity.
                slot = new Member(inherited.Name, sourceMethod, accessorKind, inherited.ParamTypeNodes,
                    refs.ProjectedInvocationResult(inherited), ga, inherited.DeclarationId ?? inherited.PublishedPhysicalId
                        ?? throw new InvalidOperationException($"bir2cir: existential slot '{declaringOwner.Name}.{inherited.Name}' has no published identity"),
                    SignatureParameters: inherited.SignatureParameters);
                return true;
            }
            return false;
        }

        if (selectedId == null && selectedDefinition == null && selectedNativeAccessor == null)
            throw new InvalidOperationException($"bir2cir: existential receiver call '{receiverType.Name}.{sourceMethod}' has no selected declaration");
        return null;
    }

    static bool SamePhysicalSlot(Member left, Member right) =>
        left.LocalDefinition != null || right.LocalDefinition != null ? left.LocalDefinition == right.LocalDefinition
        : left.Name == right.Name
        && left.GenericArity == right.GenericArity
        && Equals(left.Return, right.Return)
        && left.Parameters.SequenceEqual(right.Parameters)
        && (left.SignatureParameters ?? left.Parameters).SequenceEqual(right.SignatureParameters ?? right.Parameters);

    static bool SameReferenceDeclaration(TypeNode.Fqn left, TypeNode.Fqn right, ReferenceMetadataIndex refs)
    {
        if (left.DeclarationAssembly == null && right.DeclarationAssembly == null) return left.Name == right.Name;
        return ClrMemberResolution.ResolveOwnerType(left, refs) is { } definition
            && definition == ClrMemberResolution.ResolveOwnerType(right, refs);
    }

    static bool IsReachableReferenceCarrier(TypeNode.Fqn receiver, TypeNode.Fqn declaration, ReferenceMetadataIndex refs)
    {
        var pending = new Stack<TypeNode.Fqn>();
        var seen = new HashSet<TypeNode.Fqn>();
        pending.Push(receiver);
        while (pending.Count != 0)
        {
            var current = pending.Pop();
            if (!seen.Add(current)) continue;
            if (SameReferenceDeclaration(current, declaration, refs)) return true;
            if (!refs.TryReferenceTypeShape(current, out _, out _, out var baseType, out var interfaces)) continue;
            if (baseType != null) pending.Push(baseType);
            foreach (var inherited in interfaces) pending.Push(inherited);
        }
        return false;
    }

}
