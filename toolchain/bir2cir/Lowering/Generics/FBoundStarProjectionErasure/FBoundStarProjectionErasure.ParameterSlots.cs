using DotKt.Bir;

static partial class FBoundStarProjectionErasure
{
    // A source Kotlin method consumes an erased generic view, not proof of one CLR construction.
    // Constructors, property accessors, generated linkage methods and native overrides retain their contracts.
    static bool OrdinaryKotlinParameterPolicy(bool generatedMethod, bool generatedOwner, bool aliasOwner, bool intrinsic,
        IEnumerable<TypeNode.Fqn> overrideOwners, Func<string, bool?> localAlias, ReferenceMetadataIndex refs)
    {
        if (generatedMethod || generatedOwner || aliasOwner || intrinsic) return false;
        foreach (var owner in overrideOwners)
        {
            if (owner == null) continue;
            // Only an unscoped owner can be a local declaration; a referenced owner is read in its own assembly.
            if (owner.DeclarationAssembly == null && localAlias(owner.Name) is { } alias)
            {
                if (alias) return false;
            }
            else if (!refs.HasDotKtOwner(owner) || refs.TryResolveClrOwner(owner, out _, out _)) return false;
        }
        return true;
    }

}
