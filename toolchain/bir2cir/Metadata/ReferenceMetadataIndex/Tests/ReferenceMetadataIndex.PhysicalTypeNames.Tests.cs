using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using DotKt.Bir;
using DotKt.Toolchain;

sealed partial class ReferenceMetadataIndex
{
    // A DotKt TypeDef published under a relocated Kotlin source spelling.
    static ReferenceDotKtMetadata Publish(ReferenceDotKtMetadata metadata, string semantic, string exact, int arity = 0)
    {
        metadata.Declare(exact, arity: arity);
        metadata.KotlinAbiTypeDefs.Add(exact);
        metadata.AddTypeSpelling(semantic, exact, semantic: true);
        return metadata;
    }

    static void SelfTestPhysicalTypeNameSnapshots()
    {
        SelfTestHierarchyDelegateNamesake();
        SelfTestPhysicalTypeAuthority();
        // The snapshot is compiler vocabulary: `first` plays the compile stdlib. `second` is an ordinary reference
        // whose namesake of a stdlib spelling must neither populate the snapshot nor make the spelling ambiguous.
        var firstMetadata = new ReferenceDotKtMetadata();
        Publish(firstMetadata, "Published.Collision", "Physical.Collision`1", 1);
        Publish(firstMetadata, "Published.Outer.Inner", "Physical.Outer`1+Inner`1", 2);
        Publish(firstMetadata, "Published.Other", "Physical.Other");
        Publish(firstMetadata, "Published.Last", "Physical.Last`2", 2);
        Publish(firstMetadata, "published.collision", "Physical.LowerCase");
        var secondMetadata = new ReferenceDotKtMetadata();
        Publish(secondMetadata, "Published.Other", "Physical.SecondOther");
        using var snapshot = new Snapshot(new List<ReferenceAssembly> {
            new("first.dll", "first", "1", firstMetadata),
            new("second.dll", "second", "1", secondMetadata),
        }, ManagedReferenceCatalog.Create(Array.Empty<string>(), "bir2cir"));

        using var index = snapshot.OpenModule().AsFixtureCompileStdlib("first");
        var original = index.Vocabulary.PhysicalTypeNames;
        if (original.Count != 5 || !ReferenceEquals(original, index.Vocabulary.PhysicalTypeNames)
            || original["Published.Last"] != "Physical.Last`2" || original["Published.Other"] != "Physical.Other"
            || original["Published.Outer.Inner"] != "Physical.Outer`1+Inner`1")
            throw new InvalidOperationException("Physical catalog lost constructor population, exact nested names or stable-phase reuse");

        var localNames = new HashSet<string>(StringComparer.Ordinal) { "Published.Collision" };
        index.SetLocalEmittedTypes(localNames);
        localNames.Add("Published.Other");
        var initial = index.Vocabulary.PhysicalTypeNames;
        if (initial.Count != 4 || initial.ContainsKey("Published.Collision")
            || initial["published.collision"] != "Physical.LowerCase"
            || ReferenceEquals(original, initial) || !ReferenceEquals(initial, index.Vocabulary.PhysicalTypeNames))
            throw new InvalidOperationException("Initial local inventory lost ordinal source precedence or snapshot reuse");
        if (!initial.ContainsKey("Published.Other") || !ReferenceEquals(initial, index.Vocabulary.PhysicalTypeNames))
            throw new InvalidOperationException("Caller mutation changed the copied local inventory");

        index.SetLocalEmittedTypes(new HashSet<string> {
            "Published.Collision", "Published.Outer`1+Inner`1",
        });
        var late = index.Vocabulary.PhysicalTypeNames;
        if (!late.Keys.SequenceEqual(new[] { "Published.Other", "Published.Last", "published.collision" })
            || !initial.ContainsKey("Published.Outer.Inner") || !original.ContainsKey("Published.Collision")
            || ReferenceEquals(initial, late) || !ReferenceEquals(late, index.Vocabulary.PhysicalTypeNames))
            throw new InvalidOperationException("Late local inventory lost nested normalization, enumeration order or prior snapshot isolation");

        using var other = snapshot.OpenModule().AsFixtureCompileStdlib("first");
        var independent = other.Vocabulary.PhysicalTypeNames;
        index.SetLocalEmittedTypes(new HashSet<string>());
        if (index.Vocabulary.PhysicalTypeNames.Count != 5 || independent.Count != 5
            || ReferenceEquals(original, independent) || ReferenceEquals(index.Vocabulary.PhysicalTypeNames, independent)
            || !ReferenceEquals(independent, other.Vocabulary.PhysicalTypeNames))
            throw new InvalidOperationException("Restoring local inventory or a separate index reused another phase's physical catalog");

        var empty = Build(Array.Empty<string>());
        var emptySnapshot = empty.Vocabulary.PhysicalTypeNames;
        if (emptySnapshot.Count != 0 || !ReferenceEquals(emptySnapshot, empty.Vocabulary.PhysicalTypeNames))
            throw new InvalidOperationException("Empty reference catalog was rebuilt on each lookup");

        // A Kotlin classifier can legally have the arity-free name of a physical framework enum.
        var enumType = typeof(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes);
        var contract = enumType.Assembly.GetName().Name;
        var namesake = new ReferenceDotKtMetadata();
        Publish(namesake, enumType.FullName, enumType.FullName + "`1", 1);
        using var scoped = new ReferenceMetadataIndex([new("kotlin.dll", "kotlin", "1", namesake)],
            ManagedReferenceCatalog.Create([enumType.Assembly.Location], "bir2cir"));
        var arg = new DotKt.Bir.TypeNode.Fqn(enumType.FullName);
        var attr = new DotKt.Cir.AttributeApplication(
            new DotKt.Bir.TypeNode.Fqn(typeof(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembersAttribute).FullName),
            [arg], [], AttrExternal: true, AttrAssembly: contract);
        var bound = ClrMemberResolution.BindFrameworkAttribute(attr, scoped);
        var expected = arg with { Assembly = contract };
        if (bound.ArgTypes.Single() != expected || bound.MemberRef?.ParameterTypes.Single() != expected)
            throw new InvalidOperationException("Kotlin classifier remapped a selected framework constructor parameter");

        // Lookup a selected Kotlin type's name, alias and frame in the same producer.
        // The other producer and the aggregate spelling indexes intentionally disagree.
        const string semantic = "Published.Frame";
        const string firstExact = "Physical.Outer`1+Frame`1";
        const string secondExact = "Physical.Frame`2";
        var first = Publish(new ReferenceDotKtMetadata(), semantic, firstExact, 2);
        first.NullableFrames[firstExact] = new(1, [0], physicalOrder: [1, 0]);
        first.AliasesByTypeDef[firstExact] = new("System.Collections.Generic.List");
        var second = Publish(new ReferenceDotKtMetadata(), semantic, secondExact, 2);
        var argument = new TypeNode.Fqn("System.String");
        var application = new TypeNode.Fqn(semantic, [new TypeNode.Fqn("System.Object"), argument]);
        // The declaration in the private mirror has two rows; its alias
        // application has only the selected target's ordinary argument.
        var aliased = application with { KotlinAssembly = "first", Args = [argument] };
        var ordinary = application with { KotlinAssembly = "second" };
        // Reflection supplies an exact, full-width TypeSpec, including in a
        // nested argument. The ordinary position here is deliberately last.
        var reflected = application with { Name = firstExact, KotlinAssembly = "first" };
        var enumerable = new TypeNode.Fqn(typeof(IEnumerable<>).FullName, [reflected]) { Assembly = contract };
        second.TypeShapes[secondExact] = second.TypeShapes[secondExact] with {
            Base = reflected, Interfaces = [enumerable],
        };
        ReferenceAssembly[] sources = [new("first.dll", "first", "1", first), new("second.dll", "second", "1", second)];
        foreach (var order in new[] { sources, sources.Reverse().ToArray() })
        {
            using var producers = new ReferenceMetadataIndex(order.ToList(),
                ManagedReferenceCatalog.Create([typeof(List<>).Assembly.Location], "bir2cir"));
            var selected = producers.SelectedTypeKey(aliased).Value;
            var hierarchy = producers.SemanticShapeOf(producers.SelectedTypeKey(ordinary).Value);
            var expectedEdge = reflected with { Args = [argument] };
            if (hierarchy.Base != expectedEdge || hierarchy.Interfaces.Single() != (enumerable with { Args = [expectedEdge] }))
                throw new InvalidOperationException("A reflected alias leaked its declaration frame into a hierarchy edge");
            if (producers.TypeArity(selected) != 2
                || producers.ResolveAliasDefinition(selected)?.FullName != typeof(List<>).FullName)
                throw new InvalidOperationException("Alias target selection used the producer's expanded physical arity");
            var projection = new BirTypeLowering.PhysicalTypeContext(producers, isValue: _ => false);
            TypeNode Project(TypeNode type) => BirTypeLowering.LowerPhysicalType(type, projection, typeArg: false);
            var annotations = BirTypeLowering.AnnotationArguments(aliased,
                new BirTypeLowering.PhysicalTypeContext(producers, isValue: _ => false, includeFrames: false));
            if (Project(aliased) != new TypeNode.Fqn("System.Collections.Generic.List`1", [argument]) {
                    Assembly = typeof(List<>).Assembly.GetName().Name,
                }
                || Project(ordinary) != new TypeNode.Fqn(secondExact, application.Args) { Assembly = "second" }
                || !ReferenceEquals(producers.OwnerRepresentationFrame(aliased), first.NullableFrames[firstExact])
                || producers.ScopedApplicationFrame(aliased) != null
                || producers.OwnerRepresentationFrame(ordinary) != null
                || annotations == null || !annotations.SequenceEqual(new[] { argument }))
                throw new InvalidOperationException("An imported Kotlin classifier borrowed a namesake's representation");
            // The producer exists, but its catalog has no such definition.
            // Asking whether a shape is available is not the same as emitting it.
            var absent = ordinary with { Name = firstExact };
            if (producers.TryReferenceTypeShape(absent, out _, out _, out _, out _))
                throw new InvalidOperationException("A shape query crossed into the wrong producer");
            try
            {
                _ = Project(absent);
                throw new Exception("Projection manufactured an unresolved selected CLR type");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("No definition for selected Kotlin classifier")) { }
        }
    }

