using DotKt.Bir;
using DotKt.Bir.Lowering;

static partial class FBoundStarProjectionErasure
{
    internal static void LateTypesSourceSelfTest()
    {
        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Current physical carrier projection: " + message); }
        static void Reject(Action action)
        {
            try { action(); } catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Late projection admitted an unreported declaration or bound source clock");
        }
        var references = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var text = new TypeNode.Fqn("kotlin.String");
        var native = new TypeNode.Fqn("System.IDisposable");
        BirTypeParameter Parameter(string name) => new() { Name = name };
        var generic = new BirClassDefinition { Name = "LateGeneric", Kind = "class", Vis = "public",
            TypeParams = new[] { Parameter("T") } };
        var originalMethod = new BirFunctionDeclaration { Name = "original", DeclarationId = "original",
            Params = Array.Empty<BirParameter>(), Ret = text, Body = Array.Empty<IBirStatement>() };
        var file = new BirFileDeclaration { FileClass = "LateProjectionTests", Types = new IBirTypeDeclaration[] { generic },
            Methods = new[] { originalMethod } };
        try
        {
            var context = SourceSynthesisTestContext(file, references);
            var roots = new[] { file };
            context.Values.PrepareSourceLocations(roots);
            var oldDefinitions = context.Bindings.SourceDefinitions;
            var oldDeclarations = context.Bindings.SourceLocalDeclarations;
            var star = new TypeNode.Fqn("LateGeneric", new TypeNode[] { new TypeNode.Star() });
            var carrier = new TypeNode.Fqn(context.Owners["LateGeneric"].ErasedName);
            var result = new BirFunctionDeclaration { Name = "resume", DeclarationId = "late-resume",
                Ret = star, RetKotlinType = star, Params = Array.Empty<BirParameter>(), Body = Array.Empty<IBirStatement>() };
            var machine = new BirClassDefinition { Name = "LateMachine", Kind = "class", Generated = true,
                TypeParams = new[] { new BirTypeParameter { Name = "N", Constraints = new TypeNode[] { native } } },
                Methods = new[] { result }, Fields = new[] { new BirFieldDeclaration { Name = "value", Type = star, KotlinType = star } } };
            file.Types = file.Types.Value.Append(machine).ToArray();
            Reject(() => CurrentPhysicalTypeView.Capture(roots, context.Bindings));
            // This is the producer notification, not admission by a projection query.
            var machineBinding = context.Bindings.GetSource(machine);
            context.Bindings.GetSource(result);
            var first = CurrentPhysicalTypeView.Capture(roots, context.Bindings);
            Require(ReferenceEquals(first.Definitions["LateMachine"], machine)
                && ReferenceEquals(first.Bindings["LateMachine"], machineBinding), "current actual declaration was reconstructed");
            RewriteLateTypesSource(roots, context);
            Require(result.Ret.Value == carrier && result.RetKotlinType.Value == star
                && machine.Fields.Value[0].Type.Value == carrier && machine.Fields.Value[0].KotlinType.Value == star,
                "current body/declaration slots or frozen source signatures crossed authorities");
            Require(machine.TypeParams.Value[0].Constraints.Value[0] == native
                && context.NativeProofs.IsPhysicalConstraint(machineBinding, 0, native)
                && context.NativeProofs.ExactTypeArgument("LateMachine", 0), "reported physical type lost its exact native constraint");
            Require(ReferenceEquals(context.Bindings.SourceDefinitions, oldDefinitions)
                && !oldDefinitions.ContainsKey("LateMachine") && !oldDeclarations.ContainsKey(("LateMachine", "late-resume"))
                && context.NativeProofs.LocalSourceMethodBinding("late-resume") == null,
                "physical refresh extended original source declaration or selected-method catalogs");

            // A current first occurrence supplies variance/frame, not the early
            // declaration or a later duplicate. Neither needs new carrier eligibility.
            var frame = new NullableRepresentationFrame(1, new[] { 0 });
            var currentGeneric = new BirClassDefinition { Name = "LateGeneric", Kind = "class", Generated = true,
                TypeParams = new[] { new BirTypeParameter { Name = "T", Variance = "out" }, Parameter("N") },
                KotlinSupertypesPre = SourceTypeFacts.Empty.MergeNullableFrame(frame) };
            context.Bindings.GetSource(currentGeneric);
            file.Types = new IBirTypeDeclaration[] { currentGeneric, generic, machine };
            var current = CurrentPhysicalTypeView.Capture(roots, context.Bindings);
            var projection = CarrierProjectionContext.ForCurrentSource(context, current);
            var referencedProjection = CarrierProjectionContext.ForReferencedValuesSource(context, current);
            Require(referencedProjection.Owners.Count == 0 && referencedProjection.LocalClrAliases == null
                && ReferenceEquals(referencedProjection.Values, context.Values)
                && ReferenceEquals(referencedProjection.NativeProofs, context.NativeProofs)
                && referencedProjection.ProjectionCanChangeConstruction(new TypeNode.Fqn("LateGeneric", new TypeNode[] { text, text }))
                && !referencedProjection.TryExistentialCarrier(new TypeNode.Fqn("LateGeneric"), out _),
                "referenced helper projection selected local owners, lost current-first facts or substituted policy");
            Require(ReferenceEquals(current.Definitions["LateGeneric"], currentGeneric)
                && projection.ProjectionCanChangeConstruction(new TypeNode.Fqn("LateGeneric", new TypeNode[] { text, text }))
                && ReferenceEquals(projection.OwnerFrame(projection.Owners["LateGeneric"]), frame)
                && !context.Projection.ProjectionCanChangeConstruction(new TypeNode.Fqn("LateGeneric", new TypeNode[] { text })),
                "current-first variance/frame lookup reused frozen early or last-duplicate facts");

            // Late Foreign materialization attaches/admit its exact class
            // before narrow projection. The current physical header can differ
            // from the original eligibility owner without becoming a new owner.
            var currentApplication = new TypeNode.Fqn("LateGeneric", new TypeNode[] { text, text });
            Require(context.Projection.Rewrite(currentApplication) == carrier
                && projection.Rewrite(currentApplication) == currentApplication,
                "late materialization regression does not distinguish early/current projection clocks");
            var adapterMethod = new BirFunctionDeclaration { Name = "invoke", Params = Array.Empty<BirParameter>(),
                Ret = currentApplication, RetKotlinType = currentApplication, Body = Array.Empty<IBirStatement>() };
            var adapterConstructor = new BirConstructor { Params = Array.Empty<BirParameter>(), Body = Array.Empty<IBirStatement>() };
            var adapterFields = new[] { new BirFieldDeclaration { Name = "value", Type = currentApplication, KotlinType = currentApplication } };
            var adapterParameters = new[] { new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { native } } };
            var adapter = new BirClassDefinition { Name = "LateAdapter", Kind = "class", Generated = true,
                TypeParams = adapterParameters, Fields = adapterFields, Ctors = new[] { adapterConstructor }, Methods = new[] { adapterMethod } };
            file.Types = file.Types.Value.Append(adapter).ToArray();
            Reject(() => CurrentPhysicalTypeView.Capture(roots, context.Bindings));
            var adapterBinding = context.Bindings.GetSource(adapter);
            context.Bindings.GetSource(adapterConstructor);
            context.Bindings.GetSource(adapterMethod);
            var materializedCurrent = RefreshCurrentPhysicalTypesSource(roots, context);
            var materializedProjection = CarrierProjectionContext.ForCurrentSource(context, materializedCurrent);
            ProjectMaterializedTypesSource(new[] { adapter }, context, materializedCurrent, materializedProjection);
            Require(ReferenceEquals(materializedCurrent.Definitions["LateAdapter"], adapter)
                && ReferenceEquals(materializedCurrent.Bindings["LateAdapter"], adapterBinding)
                && ReferenceEquals(materializedCurrent.Definitions["LateGeneric"], currentGeneric)
                && ReferenceEquals(materializedProjection.OwnerFrame(materializedProjection.Owners["LateGeneric"]), frame)
                && adapterFields[0].Type.Value == currentApplication && adapterMethod.Ret.Value == currentApplication
                && adapterFields[0].KotlinType.Value == currentApplication && adapterMethod.RetKotlinType.Value == currentApplication
                && ReferenceEquals(adapter.TypeParams.Value, adapterParameters)
                && adapterParameters[0].Constraints.Value.Single() == native
                && context.NativeProofs.IsPhysicalConstraint(adapterBinding, 0, native)
                && ReferenceEquals(context.Bindings.SourceDefinitions, oldDefinitions)
                && ReferenceEquals(context.Bindings.SourceLocalDeclarations, oldDeclarations)
                && !oldDefinitions.ContainsKey("LateAdapter") && !oldDeclarations.ContainsKey(("LateAdapter", "invoke"))
                && !context.Owners.ContainsKey("LateAdapter"),
                "reported late class used early projection, lost its own frame/native proof, or recaptured source eligibility");
            file.Types = new IBirTypeDeclaration[] { generic, machine, currentGeneric, adapter };

            // Final override synthesis occurs between the two real calls. The
            // second pass observes its exact newly attached declaration.
            var bridgeMethod = new BirFunctionDeclaration { Name = "bridge", DeclarationId = "late-bridge", Ret = star,
                Params = Array.Empty<BirParameter>(), Body = Array.Empty<IBirStatement>() };
            var bridge = new BirClassDefinition { Name = "LateBridge", Kind = "class", Generated = true,
                TypeParams = new[] { new BirTypeParameter { Name = "B", Constraints = new TypeNode[] { native } } },
                Methods = new[] { bridgeMethod } };
            file.Types = file.Types.Value.Append(bridge).ToArray();
            var bridgeBinding = context.Bindings.GetSource(bridge);
            context.Bindings.GetSource(bridgeMethod);
            var finalCurrent = RewriteLateTypesSource(roots, context);
            Require(bridgeMethod.Ret.Value == carrier && context.NativeProofs.IsPhysicalConstraint(bridgeBinding, 0, native)
                && !context.Owners.ContainsKey("LateBridge") && !context.Bindings.SourceDefinitions.ContainsKey("LateBridge"),
                "second projection missed an authored bridge or selected a new source carrier");

            // The SAME physical rows and original frozen catalogs reach
            // terminal custody. No rendered declaration registry is installed.
            var referencedFinal = CarrierProjectionContext.ForReferencedValuesSource(context, finalCurrent);
            TypeNode[] helperTypes = { star, new TypeNode.Nullable(star), new TypeNode.Array(star),
                new TypeNode.Fqn("LateGeneric", new[] { text }), native };
            var helperResults = helperTypes.Select(type => referencedFinal.Rewrite(type)).ToArray();
            var custody = new SourceDeclarationProjection(roots, context.Bindings);
            custody.SealSourceContinuations();
            custody.RequireOccurrence(bridge);
            Require(context.NativeProofs.IsPhysicalConstraint(bridgeBinding, 0, native)
                && ReferenceEquals(bridgeBinding.Source, file.Types.Value[4])
                && ReferenceEquals(machineBinding.Source, machine),
                "physical proof or exact born declaration changed before completion");
            context.Values.CompleteSourceContinuation(roots, null, custody);
            var continuingReferenced = CarrierProjectionContext.ForReferencedValuesSource(context, finalCurrent);
            Require(helperTypes.Select((type, index) => TypeNodeDataEquality.Equal(
                    continuingReferenced.Rewrite(type), helperResults[index])).All(equal => equal),
                "terminal custody changed the same selected current/referenced helper scope");
            Require(ReferenceEquals(finalCurrent.Definitions["LateBridge"], bridge)
                && ReferenceEquals(finalCurrent.Definitions["LateMachine"], machine)
                && ReferenceEquals(finalCurrent.Definitions["LateGeneric"], generic)
                && !oldDefinitions.ContainsKey("LateBridge") && !oldDeclarations.ContainsKey(("LateBridge", "late-bridge")),
                "current physical membership was replaced by an early/logical header or extended source catalogs");
            CompleteRealization(context);
            context.Bindings.CompleteSourceCustody(custody);
            Reject(() => referencedFinal.Rewrite(native));
            Reject(() => RewriteLateTypesSource(roots, context));
            custody.Release();

            var alias = new BirClassDefinition { Name = "RetainedAlias", Kind = "class",
                TypeParams = new[] { new BirTypeParameter { Name = "T", Variance = "out" } },
                Attrs = new[] { new BirAttribute { Attr = new TypeNode.Fqn("kotlin.clr.ClrTypeAlias"), Args = new IBirAttributeValue[] {
                    new BirConstant { Type = text, Value = new BirLiteral.TextLiteral("System.Collections.Generic.IReadOnlyCollection") } } } } };
            var aliasFile = new BirFileDeclaration { FileClass = "LateAliasTests", Types = new IBirTypeDeclaration[] { alias } };
            references.WithFixtureLocalAliases(alias);
            var aliasValues = GenericRepresentationPolicy.CreateSource(new[] { aliasFile },
                new Dictionary<string, string> { ["RetainedAlias"] = "System.Collections.Generic.IReadOnlyCollection" }, references);
            aliasValues.PrepareSourceLocations(new[] { aliasFile });
            var aliasLedger = new AliasDeclarationTransitions();
            var originalAliasVector = aliasFile.Types.Value;
            aliasFile.Types = Array.Empty<IBirTypeDeclaration>();
            aliasLedger.Record(aliasFile, originalAliasVector, aliasFile.Types.Value,
                new[] { new AliasDeclarationTransitions.Replacement(alias, null, null) });
            var aliasBindings = PrepareCurrentDeclarations(new[] { aliasFile }, aliasValues, out var aliasPreparation);
            var aliasProofs = PrepareNativeProofs(aliasBindings, references, aliasValues);
            var aliasSurface = PrepareCarrierSurface(aliasPreparation, aliasProofs, references, aliasValues);
            var aliasContext = new CarrierRealizationContext(aliasSurface,
                CarrierProjectionContext.ForSource(aliasSurface.Demand, references, aliasLedger), references);
            var aliasCurrent = CurrentPhysicalTypeView.Capture(new[] { aliasFile }, aliasBindings);
            var aliasProjection = CarrierProjectionContext.ForCurrentSource(aliasContext, aliasCurrent, aliasLedger);
            var referencedAlias = CarrierProjectionContext.ForReferencedValuesSource(aliasContext, aliasCurrent, aliasLedger);
            Require(referencedAlias.RequiresOpaqueVariantAlias(new TypeNode.Fqn("RetainedAlias", new TypeNode[] { text }))
            && !referencedAlias.TryExistentialCarrier(new TypeNode.Fqn("RetainedAlias"), out _),
                "referenced helper scope lost a retained logical alias header");
            Require(aliasCurrent.LocalClrAliases.Count == 0
                && aliasProjection.RequiresOpaqueVariantAlias(new TypeNode.Fqn("RetainedAlias", new TypeNode[] { text }))
            && !aliasProjection.TryExistentialCarrier(new TypeNode.Fqn("RetainedAlias"), out _),
                "explicit retained alias header was lost or confused with a current physical alias/carrier");
            var physicalHost = new BirClassDefinition { Name = "RetainedAlias", Kind = "class", Generated = true };
            aliasFile.Types = new IBirTypeDeclaration[] { physicalHost };
            aliasLedger.AdmitMaterializedTypes(aliasFile, new[] { physicalHost });
            aliasBindings.GetSource(physicalHost);
            var aliasFinal = RewriteLateTypesSource(new[] { aliasFile }, aliasContext, aliasLedger);
            var aliasCustody = new SourceDeclarationProjection(new[] { aliasFile }, aliasBindings);
            aliasCustody.SealSourceContinuations();
            aliasValues.CompleteSourceContinuation(new[] { aliasFile }, aliasLedger, aliasCustody);
            Require(aliasLedger.TryRetiredLogicalHeader("RetainedAlias", out var logicalHeader)
                && logicalHeader.TypeParams.Value.Length == 1 && aliasLedger.IsReplacedLogicalOwner(alias)
                && !ReferenceEquals(alias, physicalHost)
                && aliasContext.Projection.RequiresOpaqueVariantAlias(new TypeNode.Fqn("RetainedAlias", new TypeNode[] { text })),
                "retained logical alias header was lost or conflated with the actual physical host");
            var currentAliasProjection = CarrierProjectionContext.ForCurrentSource(aliasContext, aliasFinal, aliasLedger);
            Require(ReferenceEquals(aliasFinal.Definitions["RetainedAlias"], physicalHost)
                && !physicalHost.TypeParams.IsPresent
                && !currentAliasProjection.RequiresOpaqueVariantAlias(new TypeNode.Fqn("RetainedAlias", new TypeNode[] { text }))
                && aliasBindings.SourceDefinitions.Count == 0,
                "late physical alias host was shadowed by a retained logical header or admitted as a source owner");
            CompleteRealization(aliasContext);
            aliasBindings.CompleteSourceCustody(aliasCustody);
            aliasCustody.Release();
            aliasLedger.Release();

            LateClassWitnessFrameSelfTest(references);
        }
        finally
        {
            OwnerConstrainedMethodLowering.Reset(references);
        }
        Console.WriteLine("[current physical carrier projection] self-test OK (two clocks, exact births, current-first frames, source facts and native proof continuation)");
    }

    static void LateClassWitnessFrameSelfTest(ReferenceMetadataIndex references)
    {
        var root = new TypeNode.Fqn("WitnessRoot");
        var leaf = new TypeNode.Fqn("WitnessLeaf", [new TypeNode.Star()]);
        var text = new TypeNode.Fqn("kotlin.String");
        static BirClassDefinition Class(string name, params BirTypeParameter[] parameters) =>
            new() { Name = name, Kind = "class", TypeParams = parameters };
        static BirTypeParameter Parameter(TypeNode bound = null) =>
            new() { Name = "T", Constraints = bound == null ? Array.Empty<TypeNode>() : new[] { bound } };
        var leafClass = Class(leaf.Name, new BirTypeParameter { Name = "T", Variance = "out" });
        leafClass.Base = root;
        var earlyWidened = Class("Widened", Parameter());
        var earlyConstrained = Class("Constrained", Parameter());
        var file = new BirFileDeclaration { FileClass = "LateClassWitness",
            Types = new IBirTypeDeclaration[] { Class(root.Name), leafClass, earlyWidened, earlyConstrained } };
        var context = SourceSynthesisTestContext(file, references);
        context.Owners[leaf.Name].Needed = true;

        var layout = new NullableRepresentationFrame(1, [0]);
        var widened = Class("Widened", Parameter(root), Parameter());
        widened.KotlinSupertypesPre = SourceTypeFacts.Empty.MergeNullableFrame(layout);
        var constrained = Class("Constrained", Parameter(root));
        var lateOnly = Class("LateOnly", Parameter(root));
        lateOnly.Generated = true;
        foreach (var actual in new[] { widened, constrained, lateOnly })
            context.Bindings.GetSource(actual);
        file.Types = new IBirTypeDeclaration[] { file.Types.Value[0], leafClass,
            widened, earlyWidened, constrained, earlyConstrained, lateOnly };
        var current = CurrentPhysicalTypeView.Capture(new[] { file }, context.Bindings);
        var projection = CarrierProjectionContext.ForCurrentSource(context, current);

        // A String actual never reaches witness selection; use a carrier candidate.
        Check("Widened", new TypeNode.Fqn("Widened", [leaf, text]), [root, text]);
        Check("Constrained", new TypeNode.Fqn("Constrained", [leaf]), [root]);
        Check("LateOnly", new TypeNode.Fqn("LateOnly", [leaf]), [root]);

        void Check(string label, TypeNode.Fqn application, TypeNode[] expected)
        {
            if (projection.Rewrite(application, preserveConstructedHead: true) != new TypeNode.Fqn(application.Name, expected))
                throw new InvalidOperationException("Current physical carrier projection: wrong class witness for " + label);
        }
        CompleteRealization(context);
    }
}
