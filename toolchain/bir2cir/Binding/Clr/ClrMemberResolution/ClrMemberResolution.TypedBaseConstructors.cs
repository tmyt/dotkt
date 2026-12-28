using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    // Delegation names the selected OPEN constructor signature, independently of
    // the derived class's use-site type arguments. Preserve that declaration in
    // the reference; close only the delegate slots its actual arguments fill.
    internal static void ResolveBaseConstructors(BirFileDeclaration root, ReferenceMetadataIndex refs,
        IReadOnlySet<string> localTypes, bool metadataBuild = false)
    {
        foreach (var type in root.Types.OrEmpty())
        {
            if (type.Base.OrDefault() is not TypeNode.Fqn baseFqn
                || baseFqn.DeclarationAssembly == null && localTypes.Contains(baseFqn.Name)) continue;
            Type open = null;
            foreach (var ctor in type.Ctors.OrEmpty())
            {
                if (ctor.ThisArgs.HasValue || !ctor.BaseArgs.HasValue
                    || ctor.BaseCtorRef.HasValue && !ctor.DelegationDeclarationId.HasValue && !ctor.DelegationNativeKey.HasValue) continue;
                open ??= ResolveOwnerType(baseFqn, refs) ?? throw new InvalidOperationException(
                    $"bir2cir: base constructor of '{type.Name.OrDefault()}' has no declaring type '{baseFqn.Name}'");
                var arguments = ctor.BaseArgs.Value;
                var signature = ctor.DelegationSig.OrEmpty().Where(slot => slot != null).ToList();
                if (signature.Count != arguments.Length)
                    throw new InvalidOperationException($"bir2cir: constructor delegation to '{baseFqn.Name}' carries "
                        + $"{arguments.Length} arguments but {signature.Count} signature slots");
                ConstructorInfo winner;
                if (ctor.DelegationDeclarationId.HasValue)
                {
                    const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
                    winner = refs.SelectConstructorDeclaration(open.GetConstructors(flags), ctor.DelegationDeclarationId.Value);
                    // Validate the selected declaration, not the set of potential targets.
                    if (winner.GetParameters().Length != signature.Count)
                        throw new InvalidOperationException($"bir2cir: selected constructor of '{baseFqn.Name}' has an incompatible arity "
                            + $"for the delegation's {signature.Count} signature slots");
                }
                else if (ctor.DelegationNativeKey.HasValue)
                    winner = refs.SelectedNativeConstructor(open, ctor.DelegationNativeKey.Value);
                else
                    throw new InvalidOperationException($"bir2cir: constructor delegation of '{type.Name.OrDefault()}' to "
                        + $"'{baseFqn.Name}' ({DescArgs(signature)}) carries no selected constructor");
                var reference = metadataBuild ? ClrMemberReferences.MetadataDeclaration(refs, winner,
                    new TypeNode.Fqn(winner.DeclaringType.FullName, baseFqn.Args))
                    : MemberRefOf(localTypes, refs, winner, MemberRefNode.Kinds.Ctor, open, baseFqn.Args);
                ctor.BaseCtorRef = BirMemberReference.FromPhysical(reference);
                ctor.SelectedBaseConstructor = winner;
                // The same selected signature supplies the callback slots.
                // Close its owner frame without reading the parameter types again.
                var ownerArguments = ((TypeNode.Fqn)reference.DeclaringType).Args ?? [];
                for (var index = 0; index < reference.ParameterTypes.Length; index++)
                {
                    var slot = SupertypeGraph.SubstOwnerTvs(reference.ParameterTypes[index], ownerArguments);
                    MarkDelegateSlot((BirGraphValue)arguments[index], slot, refs, localTypes, metadataBuild);
                }
                ctor.DelegationDeclarationId = default;
                ctor.DelegationNativeKey = default;
            }
        }
    }
}