    static void SelfTestPhysicalTypeAuthority()
    {
        var scratch = Directory.CreateTempSubdirectory("dotkt-physical-type-authority-");
        try
        {
            string Write(string assemblyName, params string[] types)
            {
                var writer = new PersistedAssemblyBuilder(new AssemblyName(assemblyName), typeof(object).Assembly);
                var module = writer.DefineDynamicModule(assemblyName);
                foreach (var name in types) module.DefineType(name, TypeAttributes.Public).CreateType();
                var path = Path.Combine(scratch.FullName, assemblyName + ".dll");
                writer.Save(path);
                return path;
            }

            const string runtime = "DotKt.Stdlib", runtimeOnly = "probe.RuntimeOnly";
            var implementation = Write(runtime, runtimeOnly, SharedSyntheticSynthesis.CharSeq, " Wide", "Wide");
            string[] paths = [typeof(object).Assembly.Location, Write("DotKt.Private.Stdlib", "probe.CompileVocabulary"), implementation];
            using (var refs = Build(paths))
            {
                var bare = new TypeNode.Fqn(runtimeOnly);
                var selected = bare with { Assembly = runtime };
                var vocabulary = new TypeNode.Fqn("System.String");
                var relative = vocabulary with { ProducerRelative = true };
                if (refs.PhysicalTypeForProof(bare) != null
                    || refs.PhysicalTypeForProof(selected)?.Assembly.GetName().Name != runtime
                    || refs.PhysicalTypeForProof(new TypeNode.Fqn(" Wide") { Assembly = runtime })?.Name != " Wide"
                    || !refs.ReferenceNameOccupied(runtimeOnly, 0)
                    || refs.SelectSharedRuntimeType(SharedSyntheticSynthesis.CharSeq)?.Assembly.GetName().Name != runtime
                    || refs.DefinitionOf(vocabulary) == null || refs.DefinitionOf(relative) != null
                    || refs.ReferenceTypeOf(relative, 0) != null
                    || refs.TypeFact(relative, 0, _ => true))
                    throw new InvalidOperationException("A runtime-only or producer-relative type was treated as caller vocabulary");
            }

            var catalog = ManagedReferenceCatalog.Create(paths, "test-physical-type-authority", refStdlibAliasesRuntime: true);
            if (catalog.PhysicalStdlibPath != implementation)
                throw new InvalidOperationException("The test did not select a separate runtime twin");
            using var universe = new ReferenceMetadataUniverse(catalog);
            File.Move(implementation, implementation + ".unavailable");
            for (var i = 0; i < 2; i++)
            {
                try
                {
                    _ = universe.PhysicalStdlib;
                    throw new Exception("The selected runtime twin failed to load but was treated as absent");
                }
                catch (InvalidOperationException error) when (error.Message.Contains("could not read the selected runtime stdlib")) { }
            }
        }
        finally { scratch.Delete(recursive: true); }
    }

