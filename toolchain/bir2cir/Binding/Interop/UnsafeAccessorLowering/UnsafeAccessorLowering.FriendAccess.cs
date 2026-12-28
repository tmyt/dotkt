using DotKt.Bir;
using DotKt.Bir.Lowering;
using AccessorKind = TargetRuntimeCapabilities.AccessorKind;

static partial class UnsafeAccessorLowering
{
    sealed partial class SourceAccessContext
    {
        internal void CheckSupertype(SourceHost caller, TypeNode type) => CheckArgument(caller, type);

        // Projected calls bypass Kotlin visibility rewriting. Check the CLR
        // construction, not result hints or open declaration signatures.
        internal void CheckProjectedOperand(SourceHost caller, BirGraphValue node)
        {
            var owner = node switch
            {
                BirNewClr n => n.Type.OrDefault(),
                BirNativeStatic n => n.Type.OrDefault(),
                BirNativeInstance n => n.Type.OrDefault(),
                BirGenericStatic n => n.Type.OrDefault(),
                BirGenericInstance n => n.Type.OrDefault(),
                BirNewClosure n => n.ClosureType.OrDefault(),
                BirNewDelegate n => n.CalleeOwner.OrDefault(),
                BirBoundClrDelegate n => n.Type.OrDefault(),
                BirClrStaticDelegate n => n.Type.OrDefault(),
                _ => null,
            };
            if (owner != null)
                CheckConstruction(caller, owner, node.ApplicationTypeArguments.OrDefault());
            if (node is BirNewDelegate or BirNewClosure or BirNewBoundDelegate or BirBoundClrDelegate or BirClrStaticDelegate
                && node.FunctionTypeStamp is TypeNode.Fn { Suspend: false } function)
                foreach (var slot in BirTypeLowering.DelegateTypeArguments(function)) CheckArgument(caller, slot);
        }

        // The CLR checks the constructed operands even when the selected
        // member and its unconstructed owner are both public. Moving the call
        // to a generic accessor would require the same inaccessible argument.
        internal void CheckConstruction(SourceHost caller, TypeNode owner, TypeNode[] methodArguments = null)
        {
            if (owner is TypeNode.Fqn { Args: { Length: > 0 } arguments })
                foreach (var argument in arguments) CheckArgument(caller, argument);
            if (methodArguments != null)
                foreach (var argument in methodArguments) CheckArgument(caller, argument);
        }

        void CheckArgument(SourceHost caller, TypeNode type)
        {
            switch (type)
            {
                case TypeNode.Fqn name:
                    if (name.DeclarationAssembly != null && References?.FindSelectedType(name) is { } declaration
                        && NeedsReferencedTypeAccess(caller, declaration)
                        && _family.AllowsReferencedType(caller, declaration, friend: true))
                        throw MissingGrant(declaration);
                    CheckConstruction(caller, name);
                    break;
                case TypeNode.Array array: CheckArgument(caller, array.Elem); break;
                case TypeNode.Nullable nullable: CheckArgument(caller, nullable.Of); break;
                case TypeNode.Oblivious oblivious: CheckArgument(caller, oblivious.Of); break;
                case TypeNode.Projection projection: CheckArgument(caller, projection.Of); break;
                case TypeNode.Mod modifier: CheckArgument(caller, modifier.Of); break;
                case TypeNode.Fn function:
                    foreach (var parameter in function.DelegateParams) CheckArgument(caller, parameter);
                    CheckArgument(caller, function.Ret);
                    break;
            }
        }

        internal void CheckAccessor(SourceHost caller, TypeNode.Fqn owner, AccessorKind kind, bool named)
        {
            if (owner.DeclarationAssembly == null || References == null ||
                References.RuntimeCapabilities.SupportsGenericUnsafeAccessor(kind, named)) return;
            if (References.FindSelectedType(owner) is { } declaration &&
                References.DescribeTypeDef(declaration) is { KotlinAbi: true, ClrAlias: null } &&
                !References.GrantsInternals(declaration.Assembly) && _family.AllowsReferencedType(caller, declaration, friend: true))
                throw MissingGrant(declaration);
        }

        BirLoweringException MissingGrant(Type declaration)
        {
            var consumer = References.OutputAssemblyName ?? "the output assembly name";
            return new BirLoweringException("DOTKTFRIEND001", null, 0, 0,
                $"Generic access to '{declaration.FullName}' requires CLR friendship. Add " +
                $"<InternalsVisibleTo Include=\"{consumer}\" /> to the '{declaration.Assembly.GetName().Name}' project " +
                "and rebuild it. On the Kotlin consumer, keep KotlinFriend=\"true\" on the ProjectReference " +
                "(or -Xfriend-paths when invoking the compiler directly).");
        }
    }
}
