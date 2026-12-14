using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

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
        var ownerVariable = new TypeNode.Tv("type", 0);
        var methodVariable = new TypeNode.Tv("method", 0);
        var callback = new TypeNode.Fn(false, methodVariable, new TypeNode[] { new TypeNode.Tv("type", 1) });
        var construction = new BirNew { Type = new TypeNode.Fqn("probe.Outer.Target", [ownerVariable]) {
                KotlinAssembly = "KotlinProducer", Classifier = new("probe", ["Outer"], "Target"),
            },
            ArgTypes = new TypeNode[] { ownerVariable }, MemberSignature = new TypeNode[] { ownerVariable },
            Args = new IBirExpression[] { new BirThis() } };
        var suspend = new BirNewSuspendLambda { Arity = 0, CapValues = new IBirExpression[] { new BirThis() },
            Body = new IBirStatement[] { new BirReturn { Value = new BirThis() } } };
        var source = new BirFunctionDeclaration { Name = "Read", DeclarationId = "alias-test",
            DeclarationSourceName = "Read", TypeParams = new[] { new BirTypeParameter { Name = "R" } },
            Params = new[] { new BirParameter { Name = "callback", Type = callback, FunctionSignatureType = callback } },
            Ret = new TypeNode.Tv("type", 1), Body = new IBirStatement[] {
                new BirExpressionStatement { Expr = construction }, new BirExpressionStatement { Expr = suspend } } };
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
        Require(hoistedNew.Type.Value is TypeNode.Fqn { KotlinAssembly: "KotlinProducer",
                Classifier: { PackageName: "probe", OwnerPath: ["Outer"], Name: "Target" },
                Args: [TypeNode.Tv { Scope: "method", I: 0 }] }
            && hoistedNew.ArgTypes.Value[0] == new TypeNode.Tv("method", 0)
            && hoistedNew.MemberSignature.Value[0] == ownerVariable
            && hoistedNew.Args.Value[0] is BirLocal { Name.Value: "__self" }
            && hoistedSuspend.CapValues.Value[0] is BirLocal { Name.Value: "__self" }
            && ((BirReturn)hoistedSuspend.Body.Value[0]).Value.Value is BirThis
            && construction.Args.Value[0] is BirThis && source.Ret.Value == new TypeNode.Tv("type", 1),
            "source identity, foreign descriptor or suspend receiver boundary changed");

        var nativeArray = new TypeNode.Array(new TypeNode.Fqn("Target", [ownerVariable]) { Assembly = "NativeProducer" },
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
            TypeArgs = new TypeNode[] { methodVariable, ownerVariable } };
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
        var staticUse = new BirCallStatic { Method = "liftedSourceName", DeclarationId = liftId, CalleeOwner = lexicalOwner };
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
        OrdinaryReferencedHelperSelfTest();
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
    }

    static void OrdinaryReferencedHelperSelfTest()
    {
        using var directory = new TempDirectoryForAliasTest();
        var core = typeof(object).Assembly;
        const string assemblyName = "OrdinaryAliasHelpers", ownerName = "Probe.Alias", sourceId = "alias-body";
        const string selectedOwner = "Probe.RelocatedHelper";
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(assemblyName), core);
        assembly.SetCustomAttribute(new(typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)]),
            [ReferenceMetadataReader.DotKtAssemblyMarkerKey, ReferenceMetadataReader.DotKtAssemblyMarkerValue]));
        var module = assembly.DefineDynamicModule(assemblyName);
        var carrier = module.DefineType(DeclarationIdentityCodec.AttributeName,
            TypeAttributes.Public | TypeAttributes.Sealed, typeof(Attribute));
        carrier.SetCustomAttribute(new(typeof(CompilerGeneratedAttribute).GetConstructor([]), []));
        var ctor = carrier.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(string), typeof(byte[])]);
        var ctorBody = ctor.GetILGenerator();
        ctorBody.Emit(OpCodes.Ldarg_0);
        ctorBody.Emit(OpCodes.Call, typeof(Attribute).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, []));
        ctorBody.Emit(OpCodes.Ret);
        carrier.CreateType();

        var source = module.DefineType(ownerName, TypeAttributes.Public);
        Method(source, "Read", MethodAttributes.Public, [typeof(string)], sourceId);
        source.CreateType();
        var helpers = module.DefineType(ReferenceMetadataIndex.HelperTypeName(ownerName), TypeAttributes.Public);
        Method(helpers, "Read", MethodAttributes.Public | MethodAttributes.Static, [typeof(object), typeof(string)], null);
        helpers.CreateType();
        var relocated = module.DefineType(selectedOwner, TypeAttributes.Public);
        Method(relocated, "SelectedRead", MethodAttributes.Public | MethodAttributes.Static, [typeof(object), typeof(string)], DeclarationIdentity(sourceId));
        relocated.CreateType();
        var path = Path.Combine(directory.Path, assemblyName + ".dll");
        assembly.Save(path);
        const string otherAssembly = "OrdinaryAliasNamesake";
        var namesake = new PersistedAssemblyBuilder(new AssemblyName(otherAssembly), core);
        namesake.DefineDynamicModule(otherAssembly).DefineType(ownerName, TypeAttributes.Public).CreateType();
        var namesakePath = Path.Combine(directory.Path, otherAssembly + ".dll");
        namesake.Save(namesakePath);
        using var refs = ReferenceMetadataIndex.Build([core.Location, path, namesakePath]);
        var selected = new TypeNode.Fqn(ownerName) { KotlinAssembly = assemblyName };
        var decoy = new TypeNode.Fqn(ownerName) { Assembly = otherAssembly };
        if (!refs.IsRule3Declaration(sourceId, selected) || refs.IsRule3Declaration(sourceId, decoy))
            throw new InvalidOperationException("Rule-3 role did not stay on the selected owner TypeDef");
        var integer = new TypeNode.Fqn("kotlin.Int");
        var nullableText = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.String"));
        var plan = MemberCallSubstitution.PlanRule3Helper(refs, selected, "Read", sourceId,
            true, true, 1, [nullableText], [], integer, integer, null,
            new GenericRepresentationPolicy(new Dictionary<string, string> { [ownerName] = "System.Object" }));
        if (plan.ProjectedHelperReceiver != null || plan.MemberRef is not {
            Assembly: assemblyName, Name: "SelectedRead", DeclaringType: TypeNode.Fqn { Name: selectedOwner } })
            throw new InvalidOperationException("Ordinary alias helper did not retain the selected MethodDef rather than its same-shape namesake");
        var call = MemberCallSubstitution.RenderRule3HelperCall(plan,
            [new BirLocal { Name = "receiver" }, new BirLocal { Name = "argument" }], refs);
        if (call.DeclarationId.HasValue || !call.DotktDeclarationIdentityBound.OrDefault()
            || call.Method.OrDefault() != "SelectedRead"
            || call.Owner.OrDefault() is not TypeNode.Fqn { Assembly: assemblyName })
            throw new InvalidOperationException("External alias helper was left as an unbound frontend declaration");
        ClrMemberResolution.ResolveReferencedStaticCalls(call, refs, null, null, _ => null, _ => { });
        if (call.MemberRef.OrDefault()?.Name.OrDefault() != "SelectedRead")
            throw new InvalidOperationException($"Referenced-call binding replaced the selected alias helper with '{call.MemberRef.OrDefault()?.Name.OrDefault()}'");
        if (call.Sig.OrEmpty() is not [_, TypeNode.Nullable { Of: TypeNode.Fqn { Name: "kotlin.String" } }]
            || call.MemberRef.Value.ParameterTypes.OrEmpty() is not [_, TypeNode.Fqn { Name: "System.String" }])
            throw new InvalidOperationException("An alias helper's CLR reference replaced its nullable Kotlin argument slot");

        void Method(TypeBuilder owner, string name, MethodAttributes flags, Type[] parameters, string id)
        {
            var method = owner.DefineMethod(name, flags, typeof(int), parameters);
            if (id != null) method.SetCustomAttribute(new(ctor, [BirCarrier.MessagePackV1, DeclarationIdentityCodec.Encode(new(id))]));
            var body = method.GetILGenerator();
            body.Emit(OpCodes.Ldc_I4_0);
            body.Emit(OpCodes.Ret);
        }
    }

    sealed class TempDirectoryForAliasTest : IDisposable
    {
        readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("dotkt-ordinary-alias-helper-");
        public string Path => directory.FullName;
        public void Dispose() => directory.Delete(recursive: true);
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
                E = new BirLocal { Name = "value", Sty = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")) } } } } };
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
