using DotKt.Bir;
using DotKt.Bir.Lowering;

sealed partial class ProjectedCallableEntries
{
    internal static void ScopedReferenceBoundsSelfTest(ReferenceMetadataIndex refs, string assembly)
    {
        var entries = new ProjectedCallableEntries([], refs, false, null, null, null, []);
        var ordinary = new TypeNode.Tv("type", 0);
        var frame = new NullableRepresentationFrame(1, [0]);
        var nullable = frame.NullableVariable(ordinary);
        var application = new TypeNode.Fqn("VarianceScope.Dependent`2", [ordinary, nullable]) { Assembly = assembly };
        var narrowed = application with { Args = [nullable, nullable] };
        foreach (var core in new[] { typeof(object), typeof(ValueType), typeof(Enum) })
        {
            var bound = ReferenceMetadataIndex.ClrDefinitionType(core);
            var row = new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { bound } };
            var scope = new CallableWitnessScope([row, new BirTypeParameter { Name = "Nullable" }], [], frame);
            if (entries.CloseDependentOwner(application, scope, default) != application)
                throw new InvalidOperationException("A CLR root incorrectly proves a nullable reference-only argument: " + core);
            row.Constraints = new TypeNode[] { bound with { Assembly = assembly } };
            if (entries.CloseDependentOwner(application, scope, default) != narrowed || !entries.Nominal(row))
                throw new InvalidOperationException("A selected reference class namesake lost its argument proof: " + core);
        }
    }
}
