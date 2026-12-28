using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Toolchain;

sealed partial class ReferenceMetadataIndex
{
    // Real TypeDefs give the scoped owners a definition; their Kotlin facts are declared below.
    interface SourceCaptureFrame<O, NO, T> where T : class, O { }
    interface SourceCaptureInvariant<T> { }

    internal const string SourceCaptureReference = "bir2cir";

    internal static ReferenceMetadataIndex SourceCaptureTestIndex()
    {
        var frameType = typeof(SourceCaptureFrame<,,>).FullName;
        var invariantType = typeof(SourceCaptureInvariant<>).FullName;
        ReferenceMetadataIndex Create()
        {
            var created = Build(new[] { typeof(object).Assembly.Location, typeof(ReferenceMetadataIndex).Assembly.Location });
            var metadata = created._snapshot.AssembliesByName[SourceCaptureReference].DotKt;
            metadata.Declare(frameType, arity: 3, kotlin: true, sourceName: "external.Frame",
                frame: new NullableRepresentationFrame(2, new[] { 0 }, new[] { 0, 2, 1 }),
                typeParameters: new[] {
                    new BirTypeParameter { Name = "O", Variance = "out" },
                    new BirTypeParameter { Name = "NO", Variance = "out" },
                    new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { new TypeNode.Tv("type", 0) },
                        SpecialConstraints = new[] { "class" } },
                });
            metadata.Declare(invariantType, arity: 1, kotlin: true, sourceName: "external.Invariant",
                typeParameters: new[] { new BirTypeParameter { Name = "T" } });
            return created.ReindexFixtureReference(SourceCaptureReference);
        }
        var index = Create();
        // external.Frame is a two-parameter Kotlin source spelling of the three-slot TypeDef external.Frame`3.
        var frameOwner = new TypeNode.Fqn("external.Frame", [new TypeNode.Star(), new TypeNode.Star()]) { KotlinAssembly = SourceCaptureReference };
        var first = index.OwnerTypeParametersInPhysicalFrame(frameOwner);
        if (first.Count != 3 || first[0].Variance.Value != "out"
            || first[2].Constraints.Value.Single() != new TypeNode.Tv("type", 0)
            || first[2].SpecialConstraints.Value.Single() != "class"
            || !ReferenceEquals(first, index.OwnerTypeParametersInPhysicalFrame(frameOwner))
            || Create() is var other && ReferenceEquals(first, other.OwnerTypeParametersInPhysicalFrame(frameOwner))
            || index.OwnerTypeParametersInPhysicalFrame(new TypeNode.Fqn("external.Missing")) != null)
            throw new InvalidOperationException("Typed reference parameters lost facts or index-local cache ownership");
        if (index.SourceOwnerParameters(new TypeNode.Fqn("external.Invariant", [new TypeNode.Star()]) { KotlinAssembly = SourceCaptureReference }).Rows[0].Constraints.IsPresent)
            throw new InvalidOperationException("Reference parameter facts invented absent bounds");
        return index;
    }
}
