using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using Def = SupertypeGraph.Def;

static partial class KotlinOverrideSlotBridge
{
    static void SourceDeclarationSelfTest()
    {
        ConstructedBaseClaimSelfTest();
        var references = ReferenceMetadataIndex.Build(Array.Empty<string>());
        var variable = new TypeNode.Tv("type", 0);
        var integer = new TypeNode.Fqn("kotlin.Int");
        var unit = new TypeNode.Fqn("kotlin.Unit");
        TypeNode Box(TypeNode type) => new TypeNode.Fqn("Box", new[] { type });
        BirOverride Edge(string member, string kind, string identity) => new() {
            Owner = new TypeNode.Fqn("Base", new[] { integer }), Member = member, Kind = kind, DeclarationId = identity,
        };
        var sourceParameter = new TypeNode.Nullable(integer);
        var parameter = new BirParameter { Name = "value", Type = Box(sourceParameter), NullableFlags = OptionalField<int[]>.Null };
        var implementation = new BirFunctionDeclaration { Name = "move", DeclarationId = "body-move", Params = new[] { parameter },
            Ret = Box(sourceParameter), RetNullableFlags = OptionalField<int[]>.Null,
            Body = Array.Empty<IBirStatement>(), Overrides = new[] { Edge("move", "method", "slot-move") } };
        var suspend = new BirFunctionDeclaration { Name = "read", DeclarationId = "body-read", Params = Array.Empty<BirParameter>(),
            Ret = sourceParameter, Mods = new BirModifiers { Suspend = true }, Body = Array.Empty<IBirStatement>(),
            Overrides = new[] { Edge("read", "method", "slot-read") } };
        var getter = new BirFunctionDeclaration { Name = "bodyGetter", DeclarationId = "body-getter", PropertyName = "value", PropertyAccessor = "get",
            Params = Array.Empty<BirParameter>(), Ret = integer, Body = Array.Empty<IBirStatement>(),
            Overrides = new[] { Edge("value", "getter", "slot-getter") } };
        var ancestor = new BirInterfaceDefinition { Kind = "interface", Name = "Base", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Methods = new[] {
                new BirFunctionDeclaration { Name = "move", DeclarationId = "slot-move", Abstract = true,
                    Params = new[] { new BirParameter { Name = "value", Type = Box(new TypeNode.Nullable(variable)) } }, Ret = Box(new TypeNode.Nullable(variable)) },
                new BirFunctionDeclaration { Name = "read", DeclarationId = "slot-read", Abstract = true, Mods = new BirModifiers { Suspend = true },
                    Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Nullable(variable) },
                new BirFunctionDeclaration { Name = "sourceGetter", DeclarationId = "slot-getter", Abstract = true, ExplicitClrName = "exactGetter",
                    PropertyName = "value", PropertyAccessor = "get", Params = Array.Empty<BirParameter>(), Ret = integer },
            } };
        var owner = new BirClassDefinition { Kind = "class", Name = "Derived", Interfaces = new TypeNode[] { new TypeNode.Fqn("Base", new[] { integer }) },
            Methods = new[] { implementation, suspend, getter } };
        var root = new BirFileDeclaration { FileClass = "OverrideSource", Types = new IBirTypeDeclaration[] { ancestor, owner } };
        var originalBody = implementation.Body.Value;
        var policy = GenericRepresentationPolicy.CreateSource(new[] { root }, new Dictionary<string, string>(), references);
        PropagateErasedSlots(new[] { root }, type => type.Name == "kotlin.Int", references, true, policy, _ => false);
        var objectType = new TypeNode.Fqn("object");
        if (parameter.Type.Value != Box(objectType) || implementation.Ret.Value != Box(objectType)
            || parameter.NullableGeneric.Value != Box(sourceParameter) || implementation.NullableGenericRet.Value != Box(sourceParameter)
            || !parameter.NullableFlags.IsNull || !implementation.RetNullableFlags.IsNull
            || !ReferenceEquals(implementation.Body.Value, originalBody) || implementation.DeclarationId.Value != "body-move"
            || !ReferenceEquals(owner.Methods.Value[0], implementation)
            || suspend.SuspendTaskResult.Value != objectType || suspend.Ret.Value != sourceParameter
            || !getter.Virtual.OrDefault() || getter.ClrInterfaceImpls.OrEmpty().Length != 0)
            throw new InvalidOperationException("Override preparation lost declaration facts or committed a physical property slot before projection");
        ApplyAll(new[] { root }, type => type.Name == "kotlin.Int", references,
            new HashSet<string> { "Base", "Derived" }, true, policy, null, null, _ => false);
        if (getter.ClrInterfaceImpls.OrEmpty().Single().Member.Value != "exactGetter")
            throw new InvalidOperationException("Final reference binding lost the renamed property slot");

        // Exercise the same declaration-edit function for an ordinary-function
        // source signature, including null/present source metadata semantics.
        var function = new TypeNode.Fn(false, unit, Array.Empty<TypeNode>());
        var callback = new BirParameter { Name = "callback", Type = Box(function) };
        new OverrideParameter(callback).Move(Box(objectType), 0, _ => false, null);
        if (callback.FunctionSignatureType.Value != Box(function) || callback.NullableGeneric.Value != Box(function))
            throw new InvalidOperationException("Typed override move lost its original ordinary-function discriminator");
        Console.WriteLine("[source override declarations] self-test OK (nested moves, preserved presence/identity, suspend results, exact property slots)");
    }

