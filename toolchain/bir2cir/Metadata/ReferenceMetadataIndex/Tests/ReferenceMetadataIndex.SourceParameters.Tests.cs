using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Toolchain;

sealed partial class ReferenceMetadataIndex
{
    internal static ReferenceMetadataIndex SourceCaptureTestIndex()
    {
        var metadata = new ReferenceDotKtMetadata();
        metadata.Declare("external.Frame`3", arity: 3, kotlin: true, sourceName: "external.Frame",
            frame: new NullableRepresentationFrame(2, new[] { 0 }, new[] { 0, 2, 1 }),
            typeParameters: new[] {
                new BirTypeParameter { Name = "O", Variance = "out" },
                new BirTypeParameter { Name = "NO", Variance = "out" },
                new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { new TypeNode.Tv("type", 0) },
                    SpecialConstraints = new[] { "class" } },
            });
        metadata.Declare("external.Invariant`1", arity: 1, kotlin: true, sourceName: "external.Invariant",
            typeParameters: new[] { new BirTypeParameter { Name = "T" } });
        ReferenceMetadataIndex Create() => new(new List<ReferenceAssembly> {
            new("source-parameters.dll", "source-parameters", "1", metadata),
        }, ManagedReferenceCatalog.Create(Array.Empty<string>(), "bir2cir"));
        var index = Create();
        // external.Frame is a two-parameter Kotlin source spelling of the three-slot TypeDef external.Frame`3.
        var frameOwner = new TypeNode.Fqn("external.Frame", [new TypeNode.Star(), new TypeNode.Star()]);
        var first = index.OwnerTypeParametersInPhysicalFrame(frameOwner);
        if (first.Count != 3 || first[0].Variance.Value != "out"
            || first[2].Constraints.Value.Single() != new TypeNode.Tv("type", 0)
            || first[2].SpecialConstraints.Value.Single() != "class"
            || !ReferenceEquals(first, index.OwnerTypeParametersInPhysicalFrame(frameOwner))
            || ReferenceEquals(first, Create().OwnerTypeParametersInPhysicalFrame(frameOwner))
            || index.OwnerTypeParametersInPhysicalFrame(new TypeNode.Fqn("external.Missing")) != null)
            throw new InvalidOperationException("Typed reference parameters lost facts or index-local cache ownership");
        var selected = index.OwnerTypeParamDeclarations(frameOwner);
        selected[2].Constraints.Value[0] = new TypeNode.Fqn("changed");
        selected[0].Name = "changed";
        if (first[0].Name.Value != "O" || first[2].Constraints.Value[0] != new TypeNode.Tv("type", 0)
            || index.OwnerTypeParamDeclarations(new TypeNode.Fqn("external.Invariant", [new TypeNode.Star()]))[0].Constraints.IsPresent)
            throw new InvalidOperationException("Selected reference parameter results alias the read-only catalog or invent absent bounds");
        return index;
    }
}
