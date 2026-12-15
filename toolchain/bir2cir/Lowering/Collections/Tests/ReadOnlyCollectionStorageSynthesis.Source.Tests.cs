using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ReadOnlyCollectionStorageSynthesis
{
    internal static void SourceSelfTest()
    {
        static void Check(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Typed read-only storage: " + message); }
        var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var item = new TypeNode.Tv("type", 0);
        var other = new TypeNode.Tv("type", 1);
        var roots = new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = "ReadOnly.Current", Kind = "class",
                CapturedTypeParams = new[] { new BirTypeParameter { Name = "Captured" } },
                TypeParams = new[] { new BirTypeParameter { Name = "Own" } },
                Interfaces = new TypeNode[] { Face(CollectionViewFaces.IReadOnlyList, item),
                    Face(CollectionViewFaces.IReadOnlyCollection, other) } },
        } } };
        var definitions = SupertypeGraph.CollectSource(roots);
        var reached = SupertypeGraph.Reachable(definitions["ReadOnly.Current"], definitions, refs).Select(edge => edge.spec).ToArray();
        var faces = StorageFaces(reached, definitions, refs).ToArray();
        Check(faces.Length == 3 && faces[0] == Face(CollectionViewFaces.IList, item) && faces.Contains(Face(CollectionViewFaces.ICollection, other)),
            "list-before-collection selection or captured/own storage frame changed");
        Check(StorageFaces(new[] { Face(CollectionViewFaces.IReadOnlyList + "`1", item),
                Face(CollectionViewFaces.IReadOnlyCollection + "`1", item) }, definitions, refs).SequenceEqual(new[] { Face(CollectionViewFaces.IList, item), Face(CollectionViewFaces.ICollection, item) }),
            "constructed arity spelling or list-provided collection slot changed");
        Check(!StorageFaces(new[] { Face(CollectionViewFaces.IReadOnlyList, item), Face(CollectionViewFaces.IList, item),
                Face(CollectionViewFaces.IReadOnlyCollection, item), Face(CollectionViewFaces.ICollection, item) }, definitions, refs).Any()
            && !StorageFaces(new[] { new TypeNode.Fqn(CollectionViewFaces.IReadOnlyList) }, definitions, refs).Any(),
            "native mutable face suppression or exact unary generic eligibility changed");
        var mapOnly = new BirClassDefinition { Name = "ReadOnly.MapOnly", Kind = "class",
            Interfaces = new TypeNode[] { new TypeNode.Fqn("System.Collections.Generic.IDictionary", new TypeNode[] {
                new TypeNode.Fqn("System.String"), new TypeNode.Fqn("System.Int32") }) } };
        var mapFile = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { mapOnly } };
        var vector = mapFile.Types.Value;
        ApplyAll(new[] { mapFile }, refs, type => type,
                (_, _, _) => throw new InvalidOperationException("Unselected read-only carrier was published"),
                (_, _) => throw new InvalidOperationException("Unselected storage edge was published"),
            new CurrentDeclarationBindings(new[] { mapFile }));
        Check(ReferenceEquals(mapFile.Types.Value, vector), "dictionary storage acquired a fabricated read-only Count carrier");
        var mutableList = CoreFace(refs, CollectionViewFaces.IList, item);
        var mutation = SourceMethod(refs, mutableList, "set_Item", Void,
            new[] { SourceParameter("index", Int), SourceParameter("value", item) }, UnsupportedSource(refs));
        var slot = mutation.ClrInterfaceImpls.Value.Single();
        var setter = refs.CoreType(CollectionViewFaces.IList + "`1").GetProperty("Item").SetMethod;
        Check(slot.Owner.Value == mutableList && slot.SelectedReferenceMethod == setter
            && mutation.Body.Value is [BirThrow] && mutation.Params.Value[1].Type.Value == item,
            "read-only mutation stub lost exact list MethodImpl/element storage contract");
        var readOnlyList = CoreFace(refs, CollectionViewFaces.IReadOnlyList, item);
        var source = ReadOnlySelfSource(readOnlyList);
        Check(source.Type.Value == readOnlyList && source.E.Value is BirThis,
            "read operations no longer dispatch on the same original object");
        Console.WriteLine("[typed read-only storage] self-test OK (physical frame, exact faces, native suppression, map exclusion and immutable mutation surface)");
    }
}