    static void ConstructedBaseClaimSelfTest()
    {
        TypeNode.Fqn Base(TypeNode arg) => new("ClaimBase", [arg]);
        var text = new TypeNode.Fqn("kotlin.String");
        var any = new TypeNode.Fqn("kotlin.Any");
        var unit = new TypeNode.Fqn("kotlin.Unit");
        var edge = new BirOverride { Owner = Base(new TypeNode.Tv("type", 0)), Member = "run",
            Kind = "method", DeclarationId = "selected-run" };
        var implementation = new OverrideMethod(new BirFunctionDeclaration { Name = "run", Overrides = new[] { edge } });
        var definitions = new Dictionary<string, Def> {
            ["ClaimBase"] = new() { Name = "ClaimBase", Kind = "class", Arity = 1 },
        };
        var nearer = new SelectedSlot(new TypeNode.Fqn("ClaimMid", [text]), new TypeNode.Fqn("ClaimMid", [text]),
            false, false, false, "run", "run", null, [], unit, implementation, [],
            SelectedLocal: implementation, AuthoredOwner: new TypeNode.Fqn("ClaimMid", [text]));
        var farther = new SelectedSlot(Base(text), Base(text), false, true, false, "run", "run", null,
            [], unit, implementation, [], SelectedReferencedDeclarationId: "selected-run");
        bool Shadows(SelectedSlot slot) => ShadowsBaseSlot(nearer, slot, definitions, null, null, null);
        if (!Shadows(farther) || Shadows(farther with { SemanticSpec = Base(any) })
            || Shadows(farther with { SemanticSpec = Base(text) with { KotlinAssembly = "Namesake" } })
            || Shadows(farther with { SelectedReferencedDeclarationId = "other-run" }))
            throw new InvalidOperationException("A base claim shadowed a different constructed application or declaration");

        var inner = new BirClassDefinition { Name = "ClaimMid", SemanticOwner = "ClaimOuter",
            Mods = new BirModifiers { Inner = true }, OuterTypeParamCount = 1 };
        var order = new InnerApplicationOrder([new BirFileDeclaration { Types = new IBirTypeDeclaration[] { inner } }], null);
        var expanded = new TypeNode.Fqn("ClaimBase", [any, any]);
        nearer = nearer with { SemanticSpec = new TypeNode.Fqn("ClaimMid", [text, any, any]),
            AuthoredOwner = new TypeNode.Fqn("ClaimMid", [any, text]) };
        farther = farther with { SemanticSpec = expanded };
        if (!ShadowsBaseSlot(nearer, farther, definitions, null, order,
                (source, physical) => source == Base(text) && physical == expanded)
            || ShadowsBaseSlot(nearer, farther, definitions, null, order,
                (source, physical) => source == Base(any) && physical == expanded))
            throw new InvalidOperationException("A base claim ignored the selected source-to-physical application or reordered a live inner frame");
    }

