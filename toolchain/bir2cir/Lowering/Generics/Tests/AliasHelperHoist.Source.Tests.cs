using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class AliasHelperHoist
{
    internal static void SelfTest()
    {
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Alias representation: " + message); }
        var frame = new NullableRepresentationFrame(2, new[] { 0 }, new[] { 3, 0, 4, 1, 2, 5 },
            storageIndices: new[] { 0, 1 }, nullableStorageIndices: new[] { 0 });
        var policy = new GenericRepresentationPolicy(new Dictionary<string, string> { ["Alias"] = "Native" });
        var receiver = (TypeNode.Fqn)ReceiverType("Alias", frame, policy);
        Require(receiver.Args.Cast<TypeNode.Tv>().Select(type => type.I).SequenceEqual(new[] { 0, 1, 2, 3, 4, 5 }),
            "receiver lost binding roles or physical permutation");
        var storageAlias = new BirClassDefinition { Name = "StorageAlias", Kind = "class",
            TypeParams = new[] { new BirTypeParameter { Name = "E" } },
            Methods = Array.Empty<BirFunctionDeclaration>() };
        var storagePolicy = new GenericRepresentationPolicy(new Dictionary<string, string> {
            ["StorageAlias"] = "System.Collections.ObjectModel.ReadOnlyCollection" });
        Require(BuildHelper(storageAlias, "StorageAlias", ReferenceMetadataIndex.Build(Array.Empty<string>()), storagePolicy) == null,
            "an alias without any Rule3 body must not require a helper receiver frame");
        var receiverBody = new BirFunctionDeclaration { Name = "receiverBody", DeclarationId = "alias-receiver",
            Body = Array.Empty<IBirStatement>() };
        var receivingAlias = storageAlias with { Methods = new[] { receiverBody } };
        var ordinaryOwner = receivingAlias with { Name = "OrdinaryOwner" };
        var rolePlan = NullableRepresentationDemand.Collect(
            [new BirFileDeclaration { Types = new IBirTypeDeclaration[] { receivingAlias, ordinaryOwner } }], policy: storagePolicy);
        var aliasPlan = rolePlan.Single(owner => ReferenceEquals(owner.Declaration, receivingAlias));
        var ordinaryPlan = rolePlan.Single(owner => ReferenceEquals(owner.Declaration, ordinaryOwner));
        Require(aliasPlan.Frame.ElementIndices.SequenceEqual(new[] { 0 }) && !ordinaryPlan.Frame.RequiresMetadata,
            "only the selected CLR receiver's argument belongs in the alias signature");
        var receiverFrame = new NullableRepresentationFrame(1, new[] { 0 }, elementIndices: new[] { 0 });
        var nativeReceiver = (TypeNode.Fqn)ReceiverType("StorageAlias", receiverFrame, storagePolicy);
        Require(nativeReceiver.Args.Cast<TypeNode.Tv>().Select(type => type.I).SequenceEqual(new[] { 2, 1, 2 }),
            "an unrelated Kotlin nullable companion changed the physical alias receiver");
        var ownerVariable = new TypeNode.Tv("type", 0);
        var methodVariable = new TypeNode.Tv("method", 0);
        var callback = new TypeNode.Fn(false, methodVariable, new TypeNode[] { new TypeNode.Tv("type", 1) });
        var construction = new BirNew { Type = new TypeNode.Fqn("probe.Outer.Target", [ownerVariable]) {
                KotlinAssembly = "KotlinProducer", Classifier = new("probe", ["Outer"], "Target"),
            },
            ArgTypes = new TypeNode[] { ownerVariable }, MemberSignature = new TypeNode[] { ownerVariable },
            Args = new IBirExpression[] { new BirThis() } };
        var suspend = new BirNewSuspendLambda { Arity = 0,
            Captures = new[] { new BirCaptureDescriptor { Name = "self", Outer = true, Type = receiver } }, CapValues = new IBirExpression[] { new BirThis() },
            Body = new IBirStatement[] { new BirReturn { Value = new BirThis() } } };
        var closure = new BirNewClosure {
            Captures = new IBirExpression[] { new BirThis() }, TypeArgs = new TypeNode[] { ownerVariable },
            SynthClass = new BirClosureDefinition { Name = "Closure", Ret = ownerVariable, _syntheticFrameBound = true,
                TypeParams = new[] { new BirTypeParameter { Name = "Captured" } },
                Body = new IBirStatement[] { new BirReturn { Value = new BirThis() } } },
        };
        var source = new BirFunctionDeclaration { Name = "Read", DeclarationId = "alias-test",
            DeclarationSourceName = "Read", TypeParams = new[] { new BirTypeParameter { Name = "R" } },
            Params = new[] { new BirParameter { Name = "callback", Type = callback, FunctionSignatureType = callback } },
            Ret = new TypeNode.Tv("type", 1), Body = new IBirStatement[] {
                new BirExpressionStatement { Expr = construction }, new BirExpressionStatement { Expr = suspend },
                new BirExpressionStatement { Expr = closure } } };
        var parameters = new[] { "S0", "T0", "S1", "T1", "N0", "NS0" }
            .Select(name => new BirTypeParameter { Name = name }).ToArray();
        var helper = HoistMethod(source, parameters, receiver);
        Require(helper.DeclarationId.Value == DeclarationIdentity("alias-test") && helper.DeclarationSourceName.Value == "Read"
            && helper.Generated.Value && helper.Static.Value && helper.TypeParams.Value.Length == 7
            && helper.Ret.Value == new TypeNode.Tv("method", 1), "helper identity, flags or frame changed");
        Require(helper.Params.Value[1].FunctionSignatureType.Value is TypeNode.Fn signature
            && signature.Ret == new TypeNode.Tv("method", 6) && signature.Params[0] == new TypeNode.Tv("method", 1),
            "function signature frame was not moved");
        var hoistedNew = (BirNew)((BirExpressionStatement)helper.Body.Value[0]).Expr.Value;
        var hoistedSuspend = (BirNewSuspendLambda)((BirExpressionStatement)helper.Body.Value[1]).Expr.Value;
        var hoistedClosure = (BirNewClosure)((BirExpressionStatement)helper.Body.Value[2]).Expr.Value;
        Require(hoistedNew.Type.Value is TypeNode.Fqn { KotlinAssembly: "KotlinProducer",
                Classifier: { PackageName: "probe", OwnerPath: ["Outer"], Name: "Target" },
                Args: [TypeNode.Tv { Scope: "method", I: 0 }] }
            && hoistedNew.ArgTypes.Value[0] == new TypeNode.Tv("method", 0)
            && hoistedNew.MemberSignature.Value[0] == ownerVariable
            && hoistedNew.Args.Value[0] is BirLocal newReceiver && newReceiver.Binding.Value == helper.Params.Value[0].Binding.Value
            && newReceiver.Sty.Value == helper.Params.Value[0].Type.Value
            && hoistedSuspend.CapValues.Value[0] is BirLocal suspendReceiver && suspendReceiver.Binding.Value == helper.Params.Value[0].Binding.Value
            && ((BirReturn)hoistedSuspend.Body.Value[0]).Value.Value is BirThis
            && construction.Args.Value[0] is BirThis && source.Ret.Value == new TypeNode.Tv("type", 1),
            "source identity, foreign descriptor or suspend receiver boundary changed");
        Require(hoistedClosure.TypeArgs.Value[0] == methodVariable
            && hoistedClosure.Captures.Value[0] is BirLocal capture && capture.Binding == helper.Params.Value[0].Binding
            && hoistedClosure.SynthClass.Value.Ret.Value == ownerVariable
            && ((BirReturn)hoistedClosure.SynthClass.Value.Body.Value[0]).Value.Value is BirThis,
            "a lifted capture must not rewrite the synthesized closure's receiver or type binder");

        // An implementation chain is a graph of selected definitions, not
        // overloads on the BCL type replacing the alias.
        BirFunctionDeclaration Private(string id, params IBirStatement[] body) => new() {
            Name = id, DeclarationId = id, Vis = "private", Static = true, Body = body,
            LocalBodyEntry = new LocalBodyBinding(id, new NullableRepresentationFrame(2, []), 1),
        };
        BirReturn Forward(BirFunctionDeclaration next) => new() { Value = OptionalField<IBirExpression>.Of(
            new BirCallStatic { Method = next.Name, LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(next),
                Target = BirStaticTarget.Kotlin(next.DeclarationId, owner: new TypeNode.Fqn("Alias")),
                TypeArgs = new TypeNode[] { methodVariable, ownerVariable } }) };
        var last = Private("last");
        var first = Private("first", Forward(last));
        var entry = HoistMethod(source with { Body = new IBirStatement[] { Forward(first) },
            Mods = new BirModifiers { Suspend = true } }, parameters, receiver);
        var moved = new List<BirFunctionDeclaration> { entry };
        MovePrivateBodies(new BirClassDefinition { Methods = new[] { last, Private("unused"), first } }, moved, "Host");
        Require(moved.Count == 3 && entry.Mods.Value.Suspend.Value, "lost suspend entry or moved unreachable body");
        for (var i = 0; i < 2; i++)
        {
            var call = (BirCallStatic)((BirReturn)moved[i].Body.Value.Single()).Value.Value;
            var selected = moved[i + 1];
            Require(call.LocalMethodDefinition == RuntimeMethodDefinitions.IdentityOf(selected)
                && call.DeclarationId.Value == selected.DeclarationId.Value
                && selected.LocalBodyEntry.Value.Id == selected.DeclarationId.Value
                && call.Owner.Value == new TypeNode.Fqn("Host"), "alias private dispatch lost its selected target");
            if (i == 0) Require(call.TypeArgs.Value.SequenceEqual(new TypeNode[] { new TypeNode.Tv("method", 6), methodVariable }),
                "alias forwarding argument did not move from owner to method frame");
        }

        var nativeArray = new TypeNode.Array(new TypeNode.Fqn("Target", [new TypeNode.Tv("method", 1)]) { Assembly = "NativeProducer" },
            Rank: 2, SzArray: false);
        const string liftId = "dotkt-lifted-v1:Facade:lifted";
        var target = new BirFunctionDeclaration { Name = "lifted", DeclarationId = liftId, Generated = true,
            SemanticOwner = "kotlin.Array", Static = true,
            TypeParams = new[] { new BirTypeParameter { Name = "T" }, new BirTypeParameter { Name = "R" } },
            Params = new[] { new BirParameter { Name = "value", Type = nativeArray } }, Ret = methodVariable,
            Body = Array.Empty<IBirStatement>() };
        var lexicalOwner = new TypeNode.Fqn("kotlin.Array");
        var foreignOwner = lexicalOwner with { KotlinAssembly = "ForeignProducer" };
        var edge = new BirNewDelegate { Method = "liftedSourceName", DeclarationId = liftId, CalleeOwner = lexicalOwner,
            TypeArgs = new TypeNode[] { new TypeNode.Tv("method", 1), new TypeNode.Tv("method", 2) } };
        var namesake = edge with { Method = target.Name, DeclarationId = "different-lift",
            TypeArgs = new TypeNode[] { ownerVariable, methodVariable } };
        var foreign = namesake with { DeclarationId = liftId, CalleeOwner = foreignOwner };
        target.Body = new IBirStatement[] { new BirExpressionStatement { Expr = foreign } };
        var nativeOwner = lexicalOwner with { Assembly = "NativeProducer" };
        var producerOwner = lexicalOwner with { ProducerRelative = true };
        var native = foreign with { CalleeOwner = nativeOwner };
        var producer = foreign with { CalleeOwner = producerOwner };
        var exact = foreign with { CalleeOwner = lexicalOwner,
            MemberRef = new BirMemberReference { Assembly = "LinkedProducer", Name = target.Name } };
        var staticUse = new BirCallStatic { Method = "liftedSourceName", Target = BirStaticTarget.Kotlin(liftId, calleeOwner: lexicalOwner) };
        var boundUse = new BirNewBoundDelegate { Method = "liftedSourceName", DeclarationId = liftId, CalleeOwner = lexicalOwner };
        var plain = new BirClassDefinition { Name = "Kept", Kind = "class", Methods = new[] { source } };
        var alias = new BirClassDefinition { Name = "kotlin.Array", Kind = "class" };
        var rehomeRoot = new BirFileDeclaration { FileClass = "Facade", Types = new IBirTypeDeclaration[] { alias, plain },
            Methods = new[] { target, new BirFunctionDeclaration { Body = new IBirStatement[] {
                new BirExpressionStatement { Expr = edge }, new BirExpressionStatement { Expr = namesake },
                new BirExpressionStatement { Expr = native }, new BirExpressionStatement { Expr = producer },
                new BirExpressionStatement { Expr = exact },
                new BirExpressionStatement { Expr = staticUse },
                new BirExpressionStatement { Expr = boundUse },
            } } } };
        var transitions = new AliasDeclarationTransitions();
        using var runtimeRefs = ReferenceMetadataIndex.Build(Array.Empty<string>(), runtimeStdlibBuild: true);
        runtimeRefs.SetLocalEmittedTypes(new HashSet<string> { "kotlin.Array" });
        Apply(rehomeRoot, runtimeRefs, policy, transitions, _ => { });
        Require(ReferenceEquals(rehomeRoot.Types.Value[0], plain) && ReferenceEquals(plain.Methods.Value[0], source)
            && ReferenceEquals(rehomeRoot.Methods.Value[0], target) && target.SemanticOwner.Value == "Facade"
            && target.Params.Value[0].Type.Value is TypeNode.Array { Rank: 2, SzArray: false,
                Elem: TypeNode.Fqn { Assembly: "NativeProducer", Args: [TypeNode.Tv { Scope: "method", I: 1 }] } }
            && target.Ret.Value == methodVariable && edge.CalleeOwner.Value == new TypeNode.Fqn("Facade")
            && namesake.CalleeOwner.Value == lexicalOwner && foreign.CalleeOwner.Value == foreignOwner
            && native.CalleeOwner.Value == nativeOwner && producer.CalleeOwner.Value == producerOwner
            && exact.CalleeOwner.Value == lexicalOwner && exact.MemberRef.Value.Assembly.Value == "LinkedProducer"
            && staticUse.CalleeOwner.Value == edge.CalleeOwner.Value && boundUse.CalleeOwner.Value == edge.CalleeOwner.Value,
            "kept records or authored generated-helper frame association changed");
        transitions.ValidateSourceContinuations(new[] { rehomeRoot });
        var retained = rehomeRoot.Types.Value;
        rehomeRoot.Types = new IBirTypeDeclaration[] { (BirClassDefinition)plain.DeepClone() };
        var refused = false;
        try { transitions.ValidateSourceContinuations(new[] { rehomeRoot }); } catch (InvalidOperationException) { refused = true; }
        Require(refused, "an unreported replacement was accepted");
        rehomeRoot.Types = retained;
        transitions.Release();
        Rule3DescriptorFrameSelfTest();
        AliasHandoffSelfTest();
        MaterializedAppendSelfTest();
        OwnedVisibilitySelfTest();
        Console.WriteLine("[alias helper receiver] self-test OK (owning identities, exact disposition, binding roles, permutation, scope transfer)");
    }

    static void Rule3DescriptorFrameSelfTest()
    {
        var typeVariable = new TypeNode.Tv("type", 0);
        var shape = new TypeNode.Fn(false, new TypeNode.Tv("method", 0),
            [new TypeNode.Array(new TypeNode.Projection("out", typeVariable), Rank: 2, SzArray: false)], Ctx: [typeVariable]) {
            Reflective = true,
        };
        var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location]);
        var owner = new TypeNode.Fqn("System.Collections.Generic.List");
        var plan = MemberCallSubstitution.PlanRule3Helper(refs, owner, "Shape", null,
            false, false, 1, [shape], [], null, null, null, new GenericRepresentationPolicy(new Dictionary<string, string>()));
        if (plan.Signature is not [TypeNode.Fn { Reflective: true, Ret: TypeNode.Tv { Scope: "method", I: 1 },
            Params: [TypeNode.Array { Rank: 2, SzArray: false, Elem: TypeNode.Projection { Of: TypeNode.Tv { Scope: "method", I: 0 } } }],
            Ctx: [TypeNode.Tv { Scope: "method", I: 0 }] }])
            throw new InvalidOperationException("Rule-3 call descriptor lost type facts during the class-to-method frame transfer");

        var catalog = new ReferenceDotKtMetadata().Declare("Buffer`2", arity: 2, kotlin: true,
            sourceName: "Buffer", alias: "System.Collections.ObjectModel.ReadOnlyCollection",
            frame: new NullableRepresentationFrame(1, [], elementIndices: [0]));
        using var imported = ReferenceMetadataIndex.CatalogTestIndex(("Library", catalog));
        var element = new TypeNode.Fqn("System.Int32");
        var application = new TypeNode.Fqn("Buffer", [element]) { KotlinAssembly = "Library" };
        var policy = new GenericRepresentationPolicy(imported.Vocabulary.Aliases, imported);
        var receiver = ReceiverType(application, imported.OwnerRepresentationFrame(application), policy);
        var selected = MemberCallSubstitution.PlanRule3Helper(imported, application, "Read", null,
            false, false, 0, [], [], null, null, null, policy);
        if (receiver is not TypeNode.Fqn { Args: [TypeNode.Tv { Scope: "type", I: 1 }] }
            || !selected.TypeArgs.SequenceEqual(new TypeNode[] { element, element }))
            throw new InvalidOperationException("An alias receiver and its helper need distinct application and declaration frames");
    }

    static void MaterializedAppendSelfTest()
    {
        var alias = new BirClassDefinition { Name = "Alias", Kind = "class" };
        var kept = new BirClassDefinition { Name = "Kept", Kind = "class" };
        var host = new BirClassDefinition { Name = "Host", Kind = "class" };
        var helper = new BirClassDefinition { Name = "Helper", Kind = "class" };
        var first = new BirClassDefinition { Name = "FirstCallback", Kind = "class" };
        var second = new BirClassDefinition { Name = "SecondCallback", Kind = "class" };
        var original = new IBirTypeDeclaration[] { alias, kept };
        var continuing = new IBirTypeDeclaration[] { host, helper, kept };
        var file = new BirFileDeclaration { FileClass = "Appended", Types = continuing };
        var transitions = new AliasDeclarationTransitions();
        transitions.Record(file, original, continuing, new[] { new AliasDeclarationTransitions.Replacement(alias, host, helper) });
        static void Refused(Action action)
        {
            try { action(); } catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Alias materialization accepted an unreported occurrence transition");
        }
        file.Types = new IBirTypeDeclaration[] { host, helper, kept, first };
        Refused(() => transitions.ValidateSourceContinuations(new[] { file }));
        file.Types = new IBirTypeDeclaration[] { host, kept, helper, first };
        Refused(() => transitions.AdmitMaterializedTypes(file, new[] { first }));
        file.Types = new IBirTypeDeclaration[] { host, helper, first };
        Refused(() => transitions.AdmitMaterializedTypes(file, new[] { first }));
        file.Types = new IBirTypeDeclaration[] { host, helper, (BirClassDefinition)kept.DeepClone(), first };
        Refused(() => transitions.AdmitMaterializedTypes(file, new[] { first }));
        Refused(() => transitions.AdmitMaterializedTypes(new BirFileDeclaration(), Array.Empty<BirClassDefinition>()));
        file.Types = new IBirTypeDeclaration[] { host, helper, kept, first };
        transitions.AdmitMaterializedTypes(file, new[] { first });
        file.Types = new IBirTypeDeclaration[] { host, helper, kept, first, second };
        Refused(() => transitions.AdmitMaterializedTypes(file, new[] { first }));
        transitions.AdmitMaterializedTypes(file, new[] { second });
        var contract = new BirInterfaceDefinition { Name = "ReferenceContract", Kind = "interface" };
        file.Types = file.Types.OrEmpty().Concat(new IBirTypeDeclaration[] { contract }).ToArray();
        transitions.AdmitMaterializedTypes(file, new IBirTypeDeclaration[] { contract });
        transitions.ValidateSourceContinuations(new[] { file });
        if (!transitions.IsReplacedLogicalOwner(alias) || transitions.IsReplacedLogicalOwner(kept)
            || !transitions.TryOwner(file, 1, kept, out var position, out var retired) || position != 2 || retired
            || !transitions.TryOwner(file, 0, alias, out _, out retired) || !retired
            || !ReferenceEquals(original[0], alias) || !ReferenceEquals(continuing[2], kept))
            throw new InvalidOperationException("Alias append changed original logical owners or exact continuing positions");
        // No representation ledger is the normal reference-build capability.
        new AliasDeclarationTransitions().AdmitMaterializedTypes(file, new[] { second });
        transitions.Release();
    }

    static void OwnedVisibilitySelfTest()
    {
        foreach (var reverse in new[] { false, true })
        {
            var alias = new BirClassDefinition { Name = "kotlin.Array", Kind = "class" };
            var physical = new BirClassDefinition { Name = "PhysicalChild", Kind = "class", NestedIn = alias.Name, Vis = "private" };
            var semantic = new BirClassDefinition { Name = "SemanticChild", Kind = "class", SemanticOwner = alias.Name, Vis = "private" };
            var unrelated = new BirClassDefinition { Name = "Unrelated", Kind = "class", Vis = "private" };
            IBirTypeDeclaration[] declarations = { alias, physical, semantic, unrelated };
            var file = new BirFileDeclaration { Types = reverse ? declarations.Reverse().ToArray() : declarations };
            var transitions = new AliasDeclarationTransitions();
            using var refs = ReferenceMetadataIndex.Build(Array.Empty<string>(), runtimeStdlibBuild: true);
            refs.SetLocalEmittedTypes(new HashSet<string> { "kotlin.Array" });
            Apply(file, refs,
                new GenericRepresentationPolicy(new Dictionary<string, string>()), transitions, _ => { });
            if (physical.Vis.Value != "internal" || semantic.Vis.Value != "internal" || unrelated.Vis.Value != "private"
                || !file.Types.Value.Any(type => ReferenceEquals(type, physical))
                || !file.Types.Value.Any(type => ReferenceEquals(type, semantic))
                || !file.Types.Value.Any(type => ReferenceEquals(type, unrelated)))
                throw new InvalidOperationException("Alias child visibility depends on declaration order or widens an unrelated private declaration");
            transitions.Release();
        }
    }

    static void AliasHandoffSelfTest()
    {
        var variable = new TypeNode.Tv("method", 0);
        BirFunctionDeclaration Method(string id) => new() { Name = "read", DeclarationId = id, Static = false,
            Params = Array.Empty<BirParameter>(), TypeParams = new[] { new BirTypeParameter { Name = "R" } }, Ret = variable,
            Body = new IBirStatement[] { new BirReturn { Value = new BirCast { Type = variable,
                E = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")) } } } } };
        BirFieldDeclaration Field(string name, TypeNode type) => new() { Name = name, Static = true, Type = type,
            Attrs = new[] { new BirAttribute { Attr = new TypeNode.Fqn("kotlin.clr.ClrField") } } };
        var moved = Field("companion", new TypeNode.Fqn("Companion"));
        var retired = Field("discarded", new TypeNode.Fqn("kotlin.Int"));
        var frame = new NullableRepresentationFrame(1, new[] { 0 });
        var firstMethod = Method("retired-alias");
        var keptMethod = Method("kept-member");
        var first = new BirClassDefinition { Name = "kotlin.Array", Kind = "class", TypeParams = new[] { new BirTypeParameter { Name = "T", Variance = "out" } },
            Fields = new[] { moved, retired }, Methods = new[] { firstMethod }, KotlinSupertypesPre = SourceTypeFacts.Empty.MergeNullableFrame(frame) };
        var removed = new BirClassDefinition { Name = "kotlin.IntArray", Kind = "class" };
        var kept = new BirClassDefinition { Name = "Kept", Kind = "class", Methods = new[] { keptMethod } };
        var child = new BirClassDefinition { Name = "Companion", Kind = "class", SemanticOwner = first.Name,
            CompanionCarrier = new BirCompanionCarrier(), Vis = "private" };
        var original = new IBirTypeDeclaration[] { first, removed, kept, child };
        var file = new BirFileDeclaration { FileClass = "AliasHandoff", Types = original };
        using var refs = ReferenceMetadataIndex.Build(Array.Empty<string>(), runtimeStdlibBuild: true);
        refs.SetLocalEmittedTypes(new HashSet<string> { "kotlin.Array", "kotlin.IntArray" });
        var policy = GenericRepresentationPolicy.CreateSource(new[] { file }, new Dictionary<string, string> {
            ["kotlin.Array"] = "System.Array", ["kotlin.IntArray"] = "System.Int32[]" }, refs);
        policy.PrepareSourceLocations(new[] { file });
        var pending = UncheckedGenericCastReturnErasure.CaptureSource(new[] { file });
        UncheckedGenericCastReturnErasure.Apply(file, pending);
        var retiredMethods = new List<BirFunctionDeclaration>();
        var transitions = new AliasDeclarationTransitions();
        Apply(file, refs, policy, transitions, retiredMethods.Add);
        var host = (BirClassDefinition)file.Types.Value[0];
        if (file.Types.Value.Length != 3 || !ReferenceEquals(file.Types.Value[1], kept)
            || !ReferenceEquals(host.Fields.Value[0], moved) || !ReferenceEquals(original[0], first)
            || !ReferenceEquals(first.Methods.Value[0], firstMethod) || child.Vis.Value != "internal")
            throw new InvalidOperationException("Alias whole-type retirement changed kept source records or companion storage");
        var declarations = FBoundStarProjectionErasure.PrepareCurrentDeclarations(new[] { file }, policy, out var preparation);
        var nativeProofs = FBoundStarProjectionErasure.PrepareNativeProofs(declarations, refs, policy);
        var surface = FBoundStarProjectionErasure.PrepareCarrierSurface(preparation, nativeProofs, refs, policy);
        var realization = new FBoundStarProjectionErasure.CarrierRealizationContext(surface,
            FBoundStarProjectionErasure.CarrierProjectionContext.ForSource(surface.Demand, refs), refs,
            materializedType: (owner, type) => transitions.AdmitMaterializedTypes(owner, new[] { type }));
        FBoundStarProjectionErasure.RealizeCarriersSource(new[] { file }, realization,
            Array.Empty<SharedSyntheticSynthesis.CellStorage>(), (_, _) => null,
            (owner, types) => transitions.AdmitMaterializedTypes(owner, types));
        var ledger = new SourceDeclarationProjection(new[] { file }, declarations);
        foreach (var method in retiredMethods) ledger.RetireForest(method);
        foreach (var (_, field) in transitions.RetiredFields) ledger.RetireForest(field);
        var retiredFacts = pending.SourceDeclarations.ByIdentity["retired-alias"];
        var keptFacts = pending.SourceDeclarations.ByIdentity["kept-member"];
        ledger.SealSourceContinuations();
        policy.CompleteSourceContinuation(new[] { file }, transitions, ledger);
        UncheckedGenericCastReturnErasure.CompleteSourceDeclarations(pending, new[] { file }, transitions, ledger);
        var logical = AliasDeclarationTransitions.ReadLogicalHeaderFacts(first);
        if (!transitions.TryOwner(file, 0, first, out var aliasPosition, out var aliasRetired)
            || aliasPosition != -1 || !aliasRetired
            || !transitions.TryOwner(file, 2, kept, out var keptPosition, out var keptRetired)
            || keptPosition != 1 || keptRetired || ledger.RetiredTypes.Any()
            || ReferenceEquals(first, host) || logical.KotlinSupertypesPre.Value.NullableFrame.SourceArity != 1
            || logical.TypeParams.Value[0].Variance.Value != "out"
            || retiredFacts.SourceMethod != null || keptFacts.SourceMethod != null
            || retiredFacts.Return != variable || keptFacts.Return != variable
            || !ledger.IsRetired(firstMethod) || ledger.IsRetired(keptMethod)
            || !ReferenceEquals(kept.Methods.Value[0], keptMethod)
            || !transitions.IsReplacedLogicalOwner(first)
            || transitions.IsReplacedLogicalOwner((BirClassDefinition)first.DeepClone()))
            throw new InvalidOperationException("Alias logical facts, retired method or shifted exact owner continuation changed");
        var wrongLogical = (BirClassDefinition)first.DeepClone();
        var wrongRejected = false;
        try { transitions.TryOwner(file, 0, wrongLogical, out _, out _); }
        catch (InvalidOperationException) { wrongRejected = true; }
        if (!wrongRejected) throw new InvalidOperationException("An equal unreported alias owner was admitted");
        FBoundStarProjectionErasure.CompleteRealization(realization);
        if (!ReferenceEquals(file.Types.Value[0], host)
            || AliasDeclarationTransitions.ReadLogicalHeaderFacts(host).KotlinSupertypesPre.OrDefault()?.NullableFrame != null
            || logical.KotlinSupertypesPre.Value.NullableFrame.SourceArity != 1)
            throw new InvalidOperationException("Realization completion conflated a retired logical alias with its actual physical host");
        policy.CheckAliasNativeHandoff(moved, retired, ledger);
        declarations.CompleteSourceCustody(ledger);
        var retainedFields = host.Fields.Value;
        host.Fields = new[] { (BirFieldDeclaration)moved.DeepClone() };
        var refused = false;
        try { transitions.ValidateNativeField(moved); } catch (InvalidOperationException) { refused = true; }
        if (!refused) throw new InvalidOperationException("Alias handoff accepted an unreported native field replacement");
        host.Fields = retainedFields;
        transitions.Release();
        ledger.Release();
    }
}

sealed partial class GenericRepresentationPolicy
{
    internal void CheckAliasNativeHandoff(BirFieldDeclaration moved, BirFieldDeclaration retired,
        SourceDeclarationProjection ledger)
    {
        ledger.RequireOccurrence(moved); ledger.RequireOccurrence(retired);
        if (!IsNativeField(moved) || !IsNativeField(retired)
            || ledger.IsRetired(moved) || !ledger.IsRetired(retired)
            || _sourceNativeStorage.Count != 0 || _pendingNativeStorage != null)
            throw new InvalidOperationException("Alias native storage lost its exact continuing/detached occurrences or retained source staging");
    }
}
