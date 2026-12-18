using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    internal static IBirExpression BindReferenceContractSource(IBirExpression call, SourceReferenceContract contract,
        IReadOnlyList<TypeNode> arguments, bool propertyCall, string sourcePropertyName, string accessorKind,
        ReferenceMetadataIndex refs, Action<BirGraphValue> retainMethodSelection = null)
    {
        if (arguments == null) throw new InvalidOperationException("Managed-reference call has no selected owner frame");
        var owner = (TypeNode.Fqn)SubstituteDeclarationTypeArguments(
            contract.Owner, arguments, Array.Empty<TypeNode>());
        BirMemberReference Close(BirMemberReference reference) => reference with {
            DeclaringType = ((TypeNode.Fqn)reference.DeclaringType.Value) with {
                Args = owner.Args.Select(BirGraphValue.CopyType).ToArray(),
            },
        };
        if (call is BirCallInstance instance)
        {
            // All arguments are evaluated before the static invoker checks its
            // receiver. Managed locations remain native arguments throughout.
            var invoker = BirCallConversion.MoveInstanceToStatic(instance);
            invoker.Args = new[] { instance.Recv.Value }.Concat(instance.Args.Value).ToArray();
            call = invoker;
        }
        // A factory already has the receiver as its first argument.
        if (call is BirCallStatic replacement)
        {
            var signature = contract.ImportedInvoker is { } imported
                ? imported.ParameterTypes.Value.Select(BirGraphValue.CopyType).ToArray()
                : new[] { (TypeNode)new TypeNode.Fqn("System.Object") }
                    .Concat(contract.Slot.Params.Value.Select(parameter => BirGraphValue.CopyType(parameter.Type.Value))).ToArray();
            replacement.Target = BirStaticTarget.Lowered(BirGraphValue.CopyType(owner), calleeOwner: BirGraphValue.CopyType(owner));
            replacement.Method = contract.Invoke;
            replacement.LocalMethodDefinition = contract.LocalInvoker;
            if (contract.ImportedInvoker is { } invoker) replacement.Target = replacement.Target.Bound(Close(invoker));
            replacement.Sig = signature;
            replacement.CalleeParams = signature.Select(BirGraphValue.CopyType).ToArray();
            retainMethodSelection?.Invoke(replacement);
            return AlignCallResultSource(replacement, SubstituteMethodTypeArguments(contract.Slot.Ret.OrDefault(),
                replacement.TypeArgs.OrEmpty()), refs, protectExactCast: true);
        }
        if (call is BirNewBoundDelegate bound)
        {
            bound.OwnerType = BirGraphValue.CopyType(owner);
            bound.Recv = OptionalField<IBirExpression>.Of(new BirCast {
                Type = BirGraphValue.CopyType(owner), E = OptionalField<IBirExpression>.Of(bound.Recv.Value),
                _exactBridgeCast = true,
            });
            bound.Method = contract.Slot.Name;
            bound.LocalMethodDefinition = contract.LocalInvoker == null ? null : RuntimeMethodDefinitions.IdentityOf(contract.Slot);
            if (contract.ImportedSlot is { } slot) bound.MemberRef = Close(slot);
            bound.Sig = contract.ImportedSlot is { } imported
                ? imported.ParameterTypes.Value.Select(BirGraphValue.CopyType).ToArray()
                : contract.Slot.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray();
            bound.CalleeParams = bound.Sig.Value.Select(BirGraphValue.CopyType).ToArray();
            bound.Virtual = true;
            bound.MemberOwnerTypeParams = default;
            bound.MemberVisibility = default;
            MarkPhysicalPropertyCallSource(bound, propertyCall, sourcePropertyName, accessorKind, contract.Slot.DeclarationId.OrDefault());
            bound.CalleeOwner = BirGraphValue.CopyType(owner);
            retainMethodSelection?.Invoke(bound);
            return bound;
        }
        throw new InvalidOperationException("Reference contract binding requires an owning invocation or bound delegate");
    }
}