    // The unique former physical-owner assertions now exercise the same typed views used by all three phases.
    static void RepresentationSourceSelfTest()
    {
        var queryCarrier = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"));
        if (Classify(queryCarrier,new TypeNode.Fqn("kotlin.String"),null,_=>false,false) != Fit.Bridge
            || !ErasureAligned(queryCarrier,new TypeNode.Fqn("kotlin.String")))
            throw new InvalidOperationException("Nullable object query slots lost their concrete implementation bridge");
        // The selected declaration decides whether a slot's object is an erased argument or a stated Any.
        var hotObject = new TypeNode.Fqn("System.Threading.Tasks.Task`1", new TypeNode[] { new TypeNode.Fqn("System.Object") }) { Assembly = "System.Runtime" };
        var hotString = new TypeNode.Fqn("System.Threading.Tasks.Task`1", new TypeNode[] { new TypeNode.Fqn("System.String") }) { Assembly = "System.Runtime" };
        var namesake = hotString with { Assembly = "Namesake" };
        if (!ErasureAligned(hotObject, hotString)
            || !ErasureAligned(hotObject, hotString, hotObject with { Args = new TypeNode[] { new TypeNode.Tv("type", 0) } })
            || ErasureAligned(hotObject, hotString, hotObject with { Args = new TypeNode[] { new TypeNode.Fqn("kotlin.Any") } })
            || ErasureAligned(hotObject, hotString, hotObject with { Args = new TypeNode[] { new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")) } })
            || ErasureAligned(hotObject, namesake)
            || IsErasureDivergence(new TypeNode.Fqn("System.Object"), new TypeNode.Fqn("kotlin.String"), new TypeNode.Fqn("kotlin.Any"))
            || !IsErasureDivergence(new TypeNode.Fqn("System.Object"), new TypeNode.Fqn("kotlin.String"), new TypeNode.Tv("type", 0)))
            throw new InvalidOperationException("Erasure alignment ignored the selected slot declaration");
        var local = new BirInterfaceDefinition { Name="LocalSlot",Kind="interface",Methods=Array.Empty<BirFunctionDeclaration>() };
        var inventory = SupertypeGraph.CollectSource(new[] { new BirFileDeclaration { Types=new IBirTypeDeclaration[] { local } } });
        using (var slotReferences = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location })
                   .WithFixtureReference("slots", new ReferenceDotKtMetadata().Declare("ReferencedSlot", kind: "interface", kotlin: true)))
        {
            var core = typeof(object).Assembly.GetName().Name;
            // A local definition is unscoped; a referenced Kotlin owner and a native CLR owner each carry their assembly.
            if (IsNativeSlotOwner(new TypeNode.Fqn("LocalSlot"), inventory, slotReferences)
                || IsNativeSlotOwner(new TypeNode.Fqn("ReferencedSlot") { KotlinAssembly = "slots" }, inventory, slotReferences)
                || !IsNativeSlotOwner(new TypeNode.Fqn("System.IDisposable") { Assembly = core }, inventory, slotReferences))
                throw new InvalidOperationException("Physical-only slot capture admitted a selected Kotlin declaration");
        }
        var variable = new TypeNode.Tv("type",0);
        var constructed = new BirFunctionDeclaration { Name="accept",Vis="public",
            Params=new[] { new BirParameter { Name="value",Type=new TypeNode.Fqn("ElementBox",new TypeNode[] { variable }) } },
            Overrides=new[] { new BirOverride { Owner=new TypeNode.Fqn("Base"),Member="accept",Kind="method",DeclarationId="selected-base" } } };
        var owner = new BirClassDefinition { Kind="class",Name="Derived",Methods=new[] { constructed } };
        var selection = CreateSourceSelection(new[] { new BirFileDeclaration { Types=new IBirTypeDeclaration[] { owner } } });
        var views = new OverrideViews(selection.Declarations);
        var constructedView = new TypeNode.Fqn("ElementBox$star");
        BirFunctionDeclaration Select(IEnumerable<BirFunctionDeclaration> candidates,string identity="selected-base",
            BirFunctionDeclaration declaration=null,string slotOwner="Base",TypeNode.Fqn application=null) =>
            FindImplementer(views.Owner(selection.Definitions["Derived"]),
                candidates.Select(views.Method),identity,null,null,0,
                new TypeNode[] { constructedView },null,Array.Empty<TypeNode>(),new TypeNode[] { variable },
                carrierSeam:(slot,body)=>slot==constructedView && body is TypeNode.Fqn { Name:"ElementBox",Args.Length:1 },
                slotSource:declaration,slotApplication:application ?? new TypeNode.Fqn(slotOwner))?.Method.Source;
        var allocated = (BirFunctionDeclaration)constructed.DeepClone();
        allocated.Name = "allocated-implementation";
        if (!ReferenceEquals(Select(new[] { constructed }),constructed)
            || !ReferenceEquals(Select([allocated]),allocated)
            || Select(new[] { constructed },"other-base")!=null
            || Select(new[] { constructed,(BirFunctionDeclaration)constructed.DeepClone() })!=null)
            throw new InvalidOperationException("Renamed local slot lost its exact unchanged-source constructed override");
        var sameIdInOtherAssembly = (BirFunctionDeclaration)constructed.DeepClone();
        sameIdInOtherAssembly.Overrides.Value[0].Owner = new TypeNode.Fqn("Base") { KotlinAssembly = "Namesake" };
        var sameIdInOtherApplication = (BirFunctionDeclaration)constructed.DeepClone();
        sameIdInOtherApplication.Overrides.Value[0].Owner = new TypeNode.Fqn("Base", [new TypeNode.Fqn("kotlin.Int")]);
        var stringApplication = new TypeNode.Fqn("Base", [new TypeNode.Fqn("kotlin.String")]);
        var sameIdInSelectedApplication = (BirFunctionDeclaration)constructed.DeepClone();
        sameIdInSelectedApplication.Overrides.Value[0].Owner = stringApplication;
        if (Select([sameIdInOtherAssembly]) != null
            || Select([sameIdInOtherApplication], application: stringApplication) != null
            || !ReferenceEquals(Select([sameIdInSelectedApplication], application: stringApplication), sameIdInSelectedApplication))
            throw new InvalidOperationException("A local override declaration key must belong to the selected owner application");
        var rootOwner = new TypeNode.Fqn("Root");
        var selectedRoot = new BirInheritedOverrideTarget { Owner = rootOwner, DeclarationId = "selected-root" };
        var projected=new BirFunctionDeclaration { Name="NativeAccept",FakeOverride=true,
            Overrides = new[] { new BirOverride { Owner = rootOwner, Member = "accept", Kind = "method", DeclarationId = "selected-root" } } };
        var inherited = (BirFunctionDeclaration)constructed.DeepClone();
        inherited.Overrides.Value[0].DeclarationId = default;
        inherited.Overrides.Value[0].InheritedTargets = new[] { selectedRoot };
        inherited.Name = "allocated-body";
        var wrongLineage = (BirFunctionDeclaration)inherited.DeepClone();
        wrongLineage.Overrides.Value[0].InheritedTargets = new[] { selectedRoot with { DeclarationId = "other-root" } };
        var wrongOwner = (BirFunctionDeclaration)inherited.DeepClone();
        wrongOwner.Overrides.Value[0].Owner = new TypeNode.Fqn("Base") { KotlinAssembly = "Namesake" };
        if (!ReferenceEquals(Select(new[] { inherited },null,projected),inherited)
            || Select(new[] { wrongLineage },null,projected)!=null
            || Select(new[] { wrongOwner },null,projected)!=null
            || Select(new[] { inherited },null,projected,"Root")!=null)
            throw new InvalidOperationException("Inherited view must bind the selected scoped lineage, regardless of CLR allocation");
        var awaitOnly = new BirOverride {
            Owner = rootOwner,
            InheritedTargets = new[] { new BirInheritedOverrideTarget { Owner = rootOwner, AwaitBridge = true } },
        };
        if (SameInheritedLineage(awaitOnly, new[] { new BirOverride { Owner = rootOwner, AwaitBridge = true } }, rootOwner))
            throw new InvalidOperationException("A shared await projection marker must not substitute for a selected declaration");
        var kotlinString = new TypeNode.Fqn("kotlin.String");
        var kotlinInt = new TypeNode.Fqn("kotlin.Int");
        var functionView = new TypeNode.Fqn("FunctionView", [kotlinString, kotlinInt]);
        var openFunction = new TypeNode.Fn(false, new TypeNode.Tv("type", 1), [variable]);
        var selectedFunction = new TypeNode.Fn(false, kotlinInt, [kotlinString]);
        var functionLineage = new[] { new BirOverride { Owner = openFunction, DeclarationId = "function-slot" } };
        var functionEdge = new BirOverride { Owner = functionView, InheritedTargets = new[] {
            new BirInheritedOverrideTarget { Owner = selectedFunction, DeclarationId = "function-slot" },
        } };
        if (!SameInheritedLineage(functionEdge, functionLineage, functionView)
            || SameInheritedLineage(functionEdge, new[] { functionLineage[0] with { DeclarationId = "other-slot" } }, functionView)
            || SameInheritedLineage(functionEdge, functionLineage, functionView with { Args = [kotlinInt, kotlinInt] }))
            throw new InvalidOperationException("Inherited function slots need the selected declaration and its constructed function type");
        var inner = new BirClassDefinition { Name = "Outer.Inner", SemanticOwner = "Outer",
            Mods = new BirModifiers { Inner = true }, OuterTypeParamCount = 1 };
        var order = new InnerApplicationOrder([new BirFileDeclaration { Types = new IBirTypeDeclaration[] { inner } }], null);
        var innerApplication = new TypeNode.Fqn("Outer.Inner", [kotlinString, kotlinInt]);
        var innerEdge = new BirOverride {
            Owner = innerApplication,
            SourceOverrideApplication = innerApplication with { Args = [kotlinString, new TypeNode.Fqn("kotlin.Boolean")] },
            InheritedTargets = new[] { selectedRoot with { Owner = rootOwner with { Args = [kotlinInt, kotlinString] } } },
        };
        var innerLineage = new[] { new BirOverride { InheritedTargets = new[] {
            selectedRoot with { Owner = rootOwner with { Args = [variable, new TypeNode.Tv("type", 1)] } },
        } } };
        if (!SameInheritedLineage(innerEdge, innerLineage, innerApplication, order))
            throw new InvalidOperationException("Inherited lineage must close its live application in the enclosing-first frame");
        var clrObject = new TypeNode.Fqn("System.Object");
        var authoredBase = new TypeNode.Fqn("Base", [kotlinString]);
        var materializedBase = authoredBase with { Args = [kotlinString, kotlinString] };
        var finalBase = materializedBase with { Args = [kotlinString, clrObject] };
        var sibling = authoredBase with { Args = [kotlinInt, kotlinInt] };
        var authoredRoot = rootOwner with { Args = [variable] };
        var materializedRoot = authoredRoot with { Args = [variable, new TypeNode.Tv("type",1)] };
        var authoredHierarchy = new Dictionary<string, Def> {
            ["Derived"] = new() { Name = "Derived", Interfaces = [authoredBase] },
            ["Base"] = new() { Name = "Base", Kind = "interface", Arity = 1, Interfaces = [authoredRoot] },
            ["Root"] = new() { Name = "Root", Kind = "interface", Arity = 1 },
        };
        var materializedHierarchy = new Dictionary<string, Def>(authoredHierarchy) {
            ["Base"] = new() { Name = "Base", Kind = "interface", Arity = 2, Interfaces = [materializedRoot] },
            ["Root"] = new() { Name = "Root", Kind = "interface", Arity = 2 },
        };
        var edges = new SupertypeGraph.NullableEdgeProjections();
        edges.Record("Derived", authoredBase, materializedBase);
        edges.Record("Base", authoredRoot, materializedRoot);
        var erased = new SupertypeGraph.NullableEdgeProjections();
        erased.Record("Derived", materializedBase, finalBase);
        var corresponds = SupertypeGraph.SelectedNullableInterfaceProjection("Derived",
            authoredHierarchy, null, edges.Then(erased), OverrideLineageType, materializedHierarchy);
        inherited.Overrides.Value[0].Owner = authoredBase;
        inherited.Overrides.Value[0].InheritedTargets = new[] { selectedRoot with { Owner = rootOwner with { Args = [kotlinString] } } };
        projected.Overrides.Value[0].Owner = rootOwner with { Args = [variable] };
        if (!SelectsInheritedLocalSlot(views.Method(inherited), projected, finalBase, "method", corresponds)
            || SelectsInheritedLocalSlot(views.Method(inherited), projected, sibling, "method", corresponds)
            || !corresponds(rootOwner with { Args = [kotlinString] }, rootOwner with { Args = [kotlinString, clrObject] }))
            throw new InvalidOperationException("Inherited view must use its recorded owner projection, not a sibling's storage frame");
        var selectedCarrier = new TypeNode.Fqn("Carrier");
        var carriedView = authoredBase with { Args = [selectedCarrier] };
        var carriedBase = finalBase with { Args = [selectedCarrier, clrObject] };
        var carriedEdges = new SupertypeGraph.NullableEdgeProjections();
        carriedEdges.Record("Derived", finalBase, carriedBase);
        var baseHierarchy = new Dictionary<string, Def>(authoredHierarchy) {
            ["Derived"] = new() { Name = "Derived", Base = authoredBase },
        };
        var carriedApplication = SupertypeGraph.SelectedNullableInterfaceProjection("Derived", baseHierarchy,
            null, edges.Then(erased).Then(carriedEdges), OverrideLineageType, materializedHierarchy, includeBaseClasses: true);
        var carriedOverride = new BirOverride {
            Owner = carriedView, SourceOverrideApplication = authoredBase, DeclarationId = "selected-base",
        };
        if (!SupertypeGraph.SelectsLocalMethodSlot((BirOverride)carriedOverride.DeepClone(), "selected-base", carriedBase, carriedApplication)
            || SupertypeGraph.SelectsLocalMethodSlot(carriedOverride, "selected-base", sibling, carriedApplication)
            || SupertypeGraph.SelectsLocalMethodSlot(new BirOverride { Owner = carriedView, DeclarationId = "selected-base" },
                "selected-base", carriedBase, carriedApplication))
            throw new InvalidOperationException("Carrier projection must preserve the selected base application through both frames");
        var physical = new MethodDefinitionIdentity { CompilerOverrideKey = "local-projected-slot" };
        var edge = inherited.Overrides.Value[0];
        var projectedOwner = new TypeNode.Fqn("GeneratedFace");
        if (SelectsGeneratedLocalSlot(views.Method(inherited), physical, projectedOwner, "method", null, null))
            throw new InvalidOperationException("A physical method must not bind from its spelling or original view alone");
        var projectedBody = (BirFunctionDeclaration)inherited.DeepClone();
        projectedBody.Overrides.Value[0].Owner = projectedOwner;
        projectedBody.Overrides.Value[0].PhysicalDeclarationId = "local-projected-slot";
        var wrongPhysical = (BirFunctionDeclaration)projectedBody.DeepClone();
        wrongPhysical.Overrides.Value[0].PhysicalDeclarationId = "other-projected-slot";
        if (!SelectsGeneratedLocalSlot(views.Method(projectedBody), physical, projectedOwner, "method", null, null)
            || SelectsGeneratedLocalSlot(views.Method(wrongPhysical), physical, projectedOwner, "method", null, null))
            throw new InvalidOperationException("A compiler-projected MethodDef must bind with its exact physical key");
        var carrierSlot = new MethodDefinitionIdentity { OverrideOrigin = new("Base", null, projected.Overrides.Value) };
        bool Reached(BirOverride candidate) => candidate == edge;
        if (!SelectsGeneratedLocalSlot(views.Method(inherited), carrierSlot, projectedOwner, "method", null, Reached)
            || SelectsGeneratedLocalSlot(views.Method(inherited), carrierSlot, projectedOwner, "method", null, _ => false)
            || SelectsGeneratedLocalSlot(views.Method(wrongLineage), carrierSlot, projectedOwner, "method", null, _ => true))
            throw new InvalidOperationException("A projected MethodDef must carry the exact source selection and reached application");
        projected.FakeOverride=false;
        if (Select(new[] { constructed },null,projected)!=null)
            throw new InvalidOperationException("An ordinary renamed slot without an ID has no source identity proof");

        var suspend = new BirFunctionDeclaration { DeclarationId="selected-suspend",SuspendSourceParams=Array.Empty<TypeNode>(),
            SuspendSourceRet=new TypeNode.Fqn("kotlin.Unit") };
        var cold=(BirFunctionDeclaration)suspend.DeepClone(); cold.DeclarationId="selected-suspend|cold";
        var other=(BirFunctionDeclaration)suspend.DeepClone(); other.DeclarationId="other-suspend";
        var missingId=(BirFunctionDeclaration)suspend.DeepClone(); missingId.DeclarationId=default;
        var missingSignature=(BirFunctionDeclaration)cold.DeepClone(); missingSignature.SuspendSourceParams=default;
        bool Same(params BirFunctionDeclaration[] methods) => SameSelectedSuspendDeclaration(methods.Select(method=>new OverrideMethod(method)).ToArray());
        if (!Same(suspend,cold) || !Same(cold,suspend) || Same(suspend,other) || Same(suspend,missingId)
            || Same(suspend,missingSignature) || Same(suspend,suspend) || Same(suspend,cold,cold))
            throw new InvalidOperationException("Inherited suspend projections lost their exact source identity proof");
        var frame=new NullableRepresentationFrame(2,new[] { 0 },physicalOrder:new[] { 3,0,4,1,2,5 },
            storageIndices:new[] { 0,1 },nullableStorageIndices:new[] { 0 });
        var ordinary=frame.Variable(variable,NullableRepresentationFrame.Role.Ordinary);
        var storage=frame.Variable(variable,NullableRepresentationFrame.Role.Storage);
        var otherStorage=frame.Variable(new TypeNode.Tv("type",1),NullableRepresentationFrame.Role.Storage);
        if (!SameSourceRepresentationVariables(storage,ordinary,frame)
            || SameSourceRepresentationVariables(otherStorage,ordinary,frame)
            || SameSourceRepresentationVariables(new TypeNode.Tv("method",storage.I),ordinary,frame)
            || SameSourceRepresentationVariables(new TypeNode.Array(storage),new TypeNode.Array(ordinary),frame)
            || SameSourceRepresentationVariables(frame.Variable(variable,NullableRepresentationFrame.Role.Nullable),ordinary,frame)
            || SameSourceRepresentationVariables(storage,ordinary,null))
            throw new InvalidOperationException("Override representation seam lost declaration-owned source identity");
        var permuted=new BirFunctionDeclaration {
            TypeParams=Enumerable.Range(0,frame.PhysicalArity).Select(index=>new BirTypeParameter { Name="P"+index }).ToArray(),
            NullableRepresentationFrame=frame,
            MethodTypeParameterBoundsPre=new SourceBoundsSnapshot(new Dictionary<int,TypeNode[]> {
                [0]=new TypeNode[] { new TypeNode.Fqn("FirstBound") },[1]=new TypeNode[] { new TypeNode.Fqn("SecondBound") },
            }),
        };
        var authored=AuthoredParameters(new OverrideMethod(permuted));
        var semantic=SemanticMethodTypeParameters(permuted);
        if (authored.Length!=frame.SourceArity || authored[0].Constraints.Value[0]!=new TypeNode.Fqn("FirstBound")
            || authored[1].Constraints.Value[0]!=new TypeNode.Fqn("SecondBound")
            || !semantic[frame.SourcePosition(0)].StructurallyEquals(authored[0])
            || !semantic[frame.SourcePosition(1)].StructurallyEquals(authored[1])
            || permuted.TypeParams.Value.Any(parameter=>parameter.Constraints.IsPresent))
            throw new InvalidOperationException("Source constraint comparison consumed companions or ignored recorded physical order");
        var function=new TypeNode.Fn(false,new TypeNode.Fqn("kotlin.Unit"),new[] { ordinary });
        var functionBody=function with { Params=new[] { storage } };
        if (!SameSourceFunctionRepresentation(function,functionBody,frame)
            || SameSourceFunctionRepresentation(function,function with { Params=new[] { otherStorage } },frame)
            || SameSourceFunctionRepresentation(function with { Clr="System.Action" },functionBody with { Clr="System.Action" },frame)
            || SameSourceFunctionRepresentation(new TypeNode.Array(function),new TypeNode.Array(functionBody),frame))
            throw new InvalidOperationException("Function override carrier seam lost source identity or admitted a nominal conversion");
        var valueSignature=new TypeNode.Fn(false,new TypeNode.Fqn("kotlin.Unit"),new TypeNode[] { new TypeNode.Fqn("kotlin.Unit") },Clr:"System.Func");
        var voidSignature=valueSignature with { Ret=new TypeNode.Fqn("void"),Clr="System.Action" };
        if (ClrMemberResolution.SameInterfaceSlotType(valueSignature,voidSignature)
            || SameSourceFunctionRepresentation(valueSignature,voidSignature,null)
            || ClrMemberResolution.SameInterfaceSlotType(BirTypeLowering.DelegateFqnOf(valueSignature),BirTypeLowering.DelegateFqnOf(voidSignature)))
            throw new InvalidOperationException("Function signature bridge confused source identity with delegate equivalence");
        var carrier=new TypeNode.Fn(false,new TypeNode.Fqn("object"),new TypeNode[] { new TypeNode.Fqn("object") },Clr:"System.Func");
        var integer=new TypeNode.Fqn("System.Int32");
        if (IsNullableValueSlot(carrier,new TypeNode.Nullable(carrier),null,_=>false,false)
            || !IsNullableValueSlot(integer,new TypeNode.Nullable(integer),null,type=>type.Name=="System.Int32",false))
            throw new InvalidOperationException("Nullable bridge confused reference annotations with CLR nullable values");
        var storageFrame=new NullableRepresentationFrame(1,Array.Empty<int>(),storageIndices:new[] { 0 });
        var slot=new BirFunctionDeclaration { TypeParams=new[] {
            new BirTypeParameter { Name="R",Constraints=new TypeNode[] { variable } },new BirTypeParameter { Name="P" },
        },NullableRepresentationFrame=storageFrame };
        var animal=new TypeNode.Fqn("Animal");
        var implementation=new BirFunctionDeclaration { TypeParams=new[] {
            new BirTypeParameter { Name="R",Constraints=new TypeNode[] { animal } },
            new BirTypeParameter { Name="P",Constraints=new TypeNode[] { animal } },
        },NullableRepresentationFrame=storageFrame };
        var arguments=new TypeNode[] { animal };
        if (!SameSourceMethodTypeParameterShape(SourceParameters(new OverrideMethod(slot)),SourceParameters(new OverrideMethod(implementation)),arguments,[])
            || SameSourceMethodTypeParameterShape(slot.TypeParams.Value,implementation.TypeParams.Value,arguments,[])
            || implementation.TypeParams.Value[1].Constraints.Value.Length!=1)
            throw new InvalidOperationException("Override source selection consumed or mutated a physical companion constraint");
        OwnerConstrainedMethodLowering.RecordOverride(implementation,slot.TypeParams.Value,arguments,new[] { new BirTypeParameter { Name="T" } });
        if (!implementation._ownerConstraintOverrideBounds.HasValue
            || implementation._ownerConstraintOverrideBounds.Value.Rows.Count!=2
            || !implementation._ownerConstraintOverrideBounds.Value.Rows.Select(row=>row.Index).SequenceEqual(new[] { 0,1 }))
            throw new InvalidOperationException("Selected override failed to transfer its bound plan to matching storage companion");
        Console.WriteLine("[override representation seam] self-test OK (permuted frame, distinct source, scope, nested rejection)");
    }
}
