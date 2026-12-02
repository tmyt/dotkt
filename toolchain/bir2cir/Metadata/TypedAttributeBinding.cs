using DotKt.Bir;
using DotKt.Bir.Lowering;

// Applied attributes are owning graph occurrences regardless of their carrier
// (assembly, return, declaration, or parameter). Saved executable payloads are
// metadata, not further live declarations for this physical binding pass.
static partial class TypedAttributeBinding
{
    internal static void PreserveDeclaredMethodMetadata(BirFileDeclaration root)
    {
        Visit(root, attribute => {
            if (attribute.Attr.OrDefault() is not TypeNode.Fqn { Name: "kotlin.clr.ClrRetainMethodMetadata" }) return;
            if (attribute.Args.OrDefault() is not [BirConstant signature,
                    BirClassReference { Type.Value: TypeNode.Fqn owner }])
                throw new InvalidOperationException("Missing declared method metadata dependency");

            attribute.Attr = new TypeNode.Fqn("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute");
            attribute.AttrAssembly = "System.Runtime";
            attribute.AttrExternal = true;
            attribute.ArgTypes = new TypeNode[] { new TypeNode.Fqn("System.String"), new TypeNode.Fqn("System.Type") };
            // Bind the open TypeDef before generic rendering can substitute
            // the Kotlin classifier. Exact external constructor binding is
            // performed with the rest of the applied attributes.
            attribute.Args = new IBirAttributeValue[] { signature,
                new BirClassReference { Type = new TypeNode.Fqn(owner.Name), DefinitionToken = true } };
        });
    }

    internal static void Apply(IReadOnlySet<string> localTypes, BirFileDeclaration root, ReferenceMetadataIndex references, string file)
    {
        AttrExternalNormalize.Apply(root);
        ClrMemberResolution.ResolveAttributeCtors(localTypes, root, references, file);
    }

    internal static void Visit(BirGraphValue root, Action<BirAttribute> visit)
    {
        if (root is null or IBirExecutablePayload) return;
        if (root is BirAttribute attribute) visit(attribute);
        root.VisitChildren(child => Visit(child, visit));
    }
}
