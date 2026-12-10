using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Applied attributes are owning graph occurrences regardless of their carrier
// (assembly, return, declaration, or parameter). Saved executable payloads are
// metadata, not further live declarations for this physical binding pass.
static partial class TypedAttributeBinding
{
    // A named CLR class-token operand uses KClass in the imported Kotlin
    // surface. Translate that selected vocabulary before the value pipeline
    // erases KClass<*> to Object; its eventual value type is not a slot key.
    internal static void ProjectImportedNamedTypeOperands(BirFileDeclaration root, ReferenceMetadataIndex references)
    {
        TypeNode ClassToken(TypeNode type) => type switch {
            TypeNode.Array { Rank: 1, SzArray: true } array when ClassToken(array.Elem) is { } element =>
                new TypeNode.Array(element),
            TypeNode.Fqn { Name: "kotlin.reflect.KClass" or "kotlin.reflect.KClass`1", Args.Length: 1 } classifier
                when references.TrySelectStdlibType(classifier) != null ||
                    (classifier.Assembly == null && references.OwnsStdlibRuntimeDeclaration("kotlin.reflect.KClass") &&
                     (classifier.KotlinAssembly == null ||
                      DotKt.Toolchain.ManagedReferenceCatalog.PhysicalAssemblyName(classifier.KotlinAssembly) ==
                          DotKt.Toolchain.ManagedReferenceCatalog.StdlibAssemblyName(metadataBuild: false))) =>
                new TypeNode.Fqn("System.Type"),
            _ => null,
        };
        Visit(root, attribute => {
            if (!attribute.AttrClr.OrDefault()) return;
            foreach (var named in attribute.NamedArgs.OrEmpty())
                if (ClassToken(named.Type.OrDefault()) is { } token) named.Type = token;
        });
    }

    internal static void PreserveDeclaredMethodMetadata(BirFileDeclaration root)
    {
        Visit(root, attribute => {
            if (attribute.Attr.OrDefault() is not TypeNode.Fqn { Name: "kotlin.clr.ClrRetainMethodMetadata" }) return;
            if (attribute.Args.OrDefault() is not [BirConstant signature,
                    BirClassReference { Type.Value: TypeNode.Fqn owner }])
                throw new InvalidOperationException("Missing declared method metadata dependency");

            attribute.Attr = new TypeNode.Fqn("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute");
            attribute.AttrAssembly = "System.Runtime";
            attribute.AttrClr = default;
            attribute.AttrExternal = true;
            attribute.ConstructorDeclarationId = default;
            attribute.ConstructorNativeKey = default;
            attribute.LocalCtorIndex = default;
            attribute.MemberRef = default;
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
        ClrMemberResolution.ResolveAttributeCtors(localTypes, root, references, file);
        Visit(root, attribute => {
            if (attribute.Attr.OrDefault() is not TypeNode.Fqn { KotlinAssembly: not null } owner) return;
            // The semantic scope is used by binding, not by the emitter. If a
            // constructor was selected, its exact owner is the linking fact.
            var constructor = attribute.MemberRef.OrDefault();
            if (constructor?.DeclaringType.OrDefault() is TypeNode.Fqn declaringType)
                attribute.Attr = declaringType with { Assembly = constructor.Assembly.Value };
            else
            {
                var definition = references.ResolveSelectedType(owner);
                attribute.Attr = ReferenceMetadataIndex.ClrDefinitionType(definition) with {
                    Args = owner.Args,
                    Assembly = references.LinkAssemblyName(definition.Assembly.GetName().Name),
                };
            }
        });
    }

    internal static void Visit(BirGraphValue root, Action<BirAttribute> visit)
    {
        if (root is null or IBirExecutablePayload) return;
        if (root is BirAttribute attribute) visit(attribute);
        root.VisitChildren(child => Visit(child, visit));
    }
}
