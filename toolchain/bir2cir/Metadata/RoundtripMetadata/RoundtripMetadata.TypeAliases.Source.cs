using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    // Neither source typealiases nor pre-plugin callable signatures describe CLR storage.
    internal static void FreezeSourceDeclarations(BirFileDeclaration file, IReadOnlySet<string> nativeImports = null)
    {
        var aliases = file.TypeAliases.OrEmpty();
        var callables = file.SourceCallables.OrEmpty();
        var annotations = file.DeclarationAnnotations.OrEmpty();
        if (file.KotlinMetadata.IsPresent || aliases.Length != 0 || callables.Length != 0 || annotations.Length != 0)
        {
            var attributes = file.AssemblyAttrs.OrEmpty().ToList();
            void Add(string name, byte[] payload) => attributes.Add(PlacementCarrier(name, payload));
            if (file.KotlinMetadata.IsPresent)
                Add(CompilerCarrierCatalog.KotlinMetadata, Convert.FromBase64String(file.KotlinMetadata.Value));
            foreach (var alias in aliases)
                Add(AKTypeAlias, BirCarrier.EncodeBody(BirCarrier.MessagePackV1, alias,
                    SourceMetadataJson.Write, SourceMetadataMessagePack.Write));
            foreach (var callable in callables)
                Add(AKSourceCallable, BirCarrier.EncodeBody(BirCarrier.MessagePackV1, callable,
                    SourceMetadataJson.Write, SourceMetadataMessagePack.Write));
            foreach (var declaration in annotations)
            {
                var remaining = declaration;
                if (declaration.DeclarationId is { } id && nativeImports?.Contains(id) == true)
                {
                    // ImplMap and MethodImpl flags own the import settings once the exact declaration has been bound.
                    var sites = declaration.Sites.Select(site => site.Site == "declaration"
                        ? site with { Annotations = WithoutNativeImport(site.Annotations) } : site)
                        .Where(site => site.Annotations.Length != 0 || site.NativeOrder != null).ToArray();
                    if (sites.Length == 0) continue;
                    remaining = declaration with { Sites = sites };
                }
                Add(AKSourceAnnotations, BirCarrier.EncodeBody(BirCarrier.MessagePackV1, remaining,
                    SourceMetadataJson.Write, SourceMetadataMessagePack.Write));
            }
            if (attributes.Count != file.AssemblyAttrs.OrEmpty().Length) file.AssemblyAttrs = attributes.ToArray();
        }
        file.TypeAliases = default;
        file.KotlinMetadata = default;
        file.SourceCallables = default;
        file.DeclarationAnnotations = default;
    }

    static SourceAnnotation[] WithoutNativeImport(SourceAnnotation[] annotations) => annotations.Where(annotation =>
        annotation.Classifier is not { PackageName: "System.Runtime.InteropServices", OwnerPath.Length: 0,
            Name: "DllImportAttribute" }).ToArray();
}