    static void SelfTestHierarchyDelegateNamesake()
    {
        var scratch = Directory.CreateTempSubdirectory("dotkt-hierarchy-delegate-");
        try
        {
            const string foreignName = "HierarchyDelegateNamesake";
            var writer = new PersistedAssemblyBuilder(new AssemblyName(foreignName), typeof(object).Assembly);
            var module = writer.DefineDynamicModule(foreignName);
            module.DefineType("System.Action", TypeAttributes.Public).CreateType();
            var path = Path.Combine(scratch.FullName, foreignName + ".dll");
            writer.Save(path);
            var catalog = ManagedReferenceCatalog.Create([typeof(object).Assembly.Location, path], "bir2cir");
            using var context = catalog.CreateMetadataLoadContext();
            var core = context.CoreAssembly;
            var foreign = context.LoadFromAssemblyPath(path).GetType("System.Action", throwOnError: true);
            var genuine = core.GetType("System.Action", throwOnError: true);
            var interfaceDefinition = core.GetType("System.Collections.Generic.IEnumerable`1", throwOnError: true);
            TypeNode Project(Type argument, bool nominal) => ReferenceMetadataReader.SelectedHierarchyView(
                interfaceDefinition.MakeGenericType(argument), ReferenceMetadataReader.ScanScope.Defining(core),
                nominalDelegates: nominal).Args.Single();
            if (Project(foreign, nominal: false) != new TypeNode.Fqn("System.Action") { Assembly = foreignName }
                || Project(genuine, nominal: false) is not TypeNode.Fn { Clr: "System.Action" }
                || Project(genuine, nominal: true) != new TypeNode.Fqn("System.Action") { Assembly = core.GetName().Name })
                throw new InvalidOperationException("Hierarchy delegate projection ignored the selected TypeDef");
            using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location, path]);
            var definitions = new Dictionary<string, SupertypeGraph.Def>();
            var vocabulary = new TypeNode.Fqn("System.Action");
            var selected = vocabulary with { Assembly = core.GetName().Name };
            var namesake = vocabulary with { Assembly = foreignName };
            if (!SupertypeGraph.ReachesClassDeclaration(vocabulary, selected, definitions, refs)
                || !SupertypeGraph.ReachesClassDeclaration(selected, vocabulary, definitions, refs)
                || SupertypeGraph.ReachesClassDeclaration(vocabulary, namesake, definitions, refs)
                || SupertypeGraph.ReachesClassDeclaration(namesake, vocabulary, definitions, refs))
                throw new InvalidOperationException("Hierarchy reachability confused platform vocabulary with a reference namesake");
        }
        finally { scratch.Delete(recursive: true); }
    }
}
