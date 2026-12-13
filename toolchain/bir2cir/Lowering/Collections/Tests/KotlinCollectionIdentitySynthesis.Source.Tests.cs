using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinCollectionIdentitySynthesis
{
    internal static void SourceSelfTest()
    {
        var metadata = new ReferenceDotKtMetadata();
        foreach (var classifier in new[] { Iterable, MutableIterable, Collection, MutableCollection, List, MutableList, Set, MutableSet })
            metadata.Declare(classifier + "`1", kind: "interface", arity: 1, kotlin: true, sourceName: classifier);
        var refs = ReferenceMetadataIndex.DefaultDemandTestIndex(metadata).AsFixtureCompileStdlib("default-demand");
        static TypeNode.Fqn Face(string name) => new(name, [new TypeNode.Fqn("System.String")]);
        var mutableSet = new BirClassDefinition { Name = "MutableSetOwner", Kind = "class",
            Interfaces = new TypeNode[] { Face(MutableSet) } };
        var split = new BirInterfaceDefinition { Name = "SeparateSetAndMutation", Kind = "interface",
            Interfaces = new TypeNode[] { Face(Set), Face(MutableCollection) } };
        var mixed = new BirClassDefinition { Name = "CollectionAndMutableIteration", Kind = "class",
            Interfaces = new TypeNode[] { Face(Collection), Face(MutableIterable) } };
        var inherited = new BirClassDefinition { Name = "Derived", Kind = "class", Base = new TypeNode.Fqn("MutableSetOwner") };
        var plain = new BirEnumDefinition { Name = "Plain", Kind = "enum", Interfaces = OptionalField<TypeNode[]>.Null };
        var sourceFacts = SourceTypeFacts.Empty.Merge(null, [Face(Set)], null);
        split.KotlinSupertypesPre = sourceFacts;
        var first = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { inherited, split, plain } };
        var second = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { mutableSet, mixed } };
        var members = new BirFunctionDeclaration { Name = "same", Params = Array.Empty<BirParameter>() };
        inherited.Methods = new[] { members };
        var records = first.Types.Value;
        ApplyAll(new[] { first, second }, refs);
        static string[] Names(IBirTypeDeclaration type) => type.Interfaces.OrEmpty().OfType<TypeNode.Fqn>().Select(face => face.Name).ToArray();
        if (!ReferenceEquals(first.Types.Value, records) || !ReferenceEquals(inherited.Methods.Value[0], members)
            || !Names(mutableSet).SequenceEqual(new[] { MutableSet, MutableSetIdentity })
            || !Names(inherited).SequenceEqual(new[] { MutableSetIdentity })
            || !Names(split).SequenceEqual(new[] { Set, MutableCollection, SetIdentity, MutableCollectionIdentity })
            || !Names(mixed).SequenceEqual(new[] { Collection, MutableIterable, CollectionIdentity, MutableIterableIdentity })
            || !plain.Interfaces.IsNull || !ReferenceEquals(split.KotlinSupertypesPre.Value, sourceFacts))
            throw new InvalidOperationException("Typed nominal collection markers changed ownership, original facts or independent Kotlin identities");
        var once = first.DeepClone();
        ApplyAll(new[] { first, second }, refs);
        if (!first.StructurallyEquals(once))
            throw new InvalidOperationException("Typed nominal collection markers were appended more than once");
        var nothing = new TypeNode.Fqn("kotlin.Nothing");
        BirClassDefinition BottomOwner(string name, TypeNode element, string family = List) => new() {
            Name = name, Kind = "class", Interfaces = new TypeNode[] { new TypeNode.Fqn(family, new[] { element }) },
        };
        var bottomList = BottomOwner("BottomList", nothing);
        var bottomSet = BottomOwner("BottomSet", nothing, Set);
        var nullableBottom = BottomOwner("NullableBottom", new TypeNode.Nullable(nothing));
        var mutableBottom = BottomOwner("MutableBottom", nothing, MutableList);
        var derivedBottom = new BirClassDefinition { Name = "DerivedBottom", Kind = "class", Base = new TypeNode.Fqn("BottomList") };
        ApplyAll(new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
            bottomList, bottomSet, nullableBottom, mutableBottom, derivedBottom,
        } } }, refs);
        if (!Names(bottomList).Contains(BottomCollectionNativeViews.BottomList)
            || !Names(bottomSet).Contains(BottomCollectionNativeViews.BottomCollection)
            || !Names(derivedBottom).Contains(BottomCollectionNativeViews.BottomList)
            || Names(nullableBottom).Any(name => name is BottomCollectionNativeViews.BottomList or BottomCollectionNativeViews.BottomCollection)
            || Names(mutableBottom).Any(name => name is BottomCollectionNativeViews.BottomList or BottomCollectionNativeViews.BottomCollection))
            throw new InvalidOperationException("Native bottom views must be proved from nonnullable readonly declaration edges");
        var inner = BirGraphDom.ReadBirFileDeclaration(System.Text.Json.Nodes.JsonNode.Parse("""
        {"types":[
          {"kind":"class","name":"Outer","typeParams":[{"name":"A"}]},
          {"kind":"class","name":"Outer.Base","semanticOwner":"Outer","mods":{"inner":true},"outerTypeParamCount":1,
           "typeParams":[{"name":"A"},{"name":"B"}],"interfaces":[{"t":"fqn","name":"kotlin.collections.List","args":[{"t":"tv","scope":"type","i":0}]}]},
          {"kind":"class","name":"Outer.Child","semanticOwner":"Outer","mods":{"inner":true},"outerTypeParamCount":1,
           "typeParams":[{"name":"A"}],"base":{"t":"fqn","name":"Outer.Base","args":[{"t":"fqn","name":"kotlin.Nothing"},{"t":"tv","scope":"type","i":0}]}}]}
        """));
        TypeOwnershipLowering.PrepareOwnershipFacts(new[] { inner });
        TypeOwnershipLowering.ProjectInnerApplications(new[] { inner }, refs);
        ApplyAll(new[] { inner }, refs);
        if (Names(inner.Types.Value[2]).Contains(BottomCollectionNativeViews.BottomList))
            throw new InvalidOperationException("An inner own argument was mistaken for the enclosing collection element");
        var referenced = new BirClassDefinition { Name = "ReferencedBottom", Kind = "class",
            Base = new TypeNode.Fqn("ReferencedList", new TypeNode[] { nothing }) {
                KotlinAssembly = ReferenceMetadataIndex.BottomProofReference } };
        ApplyAll(new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] { referenced } } },
            ReferenceMetadataIndex.BottomCollectionProofTestIndex());
        if (!Names(referenced).Contains(BottomCollectionNativeViews.BottomList))
            throw new InvalidOperationException("A referenced generic source base lost its bottom specialization");
        Console.WriteLine("[typed nominal collection identities] self-test OK (module BFS, independent set/mutability/iteration, edge order, source facts and idempotence)");
    }
}

sealed partial class ReferenceMetadataIndex
{
    // A real TypeDef gives the scoped referenced base a definition; its Kotlin source edges are declared below.
    internal abstract class BottomProofList<T> { }

    internal const string BottomProofReference = "bir2cir";

    internal static ReferenceMetadataIndex BottomCollectionProofTestIndex()
    {
        var index = Build(new[] { typeof(object).Assembly.Location, System.Reflection.Assembly.Load("System.Runtime").Location,
            typeof(ReferenceMetadataIndex).Assembly.Location });
        var list = new TypeNode.Fqn("kotlin.collections.List", new TypeNode[] { new TypeNode.Tv("type", 0) });
        index._assembliesByName[BottomProofReference].DotKt.Declare(typeof(BottomProofList<>).FullName, arity: 1,
            kotlin: true, sourceName: "ReferencedList", shape: new ReferenceTypeShape(1, "class", null, new[] { list },
                new TypeHierarchyMetadata(Interfaces: System.Collections.Immutable.ImmutableArray.Create<TypeNode>(list))));
        return index.ReindexFixtureReference(BottomProofReference);
    }
}
