using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationIdentityBinding
{
    enum ReferencedAction { Skip, MarkIntrinsic, MarkFactory, Bind }
    readonly record struct ReferencedPlan(ReferencedAction Action, string Name = null);

    // Owning calls consume the selected declaration without a signature or
    // overload search at this boundary.
    static ReferencedPlan PlanReferencedBinding(string kind, string id, ReferenceMetadataIndex refs,
        IReadOnlySet<string> localIds, bool coroutineContext, bool factoryMarker, bool deferUnknown)
    {
        if (localIds.Contains(id) || coroutineContext) return new(ReferencedAction.Skip);
        if (!refs.TryDeclarationIdentity(id, out var name, out var owner, out var intrinsic, out _))
        {
            if (deferUnknown) return new(ReferencedAction.Skip);
            throw new InvalidOperationException($"bir2cir: referenced frontend declaration identity '{id}' has no trusted physical binding");
        }
        if (intrinsic != null)
        {
            // kotc lifts static intrinsic references through an ordinary call,
            // which is also where any ABI adaptation belongs.
            if (kind == "newDelegate")
                throw new InvalidOperationException($"bir2cir: selected intrinsic declaration '{id}' requires a callable adapter");
            return new(ReferencedAction.MarkIntrinsic, name);
        }
        if (refs.TryDeclarationArrayFactory(id, out _, out _) && kind == "callStatic" && (!factoryMarker || deferUnknown))
            return new(ReferencedAction.MarkFactory);
        if (deferUnknown && kind is "callInstance" or "constrainedCall"
            && (refs.TryResolveClrOwner(refs.DeclarationOwner(id), out _, out _) || AliasHelperHoist.IsNativeArrayOwner(owner))) return new(ReferencedAction.Skip);
        return new(ReferencedAction.Bind, name);
    }

    internal static BirFileDeclaration BindReferenced(BirFileDeclaration root, ReferenceMetadataIndex refs,
        IReadOnlySet<string> localIds, bool deferUnknown = false, bool preserveForScalarResolution = false)
    {
        BirGraphValue Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return node;
            node.VisitChildSlots(slot => slot.Replace(Walk(slot.Value)));
            if (node is not (BirCallStatic or BirCallInstance or BirConstrainedCall or BirNewDelegate or BirNewBoundDelegate)
                || !node.DeclarationIdentityFact.HasValue) return node;
            var id = node.DeclarationIdentityFact.Value;
            // A compiler-owned physical ID already has a scoped owner. Leave
            // the selected MethodDef to the exact CLR operand binder instead
            // of looking it up in the Kotlin declaration surface.
            var owner = node switch {
                BirCallInstance call => call.OwnerType.OrDefault(),
                BirCallStatic call => call.Owner.OrDefault() ?? call.CalleeOwner.OrDefault() ?? call.OwnerType.OrDefault(),
                BirConstrainedCall call => call.Iface.OrDefault(),
                BirNewDelegate call => call.CalleeOwner.OrDefault(),
                BirNewBoundDelegate call => call.CalleeOwner.OrDefault() ?? call.OwnerType.OrDefault(),
                _ => null,
            };
            if (owner is TypeNode.Fqn scoped && refs.HasPublishedMethodDefinition(scoped, id)) return node;
            var kind = ((BirGraphNode)node).Tag;
            var context = node is BirCallStatic read && SuspendColdLowering.IsCoroutineContextRead(read, refs.SelectedStdlibDeclaration);
            var plan = PlanReferencedBinding(kind, id, refs, localIds, context,
                node is BirCallStatic factory && factory.DeclarationReferencedFactory.HasValue, deferUnknown);
            switch (plan.Action)
            {
                case ReferencedAction.Skip: return node;
                case ReferencedAction.MarkIntrinsic:
                    switch (node) {
                        case BirCallStatic call: call.DeclarationReferencedIntrinsic = true; break;
                        case BirCallInstance call: call.DeclarationReferencedIntrinsic = true; break;
                        case BirConstrainedCall call: call.DeclarationReferencedIntrinsic = true; break;
                        case BirNewBoundDelegate call: call.DeclarationReferencedIntrinsic = true; break;
                    }
                    return node;
                case ReferencedAction.MarkFactory:
                    ((BirCallStatic)node).DeclarationReferencedFactory = true;
                    return node;
            }
            var consumeIdentity = !deferUnknown && !preserveForScalarResolution;
            if (node is (BirCallStatic or BirCallInstance or BirConstrainedCall or BirNewDelegate or BirNewBoundDelegate) && node.ApplicationTypeArguments.OrEmpty().Length != 0)
                node.SelectedGenericCallable = id;
            switch (node)
            {
                case BirCallStatic call:
                    var selectedOwner = refs.SelectedReferenceMemberOwner(id);
                    call.Method = plan.Name; call.Target = call.Target.WithOwner(selectedOwner).WithCalleeOwner(selectedOwner);
                    call.Prop = default; call.DeclarationReferencedFactory = default;
                    if (consumeIdentity) call.Target = call.Target.ConsumeDeclaration();
                    break;
                case BirCallInstance call:
                    call.Method = plan.Name; call.Prop = default;
                    if (consumeIdentity) call.Target = call.Target.ConsumeDeclaration();
                    break;
                case BirConstrainedCall call:
                    call.Method = plan.Name; call.Prop = default;
                    // Keep the key until the exact reference binder installs the operand.
                    break;
                case BirNewDelegate call:
                    call.Method = plan.Name; call.CalleeOwner = refs.SelectedReferenceMemberOwner(id);
                    if (consumeIdentity) call.DeclarationId = default;
                    break;
                case BirNewBoundDelegate call:
                    call.Method = plan.Name;
                    if (consumeIdentity) call.DeclarationId = default;
                    break;
            }
            return node;
        }
        Walk(root);
        return root;
    }

}
