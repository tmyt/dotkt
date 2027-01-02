using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    // These declaration-only edits run before CGI can append callable adapters.
    // They preserve the exact continuing method/type vectors and signatures.
    internal static void ApplyDeclarationBindings(BirFileDeclaration document,
        ReferenceMetadataIndex refs, IReadOnlySet<string> localTypes)
    {
        localTypes = localTypes ?? new HashSet<string>();
        ValidatePhysicalBaseClasses(document, refs);
        ResolveExternalClassOverrides(document, refs);
        ResolveExternalBaseMethodImpls(refs, document, localTypes);
    }

    static void ValidatePhysicalBaseClasses(BirFileDeclaration document, ReferenceMetadataIndex refs)
    {
        foreach (var declaration in document.Types.OrEmpty())
        {
            // A Kotlin base may be open in the source vocabulary but alias a
            // sealed TypeDef. Check the selected physical base independently
            // of how (or whether) a constructor delegates to it.
            if (declaration.Base.OrDefault() is not TypeNode.Fqn { DeclarationAssembly: not null } baseType
                || refs.PhysicalTypeForProof(baseType) is not { IsSealed: true } definition)
                continue;

            var position = (declaration as BirClassDefinition)?.Pos.OrDefault();
            throw new BirLoweringException("DOTKTBASE001", position?.F.OrDefault(), position?.L.OrDefault() ?? 0,
                position?.C.OrDefault() ?? 0,
                $"'{declaration.Name.OrDefault()}' cannot inherit from sealed CLR type '{definition.FullName}'");
        }
    }
}
