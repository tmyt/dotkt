using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    internal static void DeclarationSourceSelfTest()
    {
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Typed suspend declarations: " + message);
        }
        var references = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        using var callSignatures = new ReferencedCallSignatures();
        var metadataFile = new BirFileDeclaration { FileClass = "MetadataOnly",
            Methods = Array.Empty<BirFunctionDeclaration>(), Types = Array.Empty<IBirTypeDeclaration>() };
        var metadataContext = new SuspendModuleContext(new[] { metadataFile },
            ReferenceMetadataIndex.Build(Array.Empty<string>()), new HashSet<string>(), false,
            new Dictionary<string, string>(), _ => false, null, null, null, new DeclarationTestTransitions(), callSignatures.ProjectColdCall);
        ApplyNamedSource(metadataContext);
        SuspendLambdaLowering.ApplyAll(metadataContext);
        Require(metadataContext.Stage0Complete && metadataContext.NamedEntries.Count == 0
            && metadataFile.Methods.Value.Length == 0 && metadataFile.Types.Value.Length == 0,
            "a module without suspend declarations or values required an unused continuation ABI");
        var any = new TypeNode.Fqn("kotlin.Any");
        var sourceReturn = new TypeNode.Nullable(new TypeNode.Tv("method", 0));
        var source = new BirFunctionDeclaration {
            Name = "visit", DeclarationId = "visit-source", DeclarationSourceName = "visit",
            ExplicitClrName = "selectedVisit", Mods = new BirModifiers { Suspend = true, Operator = true },
            Static = false, Abstract = true, Virtual = true, Ret = sourceReturn, SuspendRet = any,
            SuspendResult = sourceReturn, NullableGenericSuspendRet = sourceReturn,
            Params = new[] { new BirParameter { Name = "value", Type = any, KotlinType = sourceReturn } },
            TypeParams = new[] { new BirTypeParameter { Name = "M", Constraints = new TypeNode[] { any },
                ErasedInnerConstraints = new TypeNode[] { new TypeNode.Fqn("kotlin.Comparable", new TypeNode[] { new TypeNode.Tv("method", 0) }) } } },
            Overrides = new[] { new BirOverride { DeclarationId = "selected-base" } },
            PhysicalSlotBridge = true, ClrInterfaceSlotBridge = true, Vis = "public",
            ClrInterfaceImpls = new[] { new BirMethodImpl { Owner = new TypeNode.Fqn("SourceContract"), Member = "visit",
                Params = new TypeNode[] { any }, Ret = any } },
            ClrBaseImpls = OptionalField<BirMethodImpl[]>.Null,
            Body = Array.Empty<IBirStatement>(), Attrs = Array.Empty<BirAttribute>(),
        };
        RoundtripMetadata.AddSourceMethodIdentity(source, "sourceVisit");
        var sibling = (BirFunctionDeclaration)source.DeepClone();
        sibling.DeclarationId = "second-source"; sibling.ExplicitClrName = "secondVisit";
        var target = (BirFunctionDeclaration)source.DeepClone();
        target.DeclarationId = "contract-visit";
        target.ExplicitClrName = default;
        target.ClrInterfaceImpls = default;
        target.PhysicalSlotBridge = false;
        target.ClrInterfaceSlotBridge = false;
        var selected = RuntimeMethodDefinitions.IdentityOf(target);
        selected.OverrideOrigin = new("OriginalContract", "original-visit", []);
        source.ClrInterfaceImpls.Value[0].LocalMethodDefinition = selected;
        sibling.ClrInterfaceImpls.Value[0].LocalMethodDefinition = selected;
        var contract = new BirInterfaceDefinition { Name = "SourceContract", Kind = "interface", Methods = new[] { target } };
        var owner = new BirClassDefinition { Name = "SourceOwner", Kind = "class", Abstract = true,
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { source, sibling } };
        var file = new BirFileDeclaration { FileClass = "SourceFile", Methods = Array.Empty<BirFunctionDeclaration>(),
            Types = new IBirTypeDeclaration[] { owner, contract } };
        var signatures = new SourceDeclarationSignatures();
        file = signatures.Capture([file]).Single();
        owner = (BirClassDefinition)file.Types.Value[0];
        contract = (BirInterfaceDefinition)file.Types.Value[1];
        (source, sibling) = (owner.Methods.Value[0], owner.Methods.Value[1]);
        // At this point the physical lowering has already selected the erased return.
        source.Ret = any;
        sibling.Ret = any;
        var transitions = new DeclarationTestTransitions();
        var positions = new Dictionary<string, int[]> { ["visit-source"] = new[] { 0 } };
        var identities = new Dictionary<string, string> { ["visit-source"] = "original-source" };
        var context = new SuspendModuleContext(new[] { file }, references, new HashSet<string>(), false,
            new Dictionary<string, string> { ["kotlin.coroutines.Continuation"] = "ContinuationCarrier" },
            _ => false, null, positions, identities, transitions, callSignatures.ProjectColdCall);
        Require(context.NamedEntries.Count == 3 && ReferenceEquals(context.NamedEntries[0].Method, source)
            && ReferenceEquals(context.NamedEntries[1].Method, sibling), "physical signature equality collapsed actual declarations");
        ApplyNamedSource(context);
        var methods = owner.Methods.Value;
        Require(methods.Length == 4 && methods[0].Name.Value == "selectedVisit$dotkt_suspend"
            && methods[1].Name.Value == "visit" && methods[2].Name.Value == "secondVisit$dotkt_suspend"
            && methods[3].Name.Value == "visit", "cold/Task output or source-vector order changed");
        Require(transitions.Retired.Count == 3 && ReferenceEquals(transitions.Retired[0], source)
            && transitions.Published.Count == 6 && ReferenceEquals(file.Types.Value[0], owner),
            "actual declaration retirement/append identity changed");
        Require(ReferenceEquals(positions["visit-source"], positions["visit-source|cold"])
            && identities["visit-source|cold"] == "original-source|cold", "physical projection maps were rebuilt or lost");
        var cold = methods[0]; var task = methods[1];
        Require(cold.DeclarationId.Value == "visit-source|cold" && task.DeclarationId.Value == "visit-source"
            && cold.Overrides.Value[0].DeclarationId.Value == "selected-base"
            && cold.Overrides.Value[0].PhysicalDeclarationId.Value == "selected-base|cold"
            && !task.Overrides.Value[0].PhysicalDeclarationId.IsPresent, "semantic/physical declaration IDs crossed");
        Require(cold.Params.Value.Length == 2 && task.Params.Value.Length == 1
            && cold.Params.Value[1].Name.Value == "dotkt$sm$completion"
            && !ReferenceEquals(cold.Params.Value[0], source.Params.Value[0])
            && !ReferenceEquals(cold.Params.Value[0], task.Params.Value[0]), "independent parameter births/completion order changed");
        Require(cold.Abstract.Value && cold.Virtual.Value && !cold.Static.Value
            && task.Abstract.Value && task.SuspendBridge.Value && !cold.Mods.IsPresent
            && task.Mods.Value.Operator.Value && !task.Mods.Value.Suspend.IsPresent,
            "abstract/physical/Kotlin modality was conflated");
        Require(cold.SuspendSourceParams.Value.Length == 1 && task.SuspendSourceRet.Value == any
            && !ReferenceEquals(cold.SuspendSourceParams.Value, task.SuspendSourceParams.Value)
            && task.NullableGenericRet.Value == sourceReturn
            && task.Ret.Value is TypeNode.Fqn { Args.Length: 1 } && DenotesSuspendTask(references, (TypeNode.Fqn)task.Ret.Value),
            "saved source frame or selected Task result changed");
        // The core Task<T> is recognized by the definition its scope denotes, never by its spelling.
        var taskReturn = (TypeNode.Fqn)task.Ret.Value;
        Require(taskReturn.Assembly != null
            && !DenotesSuspendTask(references, taskReturn with { Assembly = "TaskNamesake" })
            && !DenotesSuspendTask(references, taskReturn with { Assembly = null }),
            "a same-named or unscoped Task`1 was classified as the core Task<T>");
        Require(cold.ClrInterfaceImpls.Value[0].Member.Value == "visit$dotkt_suspend"
            && cold.ClrInterfaceImpls.Value[0].Params.Value.Length == 2
            && task.ClrInterfaceImpls.Value[0].Ret.Value is TypeNode.Fqn { Args.Length: 1 } slotReturn
            && DenotesSuspendTask(references, slotReturn)
            && !cold.ClrBaseImpls.IsPresent && !task.ClrBaseImpls.IsPresent,
            "physical MethodImpl descriptor projection/presence changed");
        var selectedCold = contract.Methods.Value[0].LocalMethodDefinition;
        Require(selectedCold != null && !ReferenceEquals(selectedCold, selected)
            && ReferenceEquals(selectedCold.OverrideOrigin, selected.OverrideOrigin)
            && ReferenceEquals(cold.ClrInterfaceImpls.Value[0].LocalMethodDefinition, selectedCold)
            && ReferenceEquals(methods[2].ClrInterfaceImpls.Value[0].LocalMethodDefinition, selectedCold)
            && ReferenceEquals(contract.Methods.Value[1].LocalMethodDefinition, selected)
            && ReferenceEquals(task.ClrInterfaceImpls.Value[0].LocalMethodDefinition, selected),
            "selected MethodImpl did not follow its distinct cold and Task declarations");

        var bodyStatement = new BirExpressionStatement { Expr = new BirLocal { Binding = new BirLocalBinding() } };
        var movable = new BirFunctionDeclaration { Body = new IBirStatement[] { bodyStatement } };
        var moved = context.AcquireBody(new SourceFunctionInput.Named(file, owner, movable, "", []));
        Require(ReferenceEquals(moved[0], bodyStatement) && movable.Body.Value.Length == 0,
            "app body was cloned instead of moved");
        var lambda = new BirNewSuspendLambda { Body = new IBirStatement[] { bodyStatement } };
        var lambdaBody = context.AcquireBody(new SourceFunctionInput.Lambda(file, owner, lambda, "lambda", [], 0, false, false));
        Require(ReferenceEquals(lambdaBody[0], bodyStatement) && lambda.Body.Value.Length == 0,
            "lambda body was cloned or retained in two continuing owners");
        var retained = new BirFunctionDeclaration { Body = new IBirStatement[] { bodyStatement } };
        using var localReferences = ReferenceMetadataIndex.Build([], metadataBuild: true);
        var runtimeTypes = new HashSet<string> { ContinuationImplFqn };
        localReferences.SetLocalEmittedTypes(runtimeTypes);
        var local = new SuspendModuleContext(new[] { file }, localReferences, runtimeTypes, false,
            new Dictionary<string, string> { ["kotlin.coroutines.Continuation"] = "ContinuationCarrier" },
            _ => false, null, null, null, transitions, callSignatures.ProjectColdCall);
        var independent = local.AcquireBody(new SourceFunctionInput.Named(file, owner, retained, "", []));
        Require(ReferenceEquals(retained.Body.Value[0], bodyStatement) && !ReferenceEquals(independent[0], bodyStatement)
            && transitions.Cloned.Contains(bodyStatement), "retained source body was mutated or independent birth was not reported");
        Require(cold.SlotSourceOrigin is null, "the implementation-only cold entry acquired a source return proof");
        Require(signatures.TryGetValue("visit-source", out var signature), "the authored suspend signature was not captured");
        task.RoundtripDeclarationIdentity = new BirRoundtripDeclarationIdentity {
            DeclarationId = "visit-source", DeclarationSourceName = "visit", DeclarationSemanticSignature = signature,
        };
        RoundtripMetadata.FinalizeDeclarationRecords(file, runtimeMode: false);
        var member = task.Attrs.Value.Single(attribute => attribute.Attr.OrDefault() is TypeNode.Fqn { Name: MemberMetadataCodec.AttributeName });
        var facts = MemberMetadataCodec.Decode(BirCarrier.DotKtAbiV1,
            ((BirOpaqueBytes)member.Args.Value[1]).Bytes.Value, MemberMetadataTarget.Method, sourceArity: 1);
        Require(facts.SuspendResult is MemberSuspendResult.SourceReturn, "the source-facing Task bridge lost its logical return occurrence");

        var inherited = new BirFunctionDeclaration {
            Name = "visit", FakeOverride = true, Abstract = true, Virtual = true, Static = false,
            Mods = new BirModifiers { Suspend = true }, Ret = any, SuspendRet = any, SuspendResult = any,
            Params = Array.Empty<BirParameter>(), Body = Array.Empty<IBirStatement>(),
            Overrides = new[] { new BirOverride { DeclarationId = "selected-base" } },
        };
        var inheritedId = DeclarationIdentityBinding.InheritedProjectionId("InheritedOwner", new[] { "selected-base" });
        var carrierId = FBoundStarProjectionErasure.ExistentialSlotIdentity(inheritedId, "InheritedOwner");
        var carrier = (BirFunctionDeclaration)inherited.DeepClone();
        carrier.Name = "projectedVisit";
        carrier.FakeOverride = false;
        carrier.Overrides = default;
        carrier.ExistentialCallable = ExistentialCallableRole.Slot;
        RoundtripMetadata.PublishPhysicalMethodDefinition(carrier, carrierId);
        RoundtripMetadata.AddSourceMethodIdentity(carrier, "visit", inheritedId);
        var inheritedOwner = new BirInterfaceDefinition { Name = "InheritedOwner", Methods = new[] { inherited, carrier } };
        var inheritedFile = new BirFileDeclaration { FileClass = "InheritedFile", Types = new IBirTypeDeclaration[] { inheritedOwner } };
        ApplyNamedSource(new SuspendModuleContext(new[] { inheritedFile }, references, new HashSet<string>(), false,
            new Dictionary<string, string> { ["kotlin.coroutines.Continuation"] = "ContinuationCarrier" },
            _ => false, null, null, null, new DeclarationTestTransitions(), callSignatures.ProjectColdCall));
        RoundtripMetadata.PrepareMetadata(inheritedFile, runtimeMode: false,
            (_, _, _, _) => throw new InvalidOperationException("An inherited projection acquired a source declaration ID"));
        Require(inheritedOwner.Methods.OrEmpty().Select(method => method.RoundtripDeclarationIdentity.Value.DeclarationId.Value)
            .SequenceEqual(new[] { inheritedId + "|cold", inheritedId, carrierId + "|cold", carrierId }),
            "the selected inherited entries must have binary IDs without creating source declarations");
        var inheritedCold = inheritedOwner.Methods.Value[0].LocalMethodDefinition;
        var inheritedTask = inheritedOwner.Methods.Value[1].LocalMethodDefinition;
        Require(!ReferenceEquals(inheritedCold, inheritedTask)
            && inheritedCold?.OverrideOrigin is { Owner: "InheritedOwner", Lineage: [{ DeclarationId.HasValue: true }] } inheritedOrigin
            && inheritedOrigin.Lineage[0].DeclarationId.Value == "selected-base"
            && ReferenceEquals(inheritedOrigin, inheritedTask?.OverrideOrigin),
            "the two physical inherited slots must both retain their selected source lineage");
        RoundtripMetadata.FinalizeDeclarationRecords(inheritedFile, runtimeMode: false);
        Console.WriteLine("[typed suspend declarations] self-test OK (actual registry, cold/Task source identities, MethodImpls, order, explicit births and body moves)");
    }

    sealed class DeclarationTestTransitions : SourceDeclarationTransitions
    {
        internal CurrentDeclarationBindings Bindings;
        internal override (BirFunctionDeclaration Method, IBirTypeDeclaration Owner) LocalDelegateTarget(IBirExpression target) => Bindings.LocalDelegateTarget(target);
        internal readonly List<BirGraphValue> Cloned = new();
        internal readonly List<BirFunctionDeclaration> Retired = new(), Published = new();
        internal override BirGraphValue CloneIndependent(BirGraphValue source) { Cloned.Add(source); return source.DeepClone(); }
        internal override void RetireDiscardedSubtree(BirGraphValue source) { }
        internal override void ProjectMethod(BirFunctionDeclaration origin, BirFunctionDeclaration projection) { }
        internal override void RetireMethod(BirFileDeclaration file, IBirTypeDeclaration owner, BirFunctionDeclaration method)
        {
            if (!(owner?.Methods.OrEmpty() ?? file.Methods.OrEmpty()).Any(current => ReferenceEquals(current, method)))
                throw new InvalidOperationException("Suspend retirement was reported after removal");
            Retired.Add(method);
        }
        internal override void PublishMethods(BirFileDeclaration file, IBirTypeDeclaration owner, IReadOnlyList<BirFunctionDeclaration> methods)
        {
            foreach (var method in methods)
                if (!(owner?.Methods.OrEmpty() ?? file.Methods.OrEmpty()).Any(current => ReferenceEquals(current, method)))
                    throw new InvalidOperationException("Suspend append was reported before attachment");
            Published.AddRange(methods);
        }
        internal override void PublishTypes(BirFileDeclaration file, IReadOnlyList<IBirTypeDeclaration> types) { }
        internal override void RetireTypes(BirFileDeclaration file, IReadOnlyList<IBirTypeDeclaration> types) { }
    }
}
