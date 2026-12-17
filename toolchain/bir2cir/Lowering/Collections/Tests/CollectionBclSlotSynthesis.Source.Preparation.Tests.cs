using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CollectionBclSlotSynthesis
{
    internal static void SourcePreparationSelfTest()
    {
        static void Check(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Mutable-contract snapshot: " + message); }
        const string mutable = "kotlin.collections.MutableCollection";
        var captured = new TypeNode.Tv("type", 0); var own = new TypeNode.Tv("type", 1);
        var continuation = new TypeNode.Fqn("kotlin.coroutines.Continuation", new TypeNode[] { captured });
        var direct = new TypeNode.Fqn(mutable, new TypeNode[] { own });
        var baseType = new BirClassDefinition { Name = "Snapshot.CollectionBase", Kind = "class", Abstract = true,
            CapturedTypeParams = new[] { new BirTypeParameter { Name = "Captured" } },
            TypeParams = new[] { new BirTypeParameter { Name = "Element" } },
            Interfaces = new TypeNode[] { direct }, Methods = Array.Empty<BirFunctionDeclaration>() };
        var child = new BirClassDefinition { Name = "Snapshot.CollectionChild", Kind = "class", Abstract = true,
            TypeParams = new[] { new BirTypeParameter { Name = "Element" } },
            Base = new TypeNode.Fqn("Snapshot.CollectionBase", new TypeNode[] { new TypeNode.Fqn("kotlin.Any"), continuation }),
            Methods = Array.Empty<BirFunctionDeclaration>(), Interfaces = Array.Empty<TypeNode>() };
        // A later file owns the base. Source closure must still substitute its
        // full captured+own frame rather than only the current own parameters.
        var first = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { child } };
        var slot = new BirFunctionDeclaration { Name = "dotktContains", DeclarationId = "contains-id",
            Params = new[] { new BirParameter { Name = "element", Type = new TypeNode.Fqn("System.Object") } },
            Ret = new TypeNode.Fqn("System.Boolean") };
        var slots = new BirInterfaceDefinition { Kind = "interface", Name = KotlinCollectionSlotSynthesis.CollectionDefaultSlots,
            Methods = new[] { slot } };
        var second = new BirFileDeclaration { FileClass = "CollectionBaseKt", Types = new IBirTypeDeclaration[] { baseType, slots } };
        var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        refs.AsFixtureCompileStdlib(null, compiling: true).CaptureCompilerRuntimeDeclarations([first, second]);
        var bindings = new CurrentDeclarationBindings([first, second]);
        RecordContracts(new[] { first, second }, refs);
        var baseContract = baseType.DotktKotlinMutableCollectionContract.Value;
        var childContract = child.DotktKotlinMutableCollectionContract.Value;
        Check(baseContract.Types.Count == 1 && baseContract.Types[0] is TypeNode.Fqn { Args: [TypeNode.Tv { Scope: "type", I: 1 }] }
            && childContract.Types.Count == 1 && childContract.Types[0] is TypeNode.Fqn { Args: [TypeNode.Fqn {
                Name: "kotlin.coroutines.Continuation", Args: [TypeNode.Tv { Scope: "type", I: 0 }] }] },
            "constructed source closure lost captured/own positions or later-file base selection");
        var stored = (TypeNode.Fqn)baseContract.Types[0];
        Check(!ReferenceEquals(stored.Args, direct.Args), "immutable contract aliases an input argument vector");
        direct.Args[0] = new TypeNode.Fqn("System.String");
        Check(stored.Args[0] is TypeNode.Tv { I: 1 }, "input mutation changed captured contract");
        direct.Args[0] = own;
        var frozen = childContract.FrozenText;
        ContinuationErasure.Apply(first, refs); ContinuationErasure.Apply(second, refs);
        Check(((TypeNode.Fqn)((TypeNode.Fqn)child.Base.Value).Args[1]).Args[0] is TypeNode.Fqn { Name: "kotlin.Any" }
            && ReferenceEquals(child.DotktKotlinMutableCollectionContract.Value, childContract) && childContract.FrozenText == frozen
            && ((TypeNode.Fqn)((TypeNode.Fqn)childContract.Types[0]).Args[0]).Args[0] is TypeNode.Tv { I: 0 },
            "Continuation changed an immutable operational source contract");
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal) { [mutable] = ICollection };
        var localNames = new HashSet<string>(StringComparer.Ordinal) { "Snapshot.CollectionBase", "Snapshot.CollectionChild" };
        // Continue the actual late owners with their explicit alias facts. No
        // test-local type projector or duplicate native-slot renderer is used.
        var physicalContext = new BirTypeLowering.PhysicalTypeContext(refs, aliases: aliases, localTypes: localNames, includeFrames: false);
        BirTypeLowering.Apply(first, physicalContext);
        BirTypeLowering.Apply(second, physicalContext);
        var publications = 0;
        ApplyAll(new[] { first, second }, refs, bindings, type => BirTypeLowering.LowerPhysicalType(type,
            new BirTypeLowering.PhysicalTypeContext(refs, aliases: aliases, localTypes: localNames, includeFrames: false),
            typeArg: true), (file, owner, appended) => {
                Check(ReferenceEquals(file, second) && ReferenceEquals(owner, baseType)
                    && appended.Count == 3 && appended.All(method => owner.Methods.Value.Any(actual => ReferenceEquals(actual, method))),
                    "publication did not report the actual attached native methods");
                publications++;
            });
        var methods = baseType.Methods.Value;
        Check(publications == 1 && !baseType.DotktKotlinMutableCollectionContract.IsPresent && !child.DotktKotlinMutableCollectionContract.IsPresent
            && methods.Select(method => method.ClrInterfaceImpls.Value.Single().Member.Value).Order().SequenceEqual(new[] { "Contains", "CopyTo", "get_IsReadOnly" }.Order())
            && child.Methods.Value.Length == 0,
            "typed consumer did not consume frozen contracts or duplicated inherited native slots");
        var contains = methods.Single(method => method.ClrInterfaceImpls.Value.Single().Member.Value == "Contains");
        Check(contains.Params.Value[0].Type.Value is TypeNode.Tv { Scope: "type", I: 1 },
            "native consumer lost the exact physical captured-prefix position");
        var projections = 0;
        first.ToDom((actual, _) => { if (ReferenceEquals(actual, child)) projections++; });
        Check(projections == 1 && childContract.FrozenText == frozen,
            "the one owning projection or late consumer changed an independent captured snapshot");
        Console.WriteLine("[mutable-contract preparation] self-test OK (source closure, immutable continuation fact, typed consumer and actual publication)");
    }
}
