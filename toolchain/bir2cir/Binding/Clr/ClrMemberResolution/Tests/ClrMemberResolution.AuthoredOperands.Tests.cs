using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    // A stdlib-compiling universe whose source declares the named Kotlin
    // failures, each with a no-argument and a `String?` constructor row. A
    // compiler-authored failure construction selects one of those rows.
    internal static ReferenceMetadataIndex RuntimeFailureFixture(IReadOnlyList<string> references, params string[] failures)
    {
        var refs = ReferenceMetadataIndex.Build(references.ToArray(), metadataBuild: true);
        var message = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.String"));
        refs.CaptureCompilerRuntimeDeclarations([new BirFileDeclaration { Types = failures.Select(name =>
            (IBirTypeDeclaration)new BirClassDefinition { Kind = "class", Name = name, Ctors = new[] {
                new BirConstructor { DeclarationId = name + ":<init>()", Params = Array.Empty<BirParameter>() },
                new BirConstructor { DeclarationId = name + ":<init>(message)",
                    Params = new[] { new BirParameter { Name = "message", Type = message } } },
            } }).ToArray() }]);
        return refs;
    }
}

sealed partial class ReferenceMetadataIndex
{
    // The stdlib's primitive aliases, for core-only fixtures whose authored
    // operands name Kotlin primitives and select on their CLR types.
    internal static void AddPrimitiveTestAliases(ReferenceMetadataIndex index)
    {
        foreach (var (kotlin, clr) in new[] {
            ("kotlin.Boolean", "System.Boolean"), ("kotlin.Int", "System.Int32"), ("kotlin.Long", "System.Int64"),
            ("kotlin.Double", "System.Double"), ("kotlin.Float", "System.Single"), ("kotlin.Char", "System.Char"),
        })
        {
            index._ownerAlias[kotlin] = clr;
            index._ownerAliasKind[kotlin] = "struct";
        }
        index._ownerAlias["kotlin.String"] = "System.String";
        index._ownerAliasKind["kotlin.String"] = "class";
    }
}
