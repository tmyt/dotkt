// bir2cir — lower a module of named Backend IR (BIR) inputs into typed CLR IR (CIR).
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;

public static class Bir2Cir
{
    // Several lowering passes still own process-wide state (e.g. InlineBirStash).
    static readonly object LoweringLock = new();

    /// <summary>
    /// Lower one application module from named, independently formatted BIR buffers produced
    /// by this toolchain. Names are logical paths used for diagnostics and output names.
    /// Compile references are assembly paths. Results include synthetic files and
    /// use logical .cir.json names regardless of the CLI transport, without serializing or writing the models.
    /// </summary>
    /// <remarks>
    /// Calls are serialized. Each call builds a fresh reference index and decodes a new
    /// graph. Internal local identifiers are not stable declaration identities across compilations.
    /// Output names use only the input basename, not its directory. Supply distinct
    /// basenames if the host uses these names as keys.
    /// </remarks>
    public static IReadOnlyList<(string OutputName, CirFileDeclaration Model)> Lower(
        IReadOnlyList<BirBuffer> inputs,
        IReadOnlyList<string> compileReferences, bool release = false)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(compileReferences);
        if (inputs.Count == 0) throw new ArgumentException("Expected at least one BIR input", nameof(inputs));
        return Lower(inputs, new BirLoweringOptions { CompileReferences = compileReferences, Release = release });
    }

    /// <summary>Lower named BIR inputs with explicit application build policy and diagnostics.</summary>
    /// <remarks>The input sequence is enumerated once on the calling thread. Buffers must remain
    /// stable until the synchronous call returns.</remarks>
    public static IReadOnlyList<(string OutputName, CirFileDeclaration Model)> Lower(
        IEnumerable<BirBuffer> inputs, BirLoweringOptions options)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return LowerModule(RequireInputs(inputs), ApplicationOptions(options))
            .CirFiles.Select(file => (file.OutputName, file.Model)).ToArray();
    }

    static LoweringOptions ApplicationOptions(BirLoweringOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.CompileReferences);
        if (options.MaxDegreeOfParallelism is int degree)
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(degree, nameof(BirLoweringOptions.MaxDegreeOfParallelism));
        return new(options.CompileReferences, BuildStdlibMode.App,
            options.ReflectionRestricted, options.Release, options.Diagnostic, TargetRuntime: options.TargetRuntime,
            MaxDegreeOfParallelism: options.MaxDegreeOfParallelism, AssemblyName: options.AssemblyName);
    }

    /// <summary>Share a reference snapshot across independent application modules.</summary>
    /// <remarks>Keep the referenced images and their sidecars unchanged until disposal.
    /// Create a new session when the references, target runtime or compilation policy change.</remarks>
    public static Session CreateSession(BirLoweringOptions options) => CreateSession(options, default);

    /// <summary>Open a shared reference snapshot. Cancellation applies to construction only.</summary>
    public static Session CreateSession(BirLoweringOptions options, CancellationToken cancellation)
    {
        var application = ApplicationOptions(options);
        lock (Gate())
        {
            cancellation.ThrowIfCancellationRequested();
            return new Session(application with { CompileReferences = application.CompileReferences.ToArray() }, cancellation);
        }
    }

    /// <summary>Owns a fixed reference set. Calls serialize with all other lowering calls.</summary>
    public sealed class Session : IDisposable
    {
        readonly LoweringOptions options;
        ReferenceMetadataIndex.Snapshot references;

        internal Session(LoweringOptions options, CancellationToken cancellation)
        {
            this.options = options;
            references = ReferenceMetadataIndex.BuildSnapshot(options.CompileReferences,
                diagnostic: options.Diagnostic, targetRuntime: options.TargetRuntime, cancellation: cancellation);
        }

        /// <summary>Lower one module. No input declarations carry over from earlier calls.</summary>
        public IReadOnlyList<(string OutputName, CirFileDeclaration Model)> Lower(IEnumerable<BirBuffer> inputs) =>
            Lower(inputs, options.Diagnostic);

        /// <summary>Lower one module with its own diagnostic callback. The session option callback still
        /// receives diagnostics from the fixed reference snapshot, including lazily loaded reference data.</summary>
        public IReadOnlyList<(string OutputName, CirFileDeclaration Model)> Lower(IEnumerable<BirBuffer> inputs,
            Action<BirLoweringDiagnostic> diagnostic)
        {
            ArgumentNullException.ThrowIfNull(inputs);
            return LowerModule(RequireInputs(inputs), options with { Diagnostic = diagnostic }, this)
                .CirFiles.Select(file => (file.OutputName, file.Model)).ToArray();
        }

        /// <summary>Lower one module and report exact definition origins established by its producers.</summary>
        /// <remarks>Reports reference the same CIR instances returned by this call. Origins are not
        /// emitted into BIR, CIR, or metadata. An unavailable origin produces no report.</remarks>
        public IReadOnlyList<(string OutputName, CirFileDeclaration Model)> LowerWithOrigins(
            IEnumerable<BirBuffer> inputs, Action<BirDefinitionOrigin> reportOrigin,
            Action<BirLoweringDiagnostic> diagnostic = null, Action<BirInlineBodyUse> reportInlineUse = null)
        {
            ArgumentNullException.ThrowIfNull(inputs);
            ArgumentNullException.ThrowIfNull(reportOrigin);
            var origins = new HostedDefinitionOrigins(reportInlineUse != null);
            var request = diagnostic == null ? options : options with { Diagnostic = diagnostic };
            var files = LowerModule(RequireInputs(inputs), request, this, origins).CirFiles;
            foreach (var origin in origins.Finish(files)) reportOrigin(origin);
            if (reportInlineUse != null)
                foreach (var use in origins.InlineBodyUses) reportInlineUse(use);
            return files.Select(file => (file.OutputName, file.Model)).ToArray();
        }

        internal ReferenceMetadataIndex OpenModule() =>
            (references ?? throw new ObjectDisposedException(nameof(Session))).OpenModule();

        public void Dispose()
        {
            lock (Gate())
            {
                references?.Dispose();
                references = null;
            }
        }
    }

    static IEnumerable<BirBuffer> RequireInputs(IEnumerable<BirBuffer> inputs)
    {
        using var enumerator = inputs.GetEnumerator();
        if (!enumerator.MoveNext()) throw new ArgumentException("Expected at least one BIR input", nameof(inputs));
        do { yield return enumerator.Current; } while (enumerator.MoveNext());
    }

    static object Gate()
    {
        if (Monitor.IsEntered(LoweringLock))
            throw new InvalidOperationException("Recursive BIR lowering is not supported");
        return LoweringLock;
    }

    static ReferenceMetadataIndex BuildReferences(LoweringOptions options) =>
        ReferenceMetadataIndex.Build(options.CompileReferences,
            metadataBuild: options.RefBuild, runtimeStdlibBuild: options.SubstituteStdlibBuild,
            diagnostic: options.Diagnostic, traceSuspends: options.TraceSuspends, targetRuntime: options.TargetRuntime);

    static (IReadOnlyList<BirFile> BirFiles, List<CirFile> CirFiles, int RefCount) LowerModule(
        IEnumerable<BirBuffer> inputs, LoweringOptions options, Session session = null,
        HostedDefinitionOrigins origins = null)
    {
        lock (Gate())
        {
            try
            {
                using var refs = session?.OpenModule() ?? BuildReferences(options);
                return new Pipeline(options, origins).Lower(inputs, refs);
            }
            finally
            {
                // Do not retain a module's decisions or source graph in a long-lived host.
                ClosureSynthesis.ClearPendingCaptureRefusals();
                InlineBirStash.Reset();
                OwnerConstrainedMethodLowering.Reset(null);
                ForeignStarProjectionBinding.ResetModule();
                StarProjectionLowering.ResetModule();
                CapturedGenericInvocation.ResetModule();
                DeclarationSignatureIdentity.ResetModule();
                ContinuationErasure.ResetModule();
                KotlinRuntimeTypeWitness.ValueRepresentations = null;
                MemberCallSubstitution.ResetModule();
                NullableTvErasureCallRealign.ResetModule();
                DelegateTargetSlotAlignment.ResetModule();
            }
        }
    }

    static BirBuffer ReadInput(string input)
    {
        try { return BirBuffer.Read(input); }
        catch (NotSupportedException ex) { throw new UsageException($"bir2cir: {ex.Message}"); }
    }

    static void Run(DriverOptions options)
    {
        Directory.CreateDirectory(options.OutDir);
        var (birFiles, cirFiles, refCount) = LowerModule(options.Inputs.Select(ReadInput), options.Lowering with
        {
            TraceSuspends = Environment.GetEnvironmentVariable("DOTKT_BIR2CIR_DEBUG_SUSPEND") == "1",
            Diagnostic = diagnostic => Console.Error.WriteLine(diagnostic.Code == null
                ? diagnostic.Message : $"bir2cir: warning {diagnostic.Code}: {diagnostic.Message}"),
        });
        foreach (var file in cirFiles)
        {
            var name = options.CirFormat == DotKt.Cir.CirFileFormat.MessagePack
                ? file.OutputName[..^".json".Length] + ".msgpack" : file.OutputName;
            DotKt.Cir.CirFileCodec.Write(Path.Combine(options.OutDir, name), file.Model, options.CirFormat);
        }

        var suspend = SuspendShapeAnalysis.Combine(birFiles.Select(f => f.Suspend));
        Console.Error.WriteLine(
            $"bir2cir: lowered {birFiles.Count} BIR file(s) -> {options.OutDir} ({refCount} ref(s), build: {(options.Lowering.RefBuild ? "reference" : "substitute/app")}, suspend: {suspend.FunctionCount} fn)");
    }

    static int Main(string[] args)
    {
        try
        {
            args = ResponseFileArguments.Expand(args);
            if (args is ["--link-stdlib", var referenceImage, var runtimeImage])
            {
                StdlibLinkMap.Generate(referenceImage, runtimeImage);
                return 0;
            }
            if (args is ["--stdlib-ordered-dictionary", "--compile-refs", var framework])
            {
                var paths = ManagedReferenceCatalog.Split(framework);
                if (paths.Length == 0) throw new UsageException("bir2cir: expected framework compile references");
                using var references = ReferenceMetadataIndex.Build(paths);
                Console.WriteLine(references.RuntimeCapabilities.SupportsOrderedDictionary() ? "present" : "absent");
                return 0;
            }
            if (args is ["--selftest-target-runtime", _] or ["--selftest-target-runtime", _, _])
            {
                TargetRuntimeCapabilitiesTests.Run(ManagedReferenceCatalog.Split(args[1]),
                    args.Length == 3 ? ManagedReferenceCatalog.Split(args[2]) : null);
                return 0;
            }
            if (args.Length == 1 && args[0] == "--selftest-carrier-transport")
            {
                CarrierTransportTests.Run();
                TypeNodeCarrierSelfTest.Run();
                ExecutableBirCodec.SelfTest();
                return 0;
            }
            // Exercise the shared DotKt.Ir codecs and this tool's BIR/carrier codecs through their live assemblies.
            // tests/ir/run-schema.sh runs these self-tests beside the document-level schema checks, without
            // compiling a second copy of the shared model.
            if (args.Length == 1 && args[0] == "--selftest")
            {
                TypeNodeSelfTest.Run();
                TypeNodeCarrierSelfTest.Run();
                CarrierTransportTests.Run();
                MemberRefNodeSelfTest.Run();
                DotKt.Cir.AttributeSelfTest.Run(JsonOptions.Indented);
                AttributeProjection.SelfTest();
                PInvokeLowering.SelfTest();
                TypedAttributeBinding.SelfTest();
                ForeignNullableGenericCrossing.SelfTest();
                DotKt.Cir.DeclarationSelfTest.Run();
                DotKt.Cir.ExecutableSelfTest.Run();
                DotKt.Cir.MessagePackSelfTest.Run();
                CirDeclarationProjection.SelfTest();
                CirDeclarationProjection.SelfTestExecutable();
                CirFinalizationTests.Run();
                AliasConstructorDelegationExpansion.SelfTest();
                AliasHelperHoist.SelfTest();
                AliasDeclarationTransitions.HeaderFactsSelfTest();
                DeclarationRename.SourceSelfTest();
                MemberStrip.SelfTestSource();
                InheritedDefaultFakeOverrideElision.SelfTestSource();
                DeclarationIdentityBinding.SelfTest();
                PhysicalIdentityConsumptionTests.SelfTest();
                KotlinPropertyAccessors.FinalizationSourceSelfTest();
                NullableGenericOverloadCollision.SourceSelfTest();
                CurrentDeclarationBindingsTests.SelfTest();
                BirTypeLowering.PhysicalContextSelfTest();
                BirTypeLowering.SourceSelfTest();
                SourceStampSanity.SourceSelfTest();
                KotlinHashStorageLowering.CompleteSourceSelfTest();
                KotlinPropertyAccessors.AllocationSourceSelfTest();
                ValueRepresentationLowering.PlacementSourceSelfTest();
                FBoundStarProjectionErasure.CurrentDeclarationPreparationSelfTest();
                FBoundStarProjectionErasure.FieldAccessorsSourceSelfTest();
                FBoundStarProjectionErasure.MethodPreparationSourceSelfTest();
                FBoundStarProjectionErasure.NativeProofSourceTransferSelfTest();
                FBoundStarProjectionErasure.CarrierDemandSourceSelfTest();
                FBoundStarProjectionErasure.ProjectionContextSelfTest();
                FBoundStarProjectionErasure.AlignmentSourceSelfTest();
                FBoundStarProjectionErasure.ParameterProjectionSourceSelfTest();
                FBoundStarProjectionErasure.SynthesisSourceSelfTest();
                FBoundStarProjectionErasure.ReferenceContractsSourceSelfTest();
                FBoundStarProjectionErasure.ConstructionSourceSelfTest();
                OwnerConstrainedMethodLowering.ContinuationSourceSelfTest();
                FBoundStarProjectionErasure.ConstraintSurfacesSourceSelfTest();
                FBoundStarProjectionErasure.NormalizationSourceSelfTest();
                FBoundStarProjectionErasure.RewriteSourceSelfTest();
                FBoundStarProjectionErasure.LateTypesSourceSelfTest();
                GenericArrayStorageLowering.SourceTypeOperationSelfTest();
                ExistentialSharedCellAlignment.SelfTestSource();
                SourceDeclarationSignatures.SelfTest();
                DeclarationSignatureIdentity.SelfTest();
                ForeignStarProjectionBinding.SelfTest();
                ForeignStarProjectionBinding.SelfTestSource();
                ExactMutableViewDispatch.SelfTestSource();
                MemberCallSubstitution.StaticCollectionPreferenceSelfTest();
                MemberCallSubstitution.SourceDeclarationSnapshotsSelfTest();
                MemberCallSubstitution.FactoriesSourceSelfTest();
                MemberCallSubstitution.SourceCallsSelfTest();
                FunctionSignatureIdentity.SelfTest();
                FunctionValueRepresentation.SelfTestSourceFacts();
                BirNodeType.SelfTest();
                CapturedGenericInvocation.SelfTestSourceFacts();
                CapturedGenericInvocation.SelfTestPhysicalInvocation();
                SourceModuleIndex.SelfTest();
                InheritedClassInterfaceBridge.SourceSelfTest();
                InheritedClassInterfaceBridge.LateSourceSelfTest();
                CovariantInterfaceReturnBridge.SourceSelfTest();
                BirFileCodec.SelfTest();
                BirFileCodec.InMemoryLoweringTest();
                BirInputDecodingTests.SelfTest();
                BirGraphMutationTests.SelfTest();
                ClrTypeVariance.SelfTest();
                PhysicalValueCoercion.SelfTest();
                TypedPhysicalValueCoercion.SelfTest();
                TypedPhysicalOperandNormalization.SelfTest();
                TypedPhysicalDelegateAdapter.SelfTest();
                ClrMemberResolution.SelfTestTypedDelegateSlots();
                ClrMemberResolution.SelfTestTypedInterfaceSlots();
                ProjectedCallableEntries.SelectedSlotRetirementSelfTest();
                ClrMemberResolution.SelfTestTypedBaseConstructors();
                ClrMemberResolution.TypedExactCallSelfTest();
                RuntimeMethodDefinitions.ForwarderGuardSelfTest();
                ClrMemberResolution.DeclarationBindingsSelfTest();
                ClrMemberResolution.SourceDescriptorSelfTest();
                ClrMemberResolution.SourceLocalDelegateTargetsSelfTest();
                ClrMemberResolution.SourceLocalConstructorsSelfTest();
                ClrMemberResolution.PhysicalLocalDelegateTargetsSourceSelfTest();
                LocalRuntimeStaticCalls.SelfTest();
                ClrMemberResolution.SourceInheritedExternalCallsSelfTest();
                ClrMemberResolution.NativeCallsSourceSelfTest();
                ClrMemberResolution.NativeStorageSourceSelfTest();
                ClrMemberResolution.ObjectOverrideRoleSourceSelfTest();
                ClrMemberResolution.NativeTemplatesSourceSelfTest();
                ClrMemberResolution.TypedGenericParameterFactsSelfTest();
                BirGraphNameFieldsTests.SelfTest();
                PrimitiveOperatorLowering.SelfTest();
                SourceGraphRewrite.SelfTest();
                ForInLowering.SelfTestTypedRangePrefix();
                ArrayConstructionLowering.SelfTestSource();
                CharCodeInvokeLowering.SelfTestSource();
                NetInteropBinding.TypedSelfTest();
                PropertyReferenceFunctionLowering.SelfTestSource();
                LocalStaticOwnerBinding.SelfTestSource();
                DeclarationSelectionCustody.SelfTest();
                NullableTvErasureCallRealign.SelfTestSourceFixedSlots();
                NullableTvErasureCallRealign.SelfTestSourceUses();
                ValueSlotNullableWrite.SelfTestSource();
                NullableGenericErasure.SourceSelfTest();
                EnumMemberBinding.SelfTestSource();
                AnySlotRebind.SelfTestSource();
                RoundtripMetadata.SourceSuspendResultSelfTest();
                InheritedMemberOwnerBinding.SourceProjectionSelfTest();
                InheritedMemberOwnerBinding.FinalSourceSelfTest();
                ConstructedMemberReturnSubstitution.SourceSelfTest();
                NullableTvErasureCallRealign.SelfTestInheritedSource();
                UncheckedGenericCastReturnErasure.SelfTestInheritedSource();
                ConstrainedTypeParameterReceiverBinding.SelfTestSourceDispatch();
                TypedExecutableFrames.SelfTest();
                ClosureSynthesis.TypedMaterializedSelfTest();
                SharedSyntheticSynthesis.SelfTest();
                DefaultArgSplice.SourcePreparationSelfTest();
                FaithfulHintRecognition.TypedSelfTest();
                KotlinPropertyAccessors.SelfTestAccessorSignatures();
                BackingFieldRename.SourceSelfTest();
                LateinitGetLowering.SourceSelfTest();
                LateinitInitializationLoweringTests.SelfTest();
                CompanionExtensionBinding.SelfTest();
                LexicalDeclarationIds.SelfTest();
                ClrEventSubscriptionBinding.SelfTest();
                ClrEventImplBinding.SelfTestSourceFacts();
                ClrEventImplBinding.SelfTestLocalEventRecipes();
                ClrEventImplBinding.SelfTestTypedImplementations();
                ClrEventImplBinding.SelfTestTypedEventSlots();
                ExistentialReceiverBinding.SourceSelfTest();
                GenericDowncastRealignment.SourceSelfTest();
                RefBodySquash.SourceSelfTest();
                StarProjectionBoundLowering.SourcePreparationSelfTest();
                ExternalGenericConstraintValidation.SourcePreparationSelfTest();
                CollectionBclSlotSynthesis.SourcePreparationSelfTest();
                CollectionBclSlotSynthesis.SourceSelfTest();
                StarProjectionCountLowering.SourceSelfTest();
                ReadOnlyCollectionViewInterfaces.SourceSelfTest();
                KotlinMapStorageSynthesis.SourceSelfTest();
                ReadOnlyCollectionStorageSynthesis.SourceSelfTest();
                ReverseEnumeratorBridgeSynthesis.SourceSelfTest();
                PhysicalInterfaceIdentity.SelfTest();
                ExactExternalDeclarationIdentity.SourceSelfTest();
                ValueRepresentationLowering.SourceTypesSelfTest();
                DeclNullableFlags.SourceSelfTest();
                ReifiedNullabilityWitnessLowering.FinalSignatureSourceSelfTest();
                ClrMemberResolution.ReferencedSourceSelfTest();
                ReferenceNullableStrip.SourceSelfTest();
                StdlibSubstituteTypeParams.SourceSelfTest();
                StarProjectionBoundLowering.SourceSelfTest();
                ExternalGenericConstraintValidation.SourceSelfTest();
                MaterializedBirPayload.SelfTest();
                InlineBirStashTests.SelfTest();
                InlineExpansion.SelfTestHygiene();
                PostInlineValueLoweringTests.SelfTest();
                LocalFunctionLowering.SourceSelfTest();
                LocalCallableOwnershipTests.SelfTest();
                ObjectSlotRename.SelfTest();
                DefaultBirCarrier.SelfTest();
                ExecutableBirCodec.SelfTest();
                MaterializedExecutable.SelfTest();
                NullableWitnessDemand.SelfTest();
                ReifiedNullabilityWitnessLowering.SourceSelfTest();
                NullableRepresentationDemand.SelfTest();
                NullableRepresentationTypes.SelfTest();
                NullableRepresentationMaterialization.SelfTest();
                EnumIntrinsicLowering.SelfTest();
                ClrEnumLowering.SelfTest();
                EnumValueLowering.SelfTest();
                EnumEntriesLowering.SelfTest();
                CompanionRepresentationLoweringTests.SelfTest();
                InnerRepresentationFrameTests.SelfTest();
                OpaqueCarrierTypeBinding.SelfTest();
                OpaqueCarrierTypeBinding.SourceSelfTest();
                GenericRepresentationPolicy.SelfTest();
                GenericRepresentationPolicy.FieldRenameSourceSelfTest();
                GenericSelfInstantiation.SourceSelfTest();
                GenericDelegateInstantiation.SourceSelfTest();
                GenericStaticOwnerBinding.SourceSelfTest();
                VolatileFieldLowering.SourceSelfTest();
                ConstFieldLowering.SourceSelfTest();
                KotlinGenericScalarSlots.SourceScalarSelfTest();
                BirTypeLowering.SelfTestSlotReturns();
                BirTypeLowering.SelfTestFunctionPointers();
                UncheckedGenericCastReturnErasure.SelfTest();
                UnsafeAccessorLowering.SuperForwarderSelfTest();
                UnsafeAccessorLowering.FamilyAccessSelfTest();
                UnsafeAccessorLowering.SourceSelfTest();
                BirTypeLowering.SelfTestMethodImplMetadata();
                SupertypeGraph.SelfTestDeclarationIdentity();
                CollectionHelperBinding.SelfTest();
                SourceCollectionInputs.SelfTest();
                IntrinsicExtensionRepresentation.SelfTest();
                ForeignStarProjectionBinding.SelfTestLateSource();
                KotlinCollectionSlotSynthesis.SelfTest();
                CollectionBclSlotSynthesis.SelfTest();
                KotlinOverrideSlotBridge.SelfTest();
                KotlinOverrideSlotBridge.SuspendSourceSelfTest();
                KotlinOverrideSlotBridge.FinalSourceSelfTest();
                KotlinOverrideSlotBridge.SourceParameterSnapshotSelfTest();
                CollectionIdentityRecord.SourceSelfTest();
                KotlinCollectionIdentitySynthesis.SourceSelfTest();
                BottomCollectionNativeViews.NullableViewSelfTest();
                FBoundStarProjectionErasure.ArraySourceFactsSelfTest();
                TypeOwnershipLowering.SelfTestSourceApplications();
                TypeOwnershipLowering.SelfTestLatePlacement();
                PublishedApiTypeVisibilityLowering.SelfTestSourceVisibility();
                ComparableBridgeSynthesis.SourceSelfTest();
                ContinuationErasure.SelfTest();
                ContinuationErasure.StrictFrontierSelfTest();
                ReferenceNullableStrip.FunctionSelfTest();
                StarProjectionBoundLowering.FunctionSelfTest();
                ClrMemberResolution.InheritedGenericResultSelfTest();
                ClrMemberResolution.FunctionSlotComparisonSelfTest();
                ClrMemberResolution.NullableSlotComparisonSelfTest();
                ClrMemberResolution.WellKnownTableSelfTest();
                OwnerConstrainedMethodLowering.SelfTest();
                ConstrainedTypeParameterReceiverBinding.AritySnapshotSelfTest();
                ConstrainedTypeParameterReceiverBinding.SelfTestSourceCloseOwners();
                FBoundStarProjectionErasure.SelfTestSourceProjectionNormalization();
                FBoundStarProjectionErasure.TransientSourceSelfTest();
                ConstrainedTypeParameterReceiverBinding.ResolvedPropertiesSelfTest();
                SourceOwnerClosureTests.Run();
                StdlibSubstituteTypeParams.SelfTest();
                FBoundStarProjectionErasure.ProjectionConstraintSelfTest();
                ComparableRepresentationLowering.SelfTest();
                ValueRepresentationLowering.SelfTest();
                ValueRepresentationLowering.SourceSlotsSelfTest();
                ValueRepresentationSourcePolicy.SelfTest();
                CallableVisibilityLowering.SelfTest();
                AliasVarianceRepresentation.SelfTest();
                ExactMutableViewDispatch.SelfTest();
                KotlinCollectionClassifierLowering.SelfTest();
                KotlinRuntimeTypeWitness.SourceSelfTest();
                NonReifiedCastErasure.SourceSelfTest();
                StarProjectionLowering.SourceSelfTest();
                GenericArrayStorageLowering.SelfTest();
                ErasedElementValues.SelfTest();
                ExistentialCaptureAlignment.SourceSelfTest();
                ErasedElementValues.CaptureSourceSelfTest();
                RoundtripMetadata.RuntimeLinkageSelfTest();
                SlotMetadataCodecTests.Run();
                MemberMetadataCodecTests.Run();
                RoundtripMetadata.TypeHeaderSelfTest();
                SuspendLiveness.SourceSelfTest();
                SuspendColdLowering.OperandPlanSourceSelfTest();
                SuspendColdLowering.DeclarationSourceSelfTest();
                SuspendColdLowering.SourceContinuationSelfTest();
                SuspendColdLowering.EngineSourceSelfTest();
                SuspendColdLowering.CallsSourceSelfTest();
                SuspendLambdaLowering.SourceSelfTest();
                SuspendResidueLowering.SourceSelfTest();
                ReferenceMetadataIndex.SelfTest();
                ReferenceMetadataIndex.PhysicalParameterFactsSelfTest();
                ClrMemberResolution.ReferenceUniverseIsolationSelfTest();
                ReferenceMetadataUniverse.SelfTest();
                MetadataDeclaredMembersTests.SelfTest();
                ExternalGenericConstraintValidation.SelfTestResolved();
                NullableTvErasureCallRealign.SelfTest();
                MapVarianceRealign.SelfTest();
                TypedModuleInventory.SelfTest();
                TypedCharSequenceIdentityTests.SelfTest();
                return 0;
            }
            var options = DriverOptions.Parse(args);
            Run(options);
            return 0;
        }
        catch (UsageException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine("usage: bir2cir <out-dir> [--compile-refs <dll;dll;...>] [--assembly-name <name>] [--target-framework-moniker <framework>] [--build-stdlib=metadata|runtime] [--reflection-restricted] [--configuration <target-configuration>] [--cir-format=json|msgpack] <file.bir.json|file.bir.json.deflate|file.bir.msgpack>...");
            return 1;
        }
        catch (PInvokeLowering.DiagnosticException ex)
        {
            Console.Error.WriteLine(ex.Format());
            return 1;
        }
        catch (BirLoweringException ex)
        {
            Console.Error.WriteLine(ex.File is { Length: > 0 } path
                ? $"{path}({ex.Line},{ex.Column}): error {ex.Code}: {ex.Message}"
                : $"bir2cir: {ex.Code}: {ex.Message}");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"bir2cir: {ex.Message}");
            return 1;
        }
    }
}

sealed class Pipeline
{
    readonly LoweringOptions _options;
    readonly HostedDefinitionOrigins origins;
    readonly LocalClassifierNames localClassifiers = new();
    bool _enumRuntimeLookup;

    public Pipeline(LoweringOptions options, HostedDefinitionOrigins origins = null)
    { _options = options; this.origins = origins; }

    internal (IReadOnlyList<BirFile> BirFiles, List<CirFile> CirFiles, int RefCount) Lower(
        IEnumerable<BirBuffer> inputs, ReferenceMetadataIndex refs)
    {
        refs.OutputAssemblyName = _options.AssemblyName;
        if (_options.StdlibMode != BuildStdlibMode.App)
            refs.LocalCanonicalDelegates = CanonicalDelegateSynthesis.Synthesize();
        // Report foreign scan failures here. Corrupt trusted metadata fails
        // admission; an unavailable dependency on a trusted declaration is
        // reported if a consumer selects that declaration.
        var diagnostics = refs.Diagnostics.ToList();
        foreach (var d in diagnostics)
            _options.Diagnostic?.Invoke(new(BirLoweringDiagnosticKind.Information, $"bir2cir: WARNING ref-scan diagnostic: {d}"));
        var module = LoadBirFiles(BirInputDecoding.Decode(inputs, _options.MaxDegreeOfParallelism, inlineOrigins: origins != null),
            _options.RefBuild, _options.SubstituteStdlibBuild,
            _options.StdlibMode == BuildStdlibMode.App, refs);
        var cirFiles = TransformFiles(module, refs);
        if (_options.ReflectionRestricted
            && (ForeignStarProjectionBinding.UsedRuntimeFallback || StarProjectionLowering.UsedRuntimeFallback))
            _options.Diagnostic?.Invoke(new(BirLoweringDiagnosticKind.Warning, "a CLR star projection uses reflection; "
                + "NativeAOT/trimming must preserve the referenced generic type and member metadata", "DOTKTSTAR001"));
        if (_options.ReflectionRestricted && _enumRuntimeLookup)
            _options.Diagnostic?.Invoke(new(BirLoweringDiagnosticKind.Warning, "a generic enum operation uses reflection; "
                + "NativeAOT/trimming must preserve the enum declaration and its generated API metadata", "DOTKTENUM001"));
        // Validate the physical graph once, at its producer.
        CheckCirSanity(cirFiles);
        return (module.Files, cirFiles, refs.Count);
    }

    LoadedBirModule LoadBirFiles(IEnumerable<(string Path, BirFileDeclaration Source)> inputs,
        bool referenceBuild, bool substituteStdlibBuild, bool appBuild, ReferenceMetadataIndex refs)
    {
        var inputsWithSources = new List<(string Path, BirFileDeclaration Source, SuspendShapeAnalysis Suspend)>();
        foreach (var (path, source) in inputs)
        {
            origins?.ReadInput(source);
            if (!referenceBuild) MemberStrip.RemoveCompilerSuppliedBodies(source);
            inputsWithSources.Add((path, source, null));
        }
        DeclarationSelectionCustody.CanonicalizeInputTypes(inputsWithSources.Select(input => input.Source));
        if (!appBuild)
        {
            var sourceRoots = inputsWithSources.Select(input => input.Source);
            CanonicalDelegateSynthesis.MaterializeCarrierTables(sourceRoots, refs);
            refs.CaptureVirtualArrayPublicationDeclarations(sourceRoots);
        }
        foreach (var input in inputsWithSources)
            InheritedMemberOwnerBinding.CloseNativeOverrideOwners(input.Source);
        DefaultEvaluatorPublishing.ApplyAll(inputsWithSources.Select(input => input.Source).ToArray(), refs);
        // Bind the live source before introducing physical carrier signatures.
        localClassifiers.Bind(inputsWithSources.Select(input => input.Source));
        SharedSyntheticSynthesis.SelectCellConstructions(inputsWithSources.Select(input => input.Source));
        for (var input = 0; input < inputsWithSources.Count; input++)
        {
            var (path, inputSource, _) = inputsWithSources[input];
            var source = DefaultBirCarrier.FreezeSourceDefaults(inputSource);
            if (!appBuild)
                foreach (var declaration in source.Types.OrEmpty())
                    RoundtripMetadata.RecordTypeDefinition(declaration, declaration.Name.Value, "stdlib-classifier");
            // Only authored classifiers enter the dependency KLIB. Capture this before
            // lowering adds internal CLR implementation types with the same accessibility.
            foreach (var type in source.Types.OrEmpty())
                if (type.Vis.OrDefault() == "internal" && !type.Generated.OrDefault()
                    && PublishedApiTypeVisibilityLowering.ResolveVisibility(type) == "internal")
                    RoundtripMetadata.PreserveTypeVisibility(type);
            var suspend = SuspendShapeAnalyzer.Analyze(source);
            inputsWithSources[input] = (path, source, suspend);
        }
        FileFacadePlacement.Apply(inputsWithSources.Select(input => input.Source).ToArray());

        IEnumerable<DotKt.Bir.Lowering.BirFileDeclaration> TakeSources()
        {
            for (var index = 0; index < inputsWithSources.Count; index++)
            {
                var input = inputsWithSources[index];
                // Transfer this root to capture instead of retaining every
                // original graph alongside its replacement and the DOM output.
                inputsWithSources[index] = (input.Path, null, input.Suspend);
                yield return input.Source;
            }
        }
        var captured = DeclarationSignatureIdentity.Capture(TakeSources());
        var bindLocalDefaultFields = LocalFieldDefinitions.BindSource(captured, out var publishExecutableField);
        origins?.BindCells(captured);
        FBoundStarProjectionErasure.CaptureCanonicalSourceFieldGetters(captured);
        for (var index = 0; index < captured.Length; index++)
        {
            captured[index] = SourceOwnerClosure.Apply(captured[index]);
            TypedAttributeBinding.PreserveDeclaredMethodMetadata(captured[index]);

        }
        if (!referenceBuild)
            refs.SetModulePrivateTypes(SuspendColdLowering.ModulePrivateTypes);
        // A file facade is an emitted type even though it has no Types row: its spelling names this module's
        // declaration, not a namesake facade of a reference.
        refs.SetLocalEmittedTypes(captured.SelectMany(root => root.Types.OrEmpty())
            .Select(type => type.Name.OrDefault())
            .Concat(captured.Select(root => root.FileClass.OrDefault()))
            .Where(name => !string.IsNullOrEmpty(name)).ToHashSet(StringComparer.Ordinal));
        refs.CaptureCompilerRuntimeDeclarations(captured);
        // Alias edges are source declarations. Once nullable representation has expanded
        // generic applications, their arguments are no longer in the source owner's frame.
        if (appBuild) CollectionIdentityRecord.RecordAliasedInterfaces(captured, refs);
        var accessNames = new UnsafeAccessorLowering.ModuleNames();
        UnsafeAccessorLowering.PrepareInlineSuper(captured, refs, accessNames, bindLocalDefaultFields);
        var declarationParameters = new ReflectedDeclarationParameters(captured, refs);
        var signatures = new SourceDeclarationSignatures();
        signatures.Overloads.Capture(captured);
        captured = ComparableRepresentationLowering.Apply(captured, referenceBuild, refs);
        // Keep the selected declaration's Kotlin spelling and signature before
        // physical shaping can rename accessors, companion cores or suspend entries.
        // Later metadata must not reconstruct them from get_/set_ or CLR names.
        captured = signatures.Capture(captured);
        var memberIndexers = MemberIndexerProjection.Capture(captured, signatures);
        CollectionHelperBinding.AllocateReceiverViews(captured);
        if (!referenceBuild)
            for (var index = 0; index < captured.Length; index++)
                captured[index] = LogicalText.ProjectGenericBounds(captured[index]);
        var valuePolicy = new ValueRepresentationSourcePolicy(captured, refs, referenceBuild);
        for (var index = 0; index < captured.Length; index++) captured[index] = valuePolicy.EraseBounds(captured[index]);
        captured = CallableVisibilityLowering.ApplyAll(captured, refs);
        var clrScalarFacades = new ClrGenericScalarFacades(captured, signatures);
        FunctionValueRepresentation.MaterializeNominalFunctions(captured, refs);
        captured = FunctionValueRepresentation.PreserveSourceFacts(captured,
            refs.CompilerRuntimeDeclaration(FunctionValueRepresentation.RootMarker));
        captured = ClrEventImplBinding.PreserveSourceFacts(captured);
        captured = ContinuationErasure.PreserveSourceSupertypes(captured, refs);
        var captureCalls = CapturedGenericInvocation.SourceFactCollector(captured, refs, signatures);
        captured = captured.Select(file => (BirFileDeclaration)captureCalls(file, file)).ToArray();
        var sourceIndex = new SourceModuleIndex(captured, refs.Vocabulary.Aliases, captureDeclarations: !appBuild);
        // The selected ID establishes where to read the declaration. Runtime
        // metadata emission also works on modules referencing the stdlib.
        SourceModuleIndex.Declaration? SelectedStdlibDeclaration(string id) => sourceIndex.DeclarationIds.Contains(id)
            ? sourceIndex.SelectedDeclaration(id)
            : refs.SelectedStdlibDeclaration(id);
        ValueTypeOracle sourceIsValue = type => refs.IsValueType(type, sourceIndex.ValueTypes);
        if (!referenceBuild)
            ComparableRepresentationLowering.MaterializeKotlinSlots(captured, refs);
        for (var index = 0; index < captured.Length; index++)
            captured[index] = NullableGenericErasure.EraseValueBounds(captured[index], sourceIsValue);
        // New physical-only forwarders are not source declarations. Keep the
        // original declaration membership while extending the owning prefix.
        InheritedClassInterfaceBridge.MaterializeEarlyDeclarations(captured, refs);
        // Resolve alias constructor expressions while source bodies are still
        // owning values. Signatures and declaration membership were captured
        // above; these rewrites change uses/bodies, not that source inventory.
        var aliasConstructorDelegations = AliasConstructorDelegationExpansion.Collect(
            captured, refs, sourceIsValue, carryForReference: referenceBuild);
        if (!referenceBuild)
            foreach (var source in captured) aliasConstructorDelegations.Apply(source);
        // Snapshot source helper signatures and collection-selection facts
        // before producers rewrite expressions or lower declaration shapes.
        var collectionInputs = new SourceCollectionInputs(captured, refs);
        for (var index = 0; index < captured.Length; index++)
        {
            captured[index] = (DotKt.Bir.Lowering.BirFileDeclaration)DataClassArrayMemberLowering.Apply(
                captured[index], collectionInputs.Helpers.Create);
            captured[index] = (DotKt.Bir.Lowering.BirFileDeclaration)EnumEntriesLowering.Apply(
                captured[index], SelectedStdlibDeclaration, collectionInputs.Helpers.Create, refs);
            captured[index] = ReflectedKotlinType.Apply(captured[index], collectionInputs.Helpers, refs);
            captured[index] = (DotKt.Bir.Lowering.BirFileDeclaration)ObjectSlotRename.Apply(captured[index]);
            // Representation-independent failure intrinsics must also be resolved in
            // the body frozen for local splicing and DLL consumers.
            captured[index] = (BirFileDeclaration)SourceGraphRewrite.Rewrite(captured[index], (node, scope) =>
                PrimitiveOperatorLowering.RewriteNode(node, scope, SelectsStdlibDeclaration, refs));
            captured[index] = (DotKt.Bir.Lowering.BirFileDeclaration)FaithfulHintRecognition.Apply(captured[index], collectionInputs.Helpers.Create, refs,
                selectsConsolePrint: collectionInputs.Helpers.SelectsKotlinConsolePrint, selectsStdlib: SelectsStdlibDeclaration);
        }
        CollectionHelperBinding.Apply(captured, refs, sourceIndex.CollisionAliases, collectionInputs, sourceIndex.DeclarationIds,
            SelectedStdlibDeclaration);
        var localDefaults = new DefaultArgSplice.LocalDefaults(captured);
        var nullableWitnessDemand = NullableWitnessDemand.Collect(captured, refs, declarationParameters, localDefaults);
        foreach (var source in captured) ReflectedKotlinType.CaptureCalls(source, nullableWitnessDemand.Reflected, collectionInputs.Helpers, declarationParameters);
        RoundtripMetadata.FreezeSuspendResults(captured);
        var genericRepresentations = GenericRepresentationPolicy.CreateSource(captured, sourceIndex.CollisionAliases, refs,
            bound => valuePolicy.ErasesRuntimeBound(bound) || LogicalText.IsLogical(bound));
        bool PublishedKotlinDeclaration(BirOverride edge, int arity) =>
            edge.Kind.OrDefault() is "method" or "getter" or "setter" && edge.DeclarationId.OrDefault() is { } id
            && edge.Owner.OrDefault() is TypeNode.Fqn owner && !genericRepresentations.UsesNativeOwnerSlots(owner)
            && (sourceIndex.DeclarationIds.Contains(id) || refs.HasSourceInstanceDeclaration(owner, id,
                refs.NullableMethodFrame(id)?.PhysicalArity ?? arity));
        InheritedMemberOwnerBinding.ProjectOwners(captured, refs, PublishedKotlinDeclaration);
        var scalarSlots = KotlinGenericScalarSlots.ApplyAll(captured, genericRepresentations, refs);
        KotlinCollectionSlotSynthesis.EraseGenericQueryParameters(captured, refs, sourceIndex.CollisionAliases);
        var valueSources = ValueRepresentationLowering.CaptureSource(captured, sourceIndex.DeclarationIds);
        // Preparation stages the actual default occurrences while their source
        // frames still exist. Representation rewrites those owning occurrences
        // in place; restoration keeps the transformed payload, not an old copy.
        var restoreDefaultFrames = DefaultArgSplice.PrepareInlineDefaults(captured, refs,
            (file, node) => {
                node = captureCalls(file, node);
                CollectionHelperBinding.BindMaterializedReceiverViews(node, refs);
                return referenceBuild ? node : aliasConstructorDelegations.ApplyMaterialized(node);
            }, node => {
                localClassifiers.BindNode(node);
                bindLocalDefaultFields(node);
            }, localDefaults);
        // Storage projection needs every executable use of the selected fields
        // and accessors, including occurrences introduced by default expansion.
        var (protectKotlinConstructors, clrConstructorForwarders, initializerStorage) =
            KotlinGenericScalarSlots.ProjectOwners(captured, genericRepresentations, refs);
        // Runtime bodies consume the paired reference declaration's ABI by its
        // exact source identity, independently of their own body-only demand.
        var declaredMethodFrames = substituteStdlibBuild
            ? sourceIndex.DeclarationIds.Select(id => (Id: id, Frame: refs.NullableMethodFrame(id)))
                .Where(pair => pair.Frame != null)
                .ToDictionary(pair => pair.Id, pair => pair.Frame, StringComparer.Ordinal)
            : null;
        var authoredSlotHierarchy = SupertypeGraph.CollectSource(captured);
        var materializedSlotEdges = new SupertypeGraph.NullableEdgeProjections(new InnerApplicationOrder(captured, refs));
        var representationMethodFrames = NullableRepresentationMaterialization.Apply(
            captured, sourceIsValue, refs, policy: genericRepresentations, declaredMethods: declaredMethodFrames,
            edgeProjections: materializedSlotEdges, witnesses: nullableWitnessDemand, initializerStorage: initializerStorage);
        protectKotlinConstructors();
        refs.CaptureLocalAliasFrames(captured);
        restoreDefaultFrames();
        var localFactories = MemberCallSubstitution.CollectLocalFactories(captured);
        var localIntrinsics = MemberCallSubstitution.CollectLocalTopLevelIntrinsics(captured);
        // Keep the physical placement order explicit. Each pass owns its
        // decisions; late consumers receive the resulting scalar associations.
        GenericStaticOwnerBinding.Materialize(captured);
        GenericStaticOwnerBinding.ApplyEventOwnersAll(captured, refs);
        var companionRepresentations = CompanionRepresentationLowering.Apply(captured, refs,
            publishRuntimeAliases: substituteStdlibBuild, classifiers: localClassifiers);
        var companionExtensionBindings = CompanionExtensionBinding.Apply(captured, refs, signatures, nullableWitnessDemand);
        LateinitInitializationLowering.ApplyAll(captured, refs);
        KotlinPropertyAccessors.AllocateDeclarationsAndProperties(captured);
        var localPropertyDeclarations = MemberCallSubstitution.CollectLocalPropertyAccessors(captured);
        genericRepresentations.PrepareSourceLocations(captured);
        var ownership = TypeOwnershipLowering.PrepareOwnershipFacts(captured);
        var charSequenceSlotEdges = new SupertypeGraph.NullableEdgeProjections();
        TypedCharSequenceIdentity.ApplyAll(captured, refs, charSequenceSlotEdges);
        var declarationSlotEdges = materializedSlotEdges.Then(charSequenceSlotEdges);
        var inventory = new TypedModuleInventory(captured);
        // Current local declarations, including file facades, shadow referenced
        // CLR types before the first selected-slot resolver consumes this index.
        refs.SetLocalEmittedTypes(inventory.EmittedTypeFqns);
        // Nested invariant override slots adopt the selected declaration shape before
        // snapshots; top-level object seams remain for the later bridge owner.
        KotlinOverrideSlotBridge.PropagateErasedSlots(captured, sourceIsValue, refs, referenceBuild,
            genericRepresentations, valuePolicy.HasClassifier, authoredSlotHierarchy, declarationSlotEdges);
        var nullableDeclarations = NullableTvErasureCallRealign.CollectDeclaredMemberRets(captured, refs);
        var uncheckedDeclarations = UncheckedGenericCastReturnErasure.CaptureSource(captured);
        var richEnums = EnumIntrinsicLowering.CollectRichEnums(captured);
        // Snapshot producer-owned instance slots before lowering cross-file enum access.
        var richEnumFields = EnumValueLowering.CollectRichInstanceFields(captured);
        var basicEnums = EnumMemberBinding.CollectBasicEnums(captured);
        // Select exact CLR integral widths and ordered physical constants once,
        // retaining separate explicit-remapping and all-enum parsing inventories.
        var explicitEnums = ClrEnumLowering.Apply(captured, out var parseEnums);
        // Local expansion selects from immutable, unexpanded definitions.
        foreach (var source in captured) LocalCallableOwnership.AnchorShared(source);
        InlineBirStash.Reset();
        InlineBirStash.Current.Index(captured, origins?.TracksInlineBodies == true);
        var appLocalStaticMethodIds = InlineSplice.CollectAppLocalMethodIds(captured);
        // Expand original files in order against the complete frozen stash;
        // each file drains generated helpers before later owning passes.
        var inlineOwners = DeclarationSelectionCustody.LocalOwners.OfModule(captured);
        for (int fileIndex = 0; fileIndex < captured.Length; fileIndex++)
        {
            var source = captured[fileIndex];
            // Disjoint file-local sequences keep physical spellings stable when
            // an earlier file expands more calls; they do not prove correspondence.
            long firstSpliceIdentity = 1L + fileIndex;
            long spliceOrdinal = 0;
            long NextSpliceIdentity() => firstSpliceIdentity + spliceOrdinal++ * captured.Length;
            if (appBuild) CompanionRepresentationLowering.BindSpliceUses(source, refs);
            InlineSplice.Apply(source, refs, appLocalStaticMethodIds,
                companionExtensionBindings, requireCompleteDefaults: appBuild, inlineOwners, NextSpliceIdentity, origins);
            if (!referenceBuild) aliasConstructorDelegations.ApplySpliced(source);
        }
        // Publish what this module consumed. A nested expansion must not
        // carry a dependency's implementation-only frame into a later build.
        InlineBirStash.Current.Publish(captured, refs);
        var isValueFqn = sourceIsValue;
        var scalarProjection = new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValueFqn);
        // Expansion is complete module-wide. Consume lexical declarations and
        // companion uses before realizing their final ordered evaluation plans.
        foreach (var source in captured)
        {
            TypedAttributeBinding.ProjectImportedNamedTypeOperands(source, refs);
            ValueJoinNullWidening.Apply(source, isValueFqn);
            TypeOwnershipLowering.PrepareSplicedOwnershipFacts(source, ownership);
            LocalFunctionLowering.Apply(source, refs, genericRepresentations, scalarSlots.ProjectMethod);
            CompanionRepresentationLowering.BindUses(source, companionRepresentations, refs, bindExternal: appBuild);
            ClrFlagsOperationLowering.Apply(source, refs);
            CallableReferenceLowering.MaterializeViews(source, refs, localIntrinsics);
            TypedCallEvalLowering.Apply(source, isValueFqn);
            NothingValueTermination.Apply(source);
        }
        ownership.ReleaseSourceDeclarations();
        var valueRepresentations = ValueRepresentationLowering.CreateSource(captured, refs, referenceBuild,
            valuePolicy, valueSources, genericRepresentations, collectionInputs.Helpers);
        var retiredDeclarations = new HashSet<BirFunctionDeclaration>(ReferenceEqualityComparer.Instance);
        var aliasTransitions = new AliasDeclarationTransitions();
        var sourceUseViews = new NullableTvErasureCallRealign.DeclIndex[captured.Length];
        void RetireDeclaration(BirFunctionDeclaration method)
        {
            valueRepresentations.RetireSourceDeclaration(method);
            retiredDeclarations.Add(method);
        }
        // Value operations and nullable-sensitive generated frames consume the
        // actual post-inline graph before closure ingredients become TypeDefs.
        foreach (var source in captured)
        {
            if (!referenceBuild) KClassMemberBinding.Apply(source, SelectsStdlibDeclaration, refs, localClassifiers);
            valueRepresentations.BindOperations(source);
        }
        TypeNode RuntimeKType() => BirTypeLowering.LowerPhysicalType(refs.CompilerRuntimeDeclaration("kotlin.reflect.KType"),
            scalarProjection, typeArg: true);
        ReifiedNullabilityWitnessLowering.Apply(captured, nullableWitnessDemand, refs, valueRepresentations, RetireDeclaration,
            RuntimeKType, collectionInputs.Helpers, declarationParameters);
        // Ingredients become actual declarations in this same owning graph.
        // Preserve the source vectors and append synthesized types only after
        // every file's witness preparation has completed.
        var sharedCells = new List<SharedSyntheticSynthesis.CellStorage>();
        foreach (var source in captured)
        {
            foreach (var type in ClosureSynthesis.Apply(source, refs, scalarSlots.ProjectMethod, origins))
            {
                inventory.EmittedTypeFqns.Add(type.Name.Value);
                SupertypeGraph.AdmitSyntheticSlotOwner(type, authoredSlotHierarchy, declarationSlotEdges);
            }
            SharedSyntheticSynthesis.Apply(source, refs, sharedCells,
                genericRepresentations.RegisterNativeStorageMaterialization, origins);
        }
        inventory.EmittedTypeFqns.UnionWith(sharedCells.Select(cell => cell.Owner));
        SharedSyntheticSynthesis.MaterializeCharSequence(captured, publishSharedDefinitions: !appBuild, references: refs);
        // Published inline bodies retain the selected protocol. Bind its
        // cursor only once the executing type/method owns its actual frame,
        // including captured generic slots moved into a SAM or closure owner.
        inventory.EmittedTypeFqns.UnionWith(ProjectedNativeIterator.ApplyAll(captured, refs, collectionInputs.Helpers));
        refs.SetLocalEmittedTypes(inventory.EmittedTypeFqns);
        // Classify source loops, realize range access, then consume membership
        // endpoints before materializing range values. Keep that semantic order
        // within the same owning graph; no intermediate DOM handoff is needed.
        // The selected stdlib declaration decides a role. Reference metadata names a generic owner by its
        // CLR metadata name while the stdlib's own source index uses the Kotlin name; both denote one TypeDef.
        bool SelectsStdlibDeclaration(string id, string owner, string name, int parameters, bool isStatic) =>
            SelectedStdlibDeclaration(id) is { } selected
            && ReferenceMetadataIndex.BareOwnerFqn(selected.Owner) == owner && selected.Name == name
            && selected.ParameterCount == parameters && selected.Static == isStatic;
        bool SelectsStdlibType(TypeNode.Fqn owner) => appBuild ? refs.TrySelectStdlibType(owner) != null
            : owner.DeclarationAssembly == null && owner.ProducerRelative != true;
        var localProgression = new Lazy<LocalRangeAccessors>(() => RangeForLowering.SelectLocalAccessors(captured));
        var rangeConstructors = RangeConstructionLowering.SelectConstructors(captured, refs, local: !appBuild);
        foreach (var source in captured)
        {
            ForInLowering.Apply(source, !appBuild, SelectsStdlibDeclaration, refs.TrySelectStdlibType);
            RangeForLowering.Apply(source, role => refs.CompilerRuntimeInstanceSlot(ForInLowering.IntProgressionFqn, role, 0, getter: true),
                appBuild ? null : () => localProgression.Value);
            RangeMembershipLowering.Apply(source, SelectsStdlibDeclaration, SelectsStdlibType);
            RangeConstructionLowering.Apply(source, rangeConstructors, SelectsStdlibDeclaration);
        }
        var enumRuntimeLookup = false;
        foreach (var source in captured)
        {
            // Range realization can produce further primitive operations.
            PrimitiveOperatorLowering.Apply(source, SelectsStdlibDeclaration, refs);
            // Resolve enum values before array element derivation. EnumEntries
            // already denotes a cached list and must not become an array value.
            EnumIntrinsicLowering.Apply(source, richEnums, SelectedStdlibDeclaration, refs,
                representationMethodFrames);
            enumRuntimeLookup |= EnumValueLowering.Apply(source, refs, richEnumFields, basicEnums, explicitEnums, parseEnums,
                SelectsStdlibDeclaration);
        }
        var enums = new EnumPreparation(richEnums.Keys.ToHashSet(StringComparer.Ordinal), basicEnums, enumRuntimeLookup);
        // Enum values now state their array type. Derive array elements and
        // realize constructors before any type erasure or suspend spill owner.
        foreach (var source in captured) ArrayConstructionLowering.Apply(source, refs);
        var numericText = new NumericTextOperands(collectionInputs.Helpers);
        foreach (var source in captured)
        {
            FaithfulHintRecognition.Apply(source, collectionInputs.Helpers.Create, refs, numericText,
                collectionInputs.Helpers.SelectsKotlinConsolePrint, SelectsStdlibDeclaration);
            CharCodeInvokeLowering.Apply(source, SelectedStdlibDeclaration);
        }
        if (!referenceBuild)
            foreach (var source in captured) NetInteropBinding.Apply(source, refs);
        // Property-reference adaptation appends declarations. Capture the
        // consumers' original module clock before any file creates an adapter.
        // Function-typed field stores may target a sibling file's declaration.
        var propertyFunctionFields = PropertyReferenceFunctionLowering.CollectFieldSlots(captured);
        if (appBuild) FunctionValueRepresentation.MaterializeWideFunctions(captured, refs);
        var localPropertyInvokeSlots = PropertyReferenceFunctionLowering.CollectLocalInvokeSlots(captured, refs);
        var localStatics = LocalStaticOwnerBinding.Collect(captured);
        var localReferenceTypes = AnySlotRebind.CollectLocalTypes(captured);
        var genericDowncastHierarchy = GenericDowncastRealignment.Collect(captured);
        var sourceHierarchy = SupertypeGraph.CollectSource(captured);
        var nullableHierarchyProjections = new SupertypeGraph.NullableEdgeProjections();
        var syntheticTypes = captured.Select(source =>
            NullableTvErasureCallRealign.CaptureNewSyntheticTypes(source, nullableDeclarations)).ToArray();
        for (var sourceIndexInModule = 0; sourceIndexInModule < captured.Length; sourceIndexInModule++)
        {
            var source = captured[sourceIndexInModule];
            PropertyReferenceFunctionLowering.Apply(source, propertyFunctionFields, refs, localPropertyInvokeSlots);
            LocalStaticOwnerBinding.Apply(source, localStatics);
            // Resolve physical value slots before erasure, retaining the
            // original native-slot/iterable/array/nullable-test dependency order.
            if (!referenceBuild)
            {
                ValueSlotNullableWrite.Apply(source, refs, isValueFqn);
                ValueElementIterableCoercion.Apply(source, isValueFqn, sourceHierarchy, refs);
            }
            ArrayNullableElemCanonicalization.Apply(source, isValueFqn);
            NullableIsInstMatch.Apply(source);
            if (!referenceBuild)
            {
                // Resolve inherited enum/Object dispatch before alias substitution,
                // then consume the remaining semantic equality and super intent.
                EnumMemberBinding.Apply(source, basicEnums, SelectsStdlibDeclaration);
                AnySlotRebind.Apply(source, localReferenceTypes, refs);
                KotlinEqualityLowering.Apply(source);
            }
            // Preserve the logical suspend result before erasure.
            RoundtripMetadata.FreezeSuspendResults(new[] { source });
            BottomCollectionNativeViews.CaptureNullableTargets(refs, source, isValueFqn);
            NullableGenericErasure.Apply(source, isValueFqn, nullableHierarchyProjections);
            captured[sourceIndexInModule] = (BirFileDeclaration)FunctionValueRepresentation.Apply(source, refs.IsByRefLikeFqn,
                referenceBuild ? null : refs);
            if (!referenceBuild)
                ErasedElementValues.ApplyScalarCalls(captured[sourceIndexInModule], refs,
                    genericRepresentations, call => scalarSlots.Result(call, refs));
        }
        var files = new List<BirFile>();
        var localEventDeclarations = new ClrEventImplBinding.LocalEvents();
        for (var index = 0; index < inputsWithSources.Count; index++)
        {
            var source = captured[index];
            // Admit each pristine synthetic declaration snapshot at its original
            // per-file clock. Later files must not become visible to this file's
            // initial nullable-use flow merely because preparation is module-wide.
            NullableTvErasureCallRealign.ApplyNewSyntheticTypes(syntheticTypes[index], nullableDeclarations);
            var sourceUses = nullableDeclarations.BindSourceVisibility();
            sourceUseViews[index] = sourceUses;
            NullableTvErasureCallRealign.ApplySourceUses(source, sourceUses, isValueFqn, refs);
        }
        // Collect demands across files before mutating any target. Reflow the
        // declaring file with the same source visibility it owned above.
        var aligned = uncheckedDeclarations.AlignDelegateTargets(captured, isValueFqn, refs);
        for (var index = 0; index < captured.Length; index++)
        {
            var source = captured[index];
            if (aligned.Contains(index))
                NullableTvErasureCallRealign.ApplyAfterDelegateSlotAlignment(source, sourceUseViews[index], isValueFqn, refs);
            // Keep unchecked generic results object-typed until a real typed
            // consumer; the captured body-Tv facts retain their exact identity.
            UncheckedGenericCastReturnErasure.Apply(source, uncheckedDeclarations);
            // Restore invariant collection call arguments from the original
            // selected declaration and this file's current owning body/frame.
            if (!referenceBuild) MapVarianceRealign.Apply(source, inventory.CalleeTypeParameters, refs);
            // Event delegate selection owns the pre-strip accessor recipe.
            // Capture it before retiring bound stubs; later event binding uses
            // this same authority even when that accessor no longer emits.
            localEventDeclarations.CaptureSource(source);
            if (!referenceBuild) MemberStrip.Apply(source, refs, localIntrinsics, RetireDeclaration);
            // Inherited interface implementations supply an existing slot, not
            // a second abstract declaration. Preserve their selected source row
            // before retiring the exact fake override occurrence.
            InheritedDefaultFakeOverrideElision.Apply(source, RetireDeclaration, PublishedKotlinDeclaration);
        }
        // Reference bodies also pass through suspend lowering before stripping.
        InheritedMemberOwnerBinding.BindAbstractObligations(captured);
        // Finish every source-use pass before representation/name allocation
        // mutates declarations shared by the module's prepared authorities.
        // Preserve the original per-file alias -> selected ID -> override order.
        var projectionWrites = new SourceGraphRewrite.LocalWrites(captured);
        for (var index = 0; index < captured.Length; index++)
        {
            var source = captured[index];
            // Alias implementations become static rule-3 helpers before call
            // substitution; reference builds retain the pure Kotlin surface.
            if (!referenceBuild)
                AliasHelperHoist.Apply(source, refs, genericRepresentations, aliasTransitions, RetireDeclaration);
            // Prepare the selected declaration before CLR override allocation;
            // keep its identity for exact external operand binding later.
            DeclarationIdentityBinding.BindReferenced(source, refs, sourceIndex.DeclarationIds, deferUnknown: true);
            if (!referenceBuild) DeclarationRename.Apply(source, refs, implementsReferenceSurface: substituteStdlibBuild);
            // Preserve Kotlin classifier identity while selecting physical
            // membership and star-collection faces before call substitution.
            if (!referenceBuild)
            {
                KotlinRuntimeTypeWitness.LowerOperations(source, refs, isValueFqn);
                KotlinCollectionClassifierLowering.Apply(source, refs,
                    externalRuntime: !refs.OwnsStdlibRuntimeDeclaration(KotlinCollectionClassifierLowering.RuntimeOwner));
            }
            if (appBuild) StarProjectionLowering.Apply(source, refs, projectionWrites, SelectedStdlibDeclaration);
            // Event reads become ordinary handle constructions and callbacks.
            // Normalize only their newly authored, non-overlapping executable
            // roots; the owning file's original source-use flow stays untouched.
            ClrEventSubscriptionBinding.Apply(source, refs, out var materializedEventHandles);
            foreach (var materialized in materializedEventHandles)
                materialized.Slot.Replace(FunctionValueRepresentation.Apply(materialized.Slot.Value, refs.IsByRefLikeFqn,
                    referenceBuild ? null : refs));
            var sourceUses = sourceUseViews[index];
            NullableTvErasureCallRealign.ApplyMaterialized(materializedEventHandles, sourceUses, isValueFqn, refs);
            var eventClosures = ClosureSynthesis.ApplyMaterialized(source, materializedEventHandles, refs, scalarSlots.ProjectMethod, origins);
            aliasTransitions.AdmitMaterializedTypes(source, eventClosures.AppendedTypes);
            if (DelegateTargetSlotAlignment.ApplyMaterialized(eventClosures, isValueFqn, refs))
                foreach (var owner in eventClosures.AppendedTypes)
                    NullableTvErasureCallRealign.ApplyAfterDelegateSlotAlignment(owner, sourceUses, isValueFqn, refs);
            // SharedSyntheticSynthesis already consumed the original classes.
            // These late callback classes must release the same transient facts.
            foreach (var owner in eventClosures.AppendedTypes) SharedSyntheticSynthesis.DropSyntheticTypeArgs(owner);
            // Resolve physical event delegates from the pre-strip source recipe.
            // Raise/subscription sites still bind at their later physical-owner clock.
            if (!referenceBuild) ClrEventImplBinding.BindImplementations(source, refs, localEventDeclarations);
            if (!referenceBuild) CompanionRepresentationLowering.AssertNoCompanionValues(source);
            // The selected declaration owns the CLR binding; don't reselect through the facade.
            if (!referenceBuild)
                MemberCallSubstitution.Apply(source, refs, isValueFqn,
                    localPropertyDeclarations, genericRepresentations, localFactories, sourceIndex.DeclarationIds, localIntrinsics,
                    SelectedStdlibDeclaration, projectionWrites, sourceHierarchy);
        }

        localEventDeclarations.ReleaseSourceRecipes();
        var textSlotEdges = new SupertypeGraph.NullableEdgeProjections();
        // Complete every file's member substitution before these consumers
        // inspect sibling declarations. Keep each file's original nullable
        // visibility view, rather than recapturing the canonical module index.
        for (var index = 0; index < captured.Length; index++)
        {
            var source = captured[index];
            // Hidden witness arguments must not participate in the preceding
            // Kotlin-visible enum/array/collection recognition.
            ReifiedNullabilityWitnessLowering.MaterializeCallWitnesses(source, refs);
            if (!referenceBuild)
            {
                // The selected referenced top-level declaration now has its
                // actual owner. Reuse the same return/argument flow authority.
                UncheckedGenericCastReturnErasure.ApplyReferenced(source, refs);
                NullableTvErasureCallRealign.ApplyAfterReferencedOwnerBinding(
                    source, sourceUseViews[index], isValueFqn, refs);
            }
            // The private stdlib describes the Kotlin declarations before
            // substitution. Its links select the actual runtime value slots.
            if (!referenceBuild) LogicalText.Lower(source, refs, textSlotEdges);
            sourceUseViews[index] = null;
        }
        if (!referenceBuild) refs.SetLocalEmittedTypes(inventory.EmittedTypeFqns);

        // This complete owning module still carries Kotlin classifier spelling
        // and independent generic frames. Capture source facts before physical
        // inner applications or erased element consumers rewrite those uses.
        if (!referenceBuild) ClrEventImplBinding.BindLocalSubscriptionsAll(captured);
        if (appBuild)
            foreach (var source in captured) CollectionIdentityRecord.RecordTypeEdges(source);
        for (var index = 0; index < captured.Length; index++)
            BirTypeLowering.ValidatePointerVocabulary(captured[index], OutputNameFor(inputsWithSources[index].Path));
        FBoundStarProjectionErasure.RecordArrayTypeEdges(captured);
        var pendingOverrideParameters = KotlinOverrideSlotBridge.CaptureSourceParameters(captured);
        TypeOwnershipLowering.RecordNestedSourceTypes(captured, refs);
        var innerApplicationSlotEdges = new SupertypeGraph.NullableEdgeProjections();
        TypeOwnershipLowering.ProjectInnerApplications(captured, refs, innerApplicationSlotEdges);
        // Bottom collection proofs substitute declaration-relative variables;
        // inner Kotlin applications must first acquire that same frame order.
        if (!referenceBuild) KotlinCollectionIdentitySynthesis.ApplyAll(captured, refs);
        NullableTvErasureCallRealign.ProjectDeclarationApplications(nullableDeclarations);
        // Native raise slots use the newly flattened declaring-owner frame.
        if (!referenceBuild) ClrEventImplBinding.BindRaisesAll(captured, refs);
        if (!referenceBuild) ErasedElementValues.ApplyAll(captured, refs, genericRepresentations);
        CapturedGenericInvocation.CaptureParameterWitnesses(captured);
        // Late physical locations are distinct from original source eligibility.
        // Close bound-owned receivers and normalize repeated variance before
        // FBound snapshots declarations and exact native proof requirements.
        genericRepresentations.RefreshPhysicalNativeLocations(captured);
        ConstrainedTypeParameterReceiverBinding.CloseOpenOwners(captured, refs);
        var normalizedSlotEdges = new SupertypeGraph.NullableEdgeProjections();
        FBoundStarProjectionErasure.NormalizeRedundantProjections(captured, refs, normalizedSlotEdges);
        var currentDeclarations = FBoundStarProjectionErasure.PrepareCurrentDeclarations(captured, genericRepresentations,
            out var currentDeclarationPreparation);
        var nativeProofs = FBoundStarProjectionErasure.PrepareNativeProofs(currentDeclarations, refs, genericRepresentations);
        var carrierSurface = FBoundStarProjectionErasure.PrepareCarrierSurface(
            currentDeclarationPreparation, nativeProofs, refs, genericRepresentations,
            (owner, appended) => pendingOverrideParameters.AdmitMaterializedMethods(owner, appended, currentDeclarations));
        // The plan fixes every carrier this module synthesizes. From here on their spellings name this module's
        // carriers, never a reference's carrier for a namesake declaration.
        inventory.EmittedTypeFqns.UnionWith(carrierSurface.Demand.Owners.Values.Where(owner => owner.Needed)
            .Select(owner => owner.ErasedName));
        refs.SetLocalEmittedTypes(inventory.EmittedTypeFqns);

        // Surface preparation snapshots the original method parameter types.
        // Align every body's captured-inner values before projecting any source
        // parameter ABI, preserving the module-wide dependency order.
        foreach (var source in captured)
            FBoundStarProjectionErasure.AlignCapturedInnerBaseValuesSource(source, carrierSurface.Demand, refs);
        var carrierProjection = FBoundStarProjectionErasure.CarrierProjectionContext.ForSource(
            carrierSurface.Demand, refs, aliasTransitions);
        FBoundStarProjectionErasure.ProjectParameterDeclarations(captured, carrierProjection, scalarSlots.Parameters);

        var carrierRealization = new FBoundStarProjectionErasure.CarrierRealizationContext(
            carrierSurface, carrierProjection, refs,
            (owner, appended) => pendingOverrideParameters.AdmitMaterializedMethods(owner, appended, currentDeclarations),
            (file, type) => AdmitMaterializedTypes(file, new[] { type })) { Overloads = signatures.Overloads };
        void AdmitMaterializedTypes(BirFileDeclaration file, IReadOnlyList<IBirTypeDeclaration> appended)
        {
            // Carrier realization can allocate additional interfaces after
            // planning. Publish their local ownership before projecting any
            // MethodImpl, and retain it across later inventory snapshots.
            foreach (var type in appended)
                if (inventory.EmittedTypeFqns.Add(type.Name.Value))
                    refs.RegisterLocalEmittedType(type.Name.Value);
            aliasTransitions.AdmitMaterializedTypes(file, appended);
            genericRepresentations.AdmitMaterializedNativeTypes(file, appended);
        }
        FBoundStarProjectionErasure.RealizeCarriersSource(captured, carrierRealization, sharedCells,
            (type, actual) => valueRepresentations.ComponentPredicate(type, actual), AdmitMaterializedTypes);

        if (!referenceBuild)
            foreach (var source in captured)
                MemberCallSubstitution.BindSpreadOperands(source, new CollectionHelperBinding.CollectionSourceContext(), isValueFqn, refs);
        var localExistentialOwners = carrierRealization.Owners.Values.Where(owner => owner.Needed)
            .ToDictionary(owner => owner.Name, owner => owner.ErasedName, StringComparer.Ordinal);
        refs.SetLocalCarrierBindings(localExistentialOwners);
        ExistentialCaptureAlignment.ApplyAll(captured, localExistentialOwners, refs, isValueFqn, genericRepresentations,
            (owner, field, position, constructorSlot, storage) => NullableTvErasureCallRealign.RebindGeneratedCapture(
                nullableDeclarations, owner, field, position, constructorSlot, storage));
        void BindBridgeMethods(IBirTypeDeclaration _, IReadOnlyList<BirFunctionDeclaration> appended)
        {
            foreach (var method in appended)
            {
                currentDeclarations.GetSource(method);
                foreach (var implementation in method.ClrInterfaceImpls.OrEmpty()) currentDeclarations.GetSource(implementation);
            }
        }
        void AdmitBridgeMethods(IBirTypeDeclaration owner, IReadOnlyList<BirFunctionDeclaration> appended)
        {
            BindBridgeMethods(owner, appended);
            pendingOverrideParameters.AdmitMaterializedMethods(owner, appended, currentDeclarations);
        }
        SupertypeGraph.NullableEdgeProjections LocalSlotEdges() =>
            declarationSlotEdges.Then(nullableHierarchyProjections).Then(textSlotEdges).Then(innerApplicationSlotEdges)
                .Then(normalizedSlotEdges).Then(carrierRealization.SupertypeProjections);
        var bridgeSlotEdges = LocalSlotEdges();
        var bridgeSlotHierarchy = SupertypeGraph.CollectSource(captured);
        Func<TypeNode, TypeNode, bool> LocalInterfaceProjection(string owner) =>
            SupertypeGraph.SelectedNullableInterfaceProjection(owner, authoredSlotHierarchy, refs, bridgeSlotEdges,
                type => type is TypeNode.Fqn application ? application with { Classifier = null } : type,
                bridgeSlotHierarchy);
        InheritedClassInterfaceBridge.ApplyAll(captured, AdmitBridgeMethods, LocalInterfaceProjection);
        var sourceCovariantSlots = CovariantInterfaceReturnBridge.ApplyAll(captured, refs, isValueFqn,
            genericRepresentations, pendingOverrideParameters.ReadSourceParameters(), out var listGetters, (file, owner, method) => {
                AdmitBridgeMethods(owner, new[] { method });
            }, metadataBuild: referenceBuild, localCarriers: localExistentialOwners, localInterfaceProjection: LocalInterfaceProjection);
        // Keep the original slot-owner clock on the owning graph. Covariant
        // slots suppress duplicate suspend bridges using the same actual handles.
        KotlinOverrideSlotBridge.PrepareSuspendValueBridges(captured, isValueFqn, refs,
            inventory.EmittedTypeFqns, referenceBuild, genericRepresentations,
            sourceCovariantSlots,
            valuePolicy.HasClassifier,
            (file, owner, method, descriptor) => {
                if (method != null) AdmitBridgeMethods(owner, new[] { method });
                if (descriptor != null) currentDeclarations.GetSource(descriptor);
            }, aliases: aliasTransitions, originalHierarchy: authoredSlotHierarchy, localViewEdges: bridgeSlotEdges);
        pendingOverrideParameters.Complete();
        if (!referenceBuild)
            KotlinCollectionSlotSynthesis.ApplyAll(captured, refs, valueRepresentations, BindBridgeMethods, aliasTransitions);
        valueRepresentations.SynthesizeSlots(captured, isValueFqn, (owner, methods, properties) => {
            currentDeclarations.RetireSourceMembers(owner, methods, properties);
            foreach (var method in methods) RetireDeclaration(method);
        }, BindBridgeMethods, aliasTransitions);
        ConstructedMemberReturnSubstitution.ApplyAll(captured);

        var generatedTypeNames = carrierSurface.Demand;
        generatedTypeNames.ReserveTypeNames(inventory.EmittedTypeFqns);
        generatedTypeNames.ReserveTypeNames(SuspendColdLowering.SuspendModuleContext.CurrentTypeNames(captured));
        if (appBuild)
            clrScalarFacades.PrepareTaskCallbacks(captured,
                new BirTypeLowering.PhysicalTypeContext(refs, isValue: isValueFqn, localTypes: inventory.EmittedTypeFqns),
                generatedTypeNames.AllocateTypeName,
                (file, adapter) => {
                    currentDeclarations.GetSource(adapter);
                    foreach (var ctor in adapter.Ctors.OrEmpty()) currentDeclarations.GetSource(ctor);
                    BindBridgeMethods(adapter, adapter.Methods.Value);
                    AdmitMaterializedTypes(file, new[] { adapter });
                }, referenceBuild);
        var suspendTransitions = new SuspendColdLowering.SourcePipelineTransitions(captured,
            currentDeclarations, nativeProofs, genericRepresentations, aliasTransitions,
            RetireDeclaration, retiredDeclarations);
        var suspendModule = new SuspendColdLowering.SuspendModuleContext(captured, refs,
            inventory.EmittedTypeFqns, appBuild, localExistentialOwners, isValueFqn, signatures,
            scalarSlots.Parameters, carrierRealization.Declarations.PhysicalDeclarationSources,
            suspendTransitions, SelectedStdlibDeclaration, _options.Diagnostic, generatedTypeNames.AllocateTypeName);
        // Named Cold also runs in reference builds: the selected id|cold
        // MethodDef must exist in the reference twin before bodies are squashed.
        // Lambda bodies need no reference-build state-machine materialization.
        SuspendColdLowering.ApplyNamedSource(suspendModule);
        clrScalarFacades.PreparedInputs.SelectCold(suspendModule);
        if (!referenceBuild) SuspendLambdaLowering.ApplyAll(suspendModule);

        // Retained stdlib suspend declarations have an explicit physical throw
        // body; app declarations must already have their cold/Task shapes.
        // Retire discarded executable forests while their actual owners are live.
        if (!referenceBuild)
            SuspendResidueLowering.ApplyAll(captured, refs, appBuild, suspendTransitions.RetireDiscardedSubtree);
        RoundtripMetadata.RequireSuspendResults(captured);

        // Compare completed suspend signatures against the existing carrier ABI.
        // This current physical view never re-captures source eligibility/demand.
        FBoundStarProjectionErasure.RewriteLateTypesSource(captured, carrierRealization, aliasTransitions);
        // Once a slot is selected on the projected parent edge, its closed CLR signature
        // is fixed. Ordinary value positions in a new bridge body still undergo projection.
        var selectedSlotOwners = new HashSet<BirMethodImpl>(ReferenceEqualityComparer.Instance);
        BirFileDeclaration nativeCursorHost = null;
        Action completeSourceInsert = null;
        var iterationSlots = KotlinOverrideSlotBridge.ApplyAll(captured, isValueFqn, refs, inventory.EmittedTypeFqns,
            referenceBuild, genericRepresentations, sourceCovariantSlots, localExistentialOwners,
            valuePolicy.HasClassifier, (file, owner, method, descriptor) => {
                if (method != null) suspendTransitions.PublishMethods(file, owner, new[] { method });
                if (descriptor != null) currentDeclarations.GetSource(descriptor);
                if (descriptor is BirMethodImpl slot) selectedSlotOwners.Add(slot);
            }, referenceBuild ? null : file => nativeCursorHost ??= file, complete => completeSourceInsert = complete,
            authoredHierarchy: sourceHierarchy, nullableEdges: nullableHierarchyProjections, aliases: aliasTransitions,
            originalHierarchy: authoredSlotHierarchy,
            localViewEdges: LocalSlotEdges());
        // Project star-bearing slots copied by final bridges through the same ABI.
        var finalCarrierTypes = FBoundStarProjectionErasure.RewriteLateTypesSource(
            captured, carrierRealization, aliasTransitions, selectedSlotOwners);

        // A bridge is a new declaration. Rehoming a lifted method below is an
        // owning-edge MOVE of the same declaration, never a birth/retirement.
        if (!referenceBuild)
        {
            var erasedComparable = ClrMemberResolution.ConfiguredCoreType(refs, "System.IComparable");
            var genericCompareTo = refs.CoreType("System.IComparable`1")?.GetMethod("CompareTo")
                ?? throw new InvalidOperationException("The target framework has no 'System.IComparable`1.CompareTo' declaration");
            bool IsKotlinComparable(TypeNode.Fqn face) =>
                ReferenceMetadataIndex.BareOwnerFqn(face.Name) == "kotlin.Comparable" && SelectsStdlibType(face);
            bool IsComparable(TypeNode.Fqn face) =>
                (face.Args?.Length ?? 0) switch {
                    0 => refs.ScopeDenotes(face, erasedComparable),
                    1 => IsKotlinComparable(face) || refs.ScopeDenotes(face, genericCompareTo.DeclaringType),
                    _ => false,
                };
            bool IsComparisonEdge(BirOverride edge) => edge.Kind.OrDefault() == "method"
                && edge.Owner.OrDefault() is TypeNode.Fqn face && IsComparable(face);
            ComparableBridgeSynthesis.ApplyAll(captured,
                type => BirTypeLowering.LowerPhysicalType(type, scalarProjection, typeArg: true),
                IsComparable, IsKotlinComparable,
                edge => IsComparisonEdge(edge)
                    && SelectsStdlibDeclaration(edge.DeclarationId.OrDefault(), "kotlin.Comparable", "compareTo", 1, false),
                () => ClrMemberResolution.CompilerCoreInterfaceSlot(refs, new TypeNode.Fqn("System.IComparable"), "CompareTo",
                    [new TypeNode.Fqn("System.Object")], new TypeNode.Fqn("System.Int32")),
                (file, owner, method) => suspendTransitions.PublishMethods(file, owner, new[] { method }), refs,
                edge => IsComparisonEdge(edge) && edge.NativeMethodKey.OrDefault() is { } key
                    && refs.MatchesNativeMethod(genericCompareTo, key));
        }
        PublishedApiTypeVisibilityLowering.ApplyAll(captured);
        TypeOwnershipLowering.ApplyAll(captured, (source, moves) => {
            suspendTransitions.MoveMethods(source, moves);
            nullableDeclarations.MoveMethods(source, moves);
        });
        var externalCanonicalTypes = (appBuild ? captured.SelectMany(file => file.Types.OrEmpty())
            .Where(type => type.Generated.OrDefault()).Select(type => type.Name.OrDefault())
            .Where(name => !string.IsNullOrEmpty(name) && ManagedReferenceCatalog.IsCanonicalRuntimeSyntheticType(name)
                && refs.SelectSharedRuntimeType(name) != null) : Enumerable.Empty<string>())
            .ToHashSet(StringComparer.Ordinal);
        OpaqueCarrierTypeBinding.ApplyAll(captured, refs, signatures, externalCanonicalTypes, sourceIndex.CollisionAliases,
            companionRepresentations.Associations, publishExecutableField, localClassifiers, appBuild);
        // Intrinsic reconstruction may have pruned a refused class completely.
        // Consume its existing synthesis verdict, never classify its fields again.
        ClosureSynthesis.AssertSurvivingCapturesLegal(captured);

        // These use-site owners consume the complete, finally placed generic
        // frame. They do not materialize or reselect declarations.
        if (!referenceBuild)
        {
            GenericSelfInstantiation.ApplyAll(captured);
            GenericDelegateInstantiation.ApplyAll(captured);
        }
        GenericStaticOwnerBinding.ApplyAll(captured, refs);
        ConstFieldLowering.ApplyAll(captured, refs, referenceBuild);

        if (!referenceBuild)
        {
            ConstrainedTypeParameterReceiverBinding.CloseOpenOwners(captured, refs);
            InheritedMemberOwnerBinding.ApplyAll(captured, refs);
            foreach (var source in captured)
            {
                NullableTvErasureCallRealign.ApplyAfterInheritedOwnerBinding(
                    source, nullableDeclarations, isValueFqn, refs);
                UncheckedGenericCastReturnErasure.ApplyAfterInheritedOwnerBinding(source, uncheckedDeclarations);
            }
            ConstrainedTypeParameterReceiverBinding.ApplyAll(captured, isValueFqn, refs, localExistentialOwners);
            var lateProjection = FBoundStarProjectionErasure.CarrierProjectionContext.ForCurrentSource(
                carrierRealization, finalCarrierTypes, aliasTransitions);
            ForeignStarProjectionBinding.ContinueWithProjection((type, shape) =>
                lateProjection.Rewrite(type, preserveArrayShape: shape), lateProjection.MaterialNativeMethodArgument);
            ForeignStarProjectionBinding.ApplyLate(captured, localExistentialOwners, refs, collectionInputs.Helpers,
                (file, appended) => suspendTransitions.PublishTypes(file, appended),
                appended => {
                    if (appended.Count == 0) return;
                    finalCarrierTypes = FBoundStarProjectionErasure.RefreshCurrentPhysicalTypesSource(captured, carrierRealization);
                    lateProjection = FBoundStarProjectionErasure.CarrierProjectionContext.ForCurrentSource(
                        carrierRealization, finalCarrierTypes, aliasTransitions);
                    FBoundStarProjectionErasure.ProjectMaterializedTypesSource(
                        appended, carrierRealization, finalCarrierTypes, lateProjection);
                }, genericRepresentations.HasLocalNativeSlots ? genericRepresentations.UsesLocalNativeSlots : null);
        }

        // Allocate the complete property surface before storage naming and
        // lexical access select their exact declaration descriptors.
        KotlinPropertyAccessors.AllocateDeclarationsAndProperties(captured);
        BackingFieldRename.ApplyAll(captured);
        if (referenceBuild) UnsafeAccessorLowering.DropFacts(captured);
        else
        {
            var holders = UnsafeAccessorLowering.ApplyAll(captured, refs, suspendTransitions, accessNames,
                carrierRealization.Declarations.PrivateAccessSlots.Values);
            if (holders.Count > 0)
            {
                inventory.EmittedTypeFqns.UnionWith(holders);
                refs.SetLocalEmittedTypes(inventory.EmittedTypeFqns);
            }
            foreach (var source in captured)
            {
                NullableTvErasureCallRealign.CollectNewSyntheticTypes(source, nullableDeclarations);
                NullableTvErasureCallRealign.CollectNewSyntheticMembers(source, nullableDeclarations);
            }
            foreach (var source in captured)
                NullableTvErasureCallRealign.ApplyAfterUnsafeAccessorSynthesis(source, nullableDeclarations, isValueFqn, refs);
        }
        foreach (var source in captured) NullableTvErasureCallRealign.ConsumeNullableErasureOwnership(source);
        finalCarrierTypes = FBoundStarProjectionErasure.RefreshCurrentPhysicalTypesSource(captured, carrierRealization);
        // UnsafeAccessor can rebuild the private storage read as a byref load.
        // Only then author its ordinary failure construction, without new types.
        LateinitGetLowering.ApplyAll(captured, refs);

        // Resolve the current local declaration descriptors before taking the
        // module-wide inventories. These are physical snapshots at this clock,
        // not a second capture of source eligibility or carrier demand.
        foreach (var source in captured) ClrMemberResolution.EnsurePlainCallDescriptors(source);
        ClrMemberResolution.ResolveLocalDelegateTargetsSource(captured, refs);
        var starProjectionBounds = StarProjectionBoundLowering.CollectTypeParamBounds(captured, refs);
        var declarationCollisionSources = new List<BirFileDeclaration>();
        var physicalPreparation = new PhysicalAbiPreparation(
            AnySlotRebind.CollectLocalTypes(captured).Keys.ToHashSet(StringComparer.Ordinal),
            externalCanonicalTypes,
            ExternalGenericConstraintValidation.Prepare(captured, refs, isValueFqn, enums.Basic),
            MemberCallSubstitution.CollectLocalPropertyAccessors(captured),
            new SourceModuleIndex(captured, refs.Vocabulary.Aliases));
        var existentialReceiverMembers = ExistentialReceiverBinding.Collect(captured,
            carrierRealization.Declarations.PhysicalDeclarationSources, sourceHierarchy,
            carrierRealization.Declarations.NativeAccessorSlots, carrierRealization.Declarations.PrivateAccessSlots);
        if (!referenceBuild) CollectionBclSlotSynthesis.RecordContracts(captured, refs);
        var annotationProjection = new BirTypeLowering.PhysicalTypeContext(refs, refBuild: referenceBuild,
            isValue: isValueFqn, localTypes: physicalPreparation.EmittedLocalTypes);
        for (var sourcePosition = 0; sourcePosition < captured.Length; sourcePosition++)
        {
            var source = captured[sourcePosition];
            // The coroutine ABI is monomorphic except for exact lexical and
            // enclosing receiver frames. Consume outer facts only after erasure.
            ContinuationErasure.Apply(source, refs);
            ContinuationErasure.ConsumeExactOuterSource(source);
            GenericDowncastRealignment.Apply(source, genericDowncastHierarchy, refs);
            ExistentialReceiverBinding.Apply(source, existentialReceiverMembers, refs);
            // Body retirement must precede projection while actual registered
            // owners remain attached. Signatures and opaque metadata survive.
            if (referenceBuild) RefBodySquash.Squash(source, refs, suspendTransitions.RetireDiscardedSubtree);

            // Bind the exact selected declaration with the current call slots,
            // including any hidden witnesses and the cold continuation.
            // Stdlib mode does not make every helper local: runtime-mode input
            // can still call a separately compiled runtime declaration.
            ClrMemberResolution.EnsurePlainCallDescriptors(source);
            ReifiedNullabilityWitnessLowering.FinalizeCallSignatures(source, refs);
            DeclarationIdentityBinding.BindReferenced(source, refs, physicalPreparation.Declarations.DeclarationIds);
            ClrMemberResolution.ResolveReferencedStaticCalls(source, refs,
                physicalPreparation.EmittedLocalTypes,
                physicalPreparation.Declarations.DeclarationIds,
                OutputNameFor(inputsWithSources[sourcePosition].Path));

            // Record source identity and NRT before stripping reference-nullable
            // wrappers. Nullable Unit retains its distinct value-returning ABI.
            valueRepresentations.RecordSourceTypes(source);
            DeclNullableFlags.Apply(source, isValueFqn,
                type => BirTypeLowering.AnnotationArguments(type, annotationProjection),
                type => annotationProjection.Alias(type) != null);
            ReferenceNullableStrip.Apply(source, isValueFqn);
            if (substituteStdlibBuild) StdlibSubstituteTypeParams.Apply(source);
            StarProjectionBoundLowering.Apply(source, starProjectionBounds, refs);
            // Reuse the pre-erasure Prepared/cache: foreign declarations retain
            // their own generic frames, unlike constructed use-site TypeSpecs.
            physicalPreparation.GenericConstraints.Apply(source);
        }

        // Finish every file's semantic signatures before physically rewriting
        // any declaration: the shared selectors retain module-wide records.
        // An alias's nullable companions belong to its logical declaration,
        // including after hoisting has replaced it with a companion host.
        var physicalTypeFrames = new SpellingOverlay<NullableRepresentationFrame>(refs.Vocabulary.NullableFrames);
        var logicalHeaders = captured.SelectMany(source => source.Types.OrEmpty()).Select(aliasTransitions.ReadSelectedLogicalHeader)
            .Concat(aliasTransitions.RetiredLogicalHeaders);
        foreach (var owner in logicalHeaders)
        {
            if (owner.Name.OrDefault() is not { } name) continue;
            if (owner.KotlinSupertypesPre.OrDefault()?.NullableFrame is { } frame)
                physicalTypeFrames[name] = frame;
            else
                physicalTypeFrames.Remove(name);
        }
        for (var sourcePosition = 0; sourcePosition < captured.Length; sourcePosition++)
        {
            var source = captured[sourcePosition];
            var outputName = OutputNameFor(inputsWithSources[sourcePosition].Path);
            try { SourceStampSanity.Check(source); }
            catch (IrSanityException ex)
            { throw new InvalidOperationException($"{outputName}: {ex.Decl}: sanity: {ex.Message}"); }
            KotlinHashStorageLowering.Complete(source, refs);
            KotlinPropertyAccessors.AllocateAll(source, physicalPreparation.PropertyAccessors, RetireProperties);

            // This private terminal projection is a runtime collision witness,
            // never another admitted source occurrence. Clone before either
            // physical rewrite; only the actual graph retains source custody.
            var collisionSource = (BirFileDeclaration)source.DeepClone();
            BirTypeLowering.Apply(collisionSource, new BirTypeLowering.PhysicalTypeContext(refs,
                aliases: physicalPreparation.Declarations.CollisionAliases,
                isValue: isValueFqn,
                localTypes: physicalPreparation.EmittedLocalTypes,
                nullableFrames: physicalTypeFrames,
                interfaceMarkers: valueRepresentations.InterfaceMarkers,
                file: outputName), SelectedStdlibDeclaration);
            FunctionSignatureIdentity.Complete(collisionSource);
            declarationCollisionSources.Add(collisionSource);
            BirTypeLowering.Apply(source, new BirTypeLowering.PhysicalTypeContext(refs,
                refBuild: referenceBuild,
                isValue: isValueFqn,
                localTypes: physicalPreparation.EmittedLocalTypes,
                nullableFrames: physicalTypeFrames,
                interfaceMarkers: valueRepresentations.InterfaceMarkers,
                file: outputName), SelectedStdlibDeclaration);
        }

        // Allocate one module-wide signature/name plan from the isolated runtime
        // witnesses. Actual bridge births and identity consumption stay on their
        // producer-reported occurrences, not on a second source inventory.
        for (var index = 0; index < captured.Length; index++)
            NullableGenericOverloadCollision.Check(captured[index], OutputNameFor(inputsWithSources[index].Path));
        var names = new DeclarationIdentityBinding.PhysicalNamePlan(declarationCollisionSources, refs, signatures.Overloads);
        var declarationSignatures = DeclarationSignatureIdentity.Plan(declarationCollisionSources, refs, names);
        DeclarationSignatureIdentity.ApplyAll(declarationCollisionSources, declarationSignatures, (_, _) => { }, refs);
        DeclarationSignatureIdentity.ApplyAll(captured, declarationSignatures, suspendTransitions.RetireTypes, refs,
            suspendTransitions.PublishMethods, isValueFqn);
        companionExtensionBindings.CompleteWrapperSignatures(declarationCollisionSources);
        companionExtensionBindings.CompleteWrapperSignatures(captured);
        var collisionDisplacements = new Dictionary<string, string>(StringComparer.Ordinal);
        var declarationPhysicalNames = names.Complete(out var declarationSemanticCarrierIds, collisionDisplacements, clrScalarFacades);
        // A hidden Kotlin implementation can share an implicit CLI slot. Inform
        // the exact override binder without displacing its separate public PropertyDef.
        var overrideDisplacements = new Dictionary<string, string>(collisionDisplacements, StringComparer.Ordinal);
        if (appBuild)
            declarationPhysicalNames = clrScalarFacades.PlanPropertyCores(captured, declarationPhysicalNames, overrideDisplacements, refs);
        var surfaceCarriers = FBoundStarProjectionErasure.CarrierProjectionContext.ForCurrentSource(
            carrierRealization, finalCarrierTypes, aliasTransitions);
        var surfaceTypes = new BirTypeLowering.PhysicalTypeContext(refs, refBuild: referenceBuild, isValue: isValueFqn,
            localTypes: physicalPreparation.EmittedLocalTypes, nullableFrames: physicalTypeFrames,
            interfaceMarkers: valueRepresentations.InterfaceMarkers);
        var delegateDeclarations = new PhysicalDelegateDeclarations {
            Origins = origins, AllocateTypeName = generatedTypeNames.AllocateTypeName,
        };
        declarationPhysicalNames = clrScalarFacades.Plan(captured, declarationPhysicalNames, overrideDisplacements, refs, referenceBuild, genericRepresentations,
            RuntimeKType, companionExtensionBindings.StaticMethods, surfaceTypes,
            appBuild ? (source, physical) => ClrGenericScalarFacades.Nominal(source, physical, surfaceCarriers,
                finalCarrierTypes, surfaceTypes) : null, delegateDeclarations, generatedTypeNames.AllocateTypeName,
            (file, adapter) => {
                file.Types = file.Types.OrEmpty().Append<IBirTypeDeclaration>(adapter).ToArray();
                suspendTransitions.PublishTypes(file, [adapter]);
                physicalPreparation.EmittedLocalTypes.Add(adapter.Name.Value);
            });
        DeclarationSignatureIdentity.BindSelectedOverridesSource(captured, declarationSignatures, refs, isValueFqn,
            suspendTransitions.PublishMethods, descriptor => currentDeclarations.GetSource(descriptor),
            descriptor => suspendTransitions.RetireDiscardedSubtree(descriptor), overrideDisplacements, declarationPhysicalNames);
        nativeProofs.ApplyRefLikeOverrideRows();
        DeclarationIdentityBinding.ApplyLocal(captured, declarationPhysicalNames, declarationSemanticCarrierIds,
            signatures, scalarSlots.Parameters, (file, owner, method, id) => {
                suspendTransitions.ReportPhysicalIdentityConsumption(file, owner, method, id);
                origins?.ConsumeMethodIdentity(method, id);
            });
        void RetireProperties(BirGraphValue owner, IReadOnlyList<BirPropertyDeclaration> removed)
        {
            currentDeclarations.RetireSourceProperties(owner, removed);
            foreach (var property in removed) suspendTransitions.RetireDiscardedSubtree(property);
        }
        KotlinPropertyAccessors.FinalizePhysicalProperties(captured, collisionDisplacements, refs, RetireProperties,
            appBuild ? clrScalarFacades : null);
        finalCarrierTypes = FBoundStarProjectionErasure.RefreshCurrentPhysicalTypesSource(captured, carrierRealization);

        // These selections consume the complete physical declarations, after
        // collision allocation, without creating another source inventory.
        listGetters.CompletePhysical();
        completeSourceInsert?.Invoke();
        // CLR entry points own their attribute applications, including local
        // constructor selections. Publish them before those IDs are consumed.
        clrScalarFacades.PublishVirtualBodies(captured, referenceBuild, physicalPreparation.EmittedLocalTypes, refs,
            delegateDeclarations);
        clrScalarFacades.Publish(suspendTransitions.PublishMethods, memberIndexers.SelectPublicMethod);
        KotlinGenericScalarSlots.PublishConstructorForwarders(captured, declarationCollisionSources, clrConstructorForwarders,
            refs, referenceBuild);
        ClrMemberResolution.ResolveLocalConstructors(physicalPreparation.EmittedLocalTypes, refs, captured, referenceBuild);
        ClrMemberResolution.ResolveInheritedExternalCalls(physicalPreparation.EmittedLocalTypes, captured, refs);
        for (var index = 0; index < captured.Length; index++)
            ClrMemberResolution.ResolveReferencedStaticCalls(captured[index], refs,
                physicalPreparation.EmittedLocalTypes,
                physicalPreparation.Declarations.DeclarationIds,
                OutputNameFor(inputsWithSources[index].Path));

        // Complete collection surfaces module-wide before any consumer snapshots
        // their final interface graph. Helper signatures use the pre-birth
        // referenced-value scope, not the local carrier-owner projection.
        var referencedValues = FBoundStarProjectionErasure.CarrierProjectionContext.ForReferencedValuesSource(
            carrierRealization, finalCarrierTypes, aliasTransitions);
        if (!referenceBuild)
            CollectionBclSlotSynthesis.ApplyAll(captured, refs, currentDeclarations,
                type => BirTypeLowering.LowerPhysicalType(type, scalarProjection, typeArg: true),
                suspendTransitions.PublishMethods);
        foreach (var source in captured)
        {
            if (appBuild) StarProjectionCountLowering.Apply(source);
            ReadOnlyCollectionViewInterfaces.Apply(source, refs);
        }
        if (referenceBuild)
        {
            if (KotlinMapStorageSynthesis.EmitReferenceSurface(captured, refs, suspendTransitions.PublishTypes) is { } mapStorage)
                physicalPreparation.EmittedLocalTypes.Add(mapStorage);
        }
        else
        {
            var iteratorProtocol = KotlinIteratorPhysicalProtocol.Prepare(refs, captured,
                substituteStdlibBuild ? localExistentialOwners : null);
            foreach (var name in KotlinMapStorageSynthesis.ApplyAll(captured, refs, substituteStdlibBuild,
                         type => referencedValues.Rewrite(type), suspendTransitions.PublishTypes, iteratorProtocol, currentDeclarations))
                physicalPreparation.EmittedLocalTypes.Add(name);
            foreach (var name in ReadOnlyCollectionStorageSynthesis.ApplyAll(captured, refs,
                         type => referencedValues.Rewrite(type), suspendTransitions.PublishMethods,
                         suspendTransitions.PublishTypes, currentDeclarations))
                physicalPreparation.EmittedLocalTypes.Add(name);
            foreach (var adapter in ReverseEnumeratorBridgeSynthesis.ApplyAll(captured, refs,
                         suspendTransitions.PublishMethods, suspendTransitions.PublishTypes, iteratorProtocol, currentDeclarations, iterationSlots))
                physicalPreparation.EmittedLocalTypes.Add(adapter.Name.Value);
            if (nativeCursorHost != null)
            {
                var adapter = ReverseEnumeratorBridgeSynthesis.NativeCursorType(refs);
                nativeCursorHost.Types = nativeCursorHost.Types.OrEmpty().Append<IBirTypeDeclaration>(adapter).ToArray();
                suspendTransitions.PublishTypes(nativeCursorHost, new IBirTypeDeclaration[] { adapter });
                physicalPreparation.EmittedLocalTypes.Add(adapter.Name.Value);
            }
        }
        refs.SetLocalEmittedTypes(inventory.EmittedTypeFqns.Concat(physicalPreparation.EmittedLocalTypes)
            .Except(physicalPreparation.ExternalCanonicalTypes, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal));
        // Newly authored bridge bodies need the same inherited/static selection
        // after every root has reached its final collection representation.
        ClrMemberResolution.ResolveInheritedExternalCalls(physicalPreparation.EmittedLocalTypes, captured, refs);
        for (var index = 0; index < captured.Length; index++)
            ClrMemberResolution.ResolveReferencedStaticCalls(captured[index], refs,
                physicalPreparation.EmittedLocalTypes,
                physicalPreparation.Declarations.DeclarationIds,
                OutputNameFor(inputsWithSources[index].Path));
        if (!referenceBuild)
            foreach (var source in captured) ExactExternalDeclarationIdentity.Apply(source, refs);

        // Delegate construction consumes the selected physical target, including
        // references that first bind at this clock in a stdlib build.
        ClrMemberResolution.ResolvePhysicalLocalDelegateTargets(captured, refs,
            localCarriers: localExistentialOwners);

        // Freeze the current declaration occurrences before metadata emission.
        // Helpers added during invocation lowering are not part of this inventory.
        var capturedInvocations = CapturedGenericInvocation.PrepareLocalDeclarations(captured,
            flattenMissingOwners: substituteStdlibBuild);
        KClassMemberBinding.BindDeclarations(captured, localExistentialOwners, refs);
        if (!referenceBuild) refs.CapturePhysicalUnsignedArrayViews(captured);
        foreach (var source in captured)
        {
            if (!referenceBuild) UnsignedArrayViewLowering.RecordManagedArrayReads(source, refs);
            RoundtripMetadata.PrepareMetadata(source, substituteStdlibBuild, (file, owner, method, identity) => {
                suspendTransitions.ReportMetadataIdentityTransfer(file, owner, method, identity);
                origins?.ConsumeMethodIdentity(method, identity.DeclarationId.Value);
            });
            SuspendResidueLowering.DropModifier(source);
            ClrMemberResolution.EnsurePlainCallDescriptors(source);
        }

        // Every terminal consumer validates the SAME owning records and the
        // producer-reported changes before their source capabilities end.
        var continuingRoots = captured.ToArray();
        suspendTransitions.Projection.SealSourceContinuations();
        genericRepresentations.CompleteSourceContinuation(continuingRoots, aliasTransitions, suspendTransitions.Projection);
        valueRepresentations.CompleteSourceContinuation(continuingRoots, aliasTransitions, suspendTransitions.Projection);
        UncheckedGenericCastReturnErasure.CompleteSourceDeclarations(uncheckedDeclarations,
            continuingRoots, aliasTransitions, suspendTransitions.Projection);
        var carrierContinuation = FBoundStarProjectionErasure.CompleteRealization(carrierRealization);
        currentDeclarations.CompleteSourceCustody(suspendTransitions.Projection);
        for (var index = 0; index < captured.Length; index++)
        {
            files.Add(new BirFile(inputsWithSources[index].Path, captured[index], inputsWithSources[index].Suspend));
            captured[index] = null;
        }
        aliasTransitions.Release();
        retiredDeclarations.Clear();
        suspendTransitions.Release();
        suspendModule.ReleaseSourceDeclarations();
        return new LoadedBirModule(files, sourceIndex,
            valueRepresentations, representationMethodFrames,
            new ModulePreparation(inventory, enums,
                carrierContinuation, physicalPreparation, capturedInvocations, sharedCells, delegateDeclarations,
                companionExtensionBindings.EmbedExtensionMarker, memberIndexers, clrScalarFacades.PreparedInputs));
    }

    List<CirFile> TransformFiles(LoadedBirModule module, ReferenceMetadataIndex refs)
    {
        _enumRuntimeLookup |= module.Preparation.Enums.RuntimeLookup;
        var birFiles = module.Files;
        var valueRepresentations = module.ValueRepresentations;
        KotlinRuntimeTypeWitness.ValueRepresentations = valueRepresentations;
        var representationAliases = module.SourceIndex.CollisionAliases;
        var localValueTypeFqns = module.SourceIndex.ValueTypes;
        ValueTypeOracle isValueFqn = type => refs.IsValueType(type, localValueTypeFqns);
        // A generic query implementation accepts its declared erased bound, not the closed CLR E.
        // State that ABI before frame materialization and declaration/use snapshots; typed overrides
        // retain their concrete signature and their ordinary query guard.
        var representationMethodFrames = module.RepresentationMethodFrames;

        // Rich-enum declarations require their API metadata even in a runtime
        // stdlib build; the typed prefix has already resolved their uses.
        var localRichEnums = module.Preparation.Enums.Rich;
        // Later enum metadata and reflection indexing use the same module-wide
        // native-enum inventory already consumed by typed dispatch binding.
        var localBasicEnums = module.Preparation.Enums.Basic;

        // Call-boundary materialization has completed in the owning prefix.
        // The remaining type/slot/suspend owners consume this module-wide set.
        var staged = new List<(BirFileDeclaration Root, string OutputName)>();
        foreach (var bir in birFiles)
        {
            origins?.PhysicalInput(bir.Root, bir.Path);
            staged.Add((bir.Root, OutputNameFor(bir.Path)));
        }

        // Continue the owning prefix's selected carrier facts;
        // do not reselect them after source custody completes.
        var localExistentialOwners = module.Preparation.Carriers.LocalOwners;

        // Suspend residue, logical results and final override slots have already
        // been resolved module-wide on the continuing owning graph.

        // Comparable slots, effective visibility, nesting and opaque carriers
        // were resolved in that order before source custody completed.

        // Placed generic self/delegate/static owners, volatile ordering and CLR
        // literal fields were resolved before source custody completed.

        // Inherited owners, their erased call boundaries, constrained dispatch,
        // and late foreign adapters were resolved on owning BIR. The remaining
        // structural owners consume those exact facts.

        // Source custody and the native transport consumers have finished.
        // Consume their facts without recapturing source eligibility.
        FBoundStarProjectionErasure.RemoveTransientFacts(staged.Select(s => s.Root));
        var physicalPreparation = module.Preparation.PhysicalAbi;
        var emittedLocalTypes = physicalPreparation.EmittedLocalTypes;
        var externalCanonicalTypes = physicalPreparation.ExternalCanonicalTypes;
        var externalGenericConstraintValidation = physicalPreparation.GenericConstraints;
        // PHASE 2 — per-file type lowering onwards.
        var files = new List<CirFile>();
        var pendingOutput = new List<(BirFileDeclaration Root, string OutputName)>();
        // The fully-lowered roots, kept so the implementing-position half of the crossing refusal can be asked of the
        // WHOLE compilation at once: a Kotlin interface declared in one file may be the only path from a class in
        // another to the .NET declaration whose slot it cannot fill.
        var loweredRoots = new List<(BirFileDeclaration Root, string File)>();
        foreach (var (substituted, outputName) in staged)
        {
            // Physical signatures, collision/name allocation and properties are
            // complete before source custody ends.
            loweredRoots.Add((substituted, outputName));
        }

        // Collection surfaces, their generated-call binding and exact external
        // declaration edges are complete on the continuing owning BIR.

        var capturedInvocations = module.Preparation.CapturedInvocations;
        var delegateDeclarations = module.Preparation.DelegateDeclarations;
        // PHASE 3B — final native binding and validation of the stable physical graph.
        bool runtimeRepresentationTypes = false;

        var physicalRoots = loweredRoots.ToArray();
        var physicalDocuments = physicalRoots.Select(file => file.Root).ToArray();
        var stdlibSingleton = ClrMemberResolution.BindStdlibSingletons(physicalDocuments, emittedLocalTypes, refs,
            ownsStdlib: _options.StdlibMode != BuildStdlibMode.App, metadataBuild: _options.RefBuild);
        BirStaticFieldGet UnitValue() => stdlibSingleton(ClrMemberResolution.UnitFqn);
        // Resolve every file's operands on its continuing owning graph before
        // declaration binding or CGI can add edits.
        var boundOwners = DeclarationSelectionCustody.LocalOwners.Of(emittedLocalTypes);
        foreach (var (root, name) in physicalRoots)
            DeclarationSelectionCustody.Validate(root, DeclarationSelectionCustody.Boundary.Binder, name, boundOwners);
        foreach (var root in physicalDocuments)
            CallableReferenceLowering.BindReferencedTargets(root, refs);
        var physicalBases = new SupertypeGraph.PhysicalBaseApplications(physicalDocuments, refs);
        foreach (var root in physicalDocuments)
            ClrMemberResolution.Apply(root, refs, emittedLocalTypes, metadataBuild: _options.RefBuild,
                stdlibSingleton: stdlibSingleton, physicalBases: physicalBases);
        ClrMemberResolution.ResolveExpressionQuotes(physicalDocuments, emittedLocalTypes, refs);
        // Resolve declaration operands on the continuing physical records before
        // invocation adaptation can append methods. The ordinary operation walk
        // has already bound its own call sites; it does not consume these edits.
        foreach (var root in physicalDocuments)
        {
            ClrMemberResolution.ApplyDeclarationBindings(root, refs, emittedLocalTypes);
            ClrMemberResolution.ResolveBaseConstructors(root, refs, emittedLocalTypes, _options.RefBuild);
        }
        // Index the same declarations by their selected MethodDef handles.
        // Allocated names and pending metadata cannot select another target.
        var physicalCapturedInvocations = CapturedGenericInvocation.BindPhysicalDeclarations(
            capturedInvocations, physicalDocuments, valueRepresentations.CaptureConstruction, externalGenericConstraintValidation, UnitValue);
        loweredRoots.Clear();
        foreach (var root in physicalDocuments)
            physicalCapturedInvocations.Apply(root, refs, emittedLocalTypes);
        // Final resolution distinguished actual accessors from public fields.
        // Consume their receiver-dispatch facts on the same owning typed graph;
        // retain each exact MemberRef and each resolved file's own arity snapshot.
        foreach (var root in physicalDocuments)
            ConstrainedTypeParameterReceiverBinding.ApplyResolvedProperties(root, refs);
        // Fixed BCL operands depend only on the reference universe. Author their
        // complete physical role table directly on the continuing typed roots.
        foreach (var root in physicalDocuments) ClrMemberResolution.ResolveWellKnown(emittedLocalTypes, root, refs);
        // Exact member resolution selected each MethodDef's CLR-only generic
        // constraints. Consume those facts on the same owning typed occurrences
        // before interface/delegate materialization; retain the prepared local
        // declarations and caller frames rather than rebuilding their authority.
        foreach (var root in physicalDocuments)
            externalGenericConstraintValidation.ApplyResolvedMembers(root);
        FBoundStarProjectionErasure.MaterializeProjectedStorage(physicalDocuments, module.Preparation.Carriers,
            emittedLocalTypes, refs, _options.RefBuild, physicalCapturedInvocations, delegateDeclarations,
            module.Preparation.TaskInputs);
        if (physicalCapturedInvocations.HasDeferredFixedCalls)
            foreach (var root in physicalDocuments)
                physicalCapturedInvocations.Apply(root, refs, emittedLocalTypes, finishFixedCalls: true);
        module.Preparation.MemberIndexers.Publish(physicalDocuments, refs, _options.RefBuild);
        // Only declarations marked at the original metadata phase own a header
        // obligation. Later synthesized types do not acquire source metadata;
        // pending source facts are opaque to the intervening physical binders.
        var typeVariance = new RoundtripMetadata.PendingTypeVariance();
        var facadeHeaders = physicalRoots.Where(file => file.Root.RoundtripMetadataPending.OrDefault())
            .GroupBy(file => file.Root.FileClass.OrDefault(), StringComparer.Ordinal)
            .Select(group => group.MinBy(file => file.File, StringComparer.Ordinal).Root)
            .ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var root in physicalDocuments)
        {
            // The CLR facade has one compiler header. Each contributing file
            // still owns all of its applied attributes and member metadata.
            if (!_options.SubstituteStdlibBuild && root.RoundtripMetadataPending.OrDefault()
                && !facadeHeaders.Contains(root))
                root.RoundtripMetadataPending = default;
            RoundtripMetadata.CompleteMetadata(root, _options.SubstituteStdlibBuild, typeVariance);
            if ((_options.RefBuild || _options.SubstituteStdlibBuild) && facadeHeaders.Contains(root))
                root.DefinitionKey = DeclarationIdentityBinding.PhysicalOnlyId(root.FileClass.Value, "stdlib-facade");
            if (_options.SubstituteStdlibBuild)
                runtimeRepresentationTypes |= RoundtripMetadata.HasRepresentationTypeAssociations(root);
        }
        // Interface obligations resolve against the complete final declaration
        // graph, using the same owning records as the following consumers.
        ClrMemberResolution.ResolveInterfaceSlots(emittedLocalTypes, physicalDocuments, refs, _options.RefBuild);
        RuntimeMethodDefinitions.FastPathKnownForwarders(physicalDocuments, refs);
        foreach (var (root, file) in physicalRoots)
        {
            // All member and interface-slot resolution is complete module-wide.
            // Materialize each construction's final delegate and any required
            // adapter as owning typed declarations with exact member bindings.
            ClrMemberResolution.MaterializeDelegateSlots(delegateDeclarations, root, refs, emittedLocalTypes, UnitValue, localExistentialOwners, _options.RefBuild);
            if (!_options.RefBuild) BottomCollectionNativeViews.MaterializeNullableCrossings(root, refs);
            ForeignStarProjectionBinding.DropDeclarationSignatures(root);
            // A saved foreign return is the resolver's declaration fact, not a
            // value to reconstruct from the caller-facing type or memberRef.
            ClrMemberResolution.CheckStamped(root, file);
            ForeignNullableGenericCrossing.Check(root, file);
        }
        // Implementing obligations are module-wide: an external slot may be
        // reached through a Kotlin interface in another input file.
        ForeignNullableGenericCrossing.CheckImplementedSlots(physicalRoots, refs);
        // The Kotlin producer owns the profile, independently of body stripping
        // or how the resulting CIR is packaged. Stdlib also has no-FIR builds.
        var assemblyMetadataOwner = _options.StdlibMode == BuildStdlibMode.App
            ? physicalDocuments.FirstOrDefault(root => root.KotlinMetadata.HasValue)
            : physicalDocuments.FirstOrDefault();
        if (assemblyMetadataOwner != null)
            RoundtripMetadata.PublishAssemblyProfile(assemblyMetadataOwner);
        // Consume CLR attribute origin and select each external constructor from
        // its declaration, retaining the shared foreign-parameter validation.
        foreach (var (root, file) in physicalRoots)
        {
            TypedAttributeBinding.Apply(emittedLocalTypes, root, refs, file);
            EntryPointApartment.Bind(root, refs);
        }
        // Native import lowering owns the MethodDef/ImplMap descriptor. Attribute
        // identity and generic-crossing validation remain authoritative.
        foreach (var root in physicalDocuments)
            PInvokeLowering.Apply(root, refs, localBasicEnums);
        // BirTypeLowering's mutable/read-only collection faces are sibling CLR interfaces. Materialize every cast
        // required by the final value-flow graph only now, after every synthetic declaration and exact memberRef is
        // stable. ilemit then emits those ordinary CIR casts without recognizing the collection ABI. A metadata/ref
        // build retains declaration types and only consumes semantic comparisons in executable constructor remnants.
        var physicalExistentialOwners = localExistentialOwners.Values.ToHashSet(StringComparer.Ordinal);
        TypedPhysicalValueCoercion.ApplyAll(emittedLocalTypes, delegateDeclarations, localExistentialOwners, physicalDocuments,
            UnitValue, isValueFqn, referenceBuild: _options.RefBuild,
            isReferenceOwner: owner => refs.ResolveNetType(owner)
                is { IsClass: true, IsValueType: false } native
                && native.FullName is not ("System.Object" or "System.ValueType" or "System.Enum"),
            isExistentialOwner: owner => owner.DeclarationAssembly == null && physicalExistentialOwners.Contains(owner.Name)
                || refs.IsExistentialPhysicalOwner(owner),
            isNativeReference: owner => refs.ResolveNetType(owner)
                is { IsValueType: false },
            referencedCarrier: refs.IsReferenceExistentialCarrierOf, references: refs);
        var nextLocalFieldSlot = 0;
        var nativeViews = _options.StdlibMode == BuildStdlibMode.App
            ? null : BottomCollectionNativeViews.SynthDefsFile(refs, firstMethodSlot: refs.LocalCanonicalDelegates.NextMethodSlot,
                allocateFieldSlot: () => nextLocalFieldSlot++);
        foreach (var root in physicalDocuments)
        {
            if (nativeViews != null) BottomCollectionNativeViews.BindOwnedCalls(root, nativeViews.ReferenceLinks);
            FunctionSignatureIdentity.Complete(root);
        }

        // Final executable CIR admission: every call/conversion and suspend state machine is now physical.
        // Ordered operands cross return, loop-transfer and protected-region boundaries only at an empty stack.
        // This must follow suspend lowering: a temporary CLR address must never become a state-machine field.
        if (!_options.RefBuild)
        {
            CapturedGenericInvocation.SupplyCapturedTypes(physicalDocuments, refs);
            var physicalResultType = TypedPhysicalValueCoercion.ResultTypeOracle(physicalDocuments, refs);
            foreach (var root in physicalDocuments)
                TypedPhysicalOperandNormalization.Apply(root, isValueFqn, physicalResultType, refs);
        }

        // Every representation synthesis is now complete. Validate the exact MethodDef table that CIR will describe;
        // do not defer a generated/user collision to ilemit and do not invent a late name after calls are bound.
        DeclarationIdentityBinding.ValidateFinalPhysicalNames(physicalDocuments, refs);
        foreach (var (root, _) in physicalRoots) TypedProtectedRegions.Apply(root, refs);
        if (!_options.SubstituteStdlibBuild && _options.StdlibMode != BuildStdlibMode.App)
            foreach (var (root, _) in physicalRoots) RoundtripMetadata.StampStdlibImplementations(root);
        RoundtripMetadata.PreferNativeTypeVisibility(physicalDocuments);

        // Canonical runtime synthetics were useful as module-wide representation templates, but an application does
        // not emit their TypeDefs. Remove those declarations from CIR so its local/external ownership is literal:
        // every surviving reference to the type names the runtime assembly and no duplicate local declaration exists.
        foreach (var (root, _) in physicalRoots)
            if (root.Types.HasValue)
                root.Types = root.Types.Value.Where(type => !externalCanonicalTypes.Contains(TypedCirProjection.TypeName(type))).ToArray();

        // Compare against the attributes and declarations that will actually be emitted.
        // Direct edges now have their final physical shape. Assign InterfaceImpl
        // rows before encoding hierarchy deltas; CIR preserves this vector.
        PhysicalInterfaceIdentity.ApplyAll(physicalDocuments, refs);
        RoundtripMetadata.PreferClrDefaultConstants(physicalDocuments, refs, isValueFqn);
        var definitions = RoundtripMetadata.LocalDefinitions(physicalDocuments);
        var linksToPublish = new DefinitionPublication(refs);
        if (_options.SubstituteStdlibBuild) StdlibLinkMap.AssignBridgeKeys(physicalDocuments);
        // MethodSemantics belongs to the emitted module, independent of
        // whether this image also carries its own FIR declarations.
        var nativeNames = new Dictionary<BirFunctionDeclaration, string>(ReferenceEqualityComparer.Instance);
        var shortenedAccessors = _options.SubstituteStdlibBuild ? null : RoundtripMetadata.ShortenedPropertyAccessors(physicalDocuments, nativeNames);
        var ordinary = _options.StdlibMode == BuildStdlibMode.App;
        var publication = RoundtripMetadata.IndexSourceDeclarations(physicalDocuments, definitions, nativeNames, ordinary);
        var linked = ordinary ? publication : null;
        foreach (var root in physicalDocuments)
        {
            RoundtripMetadata.PreferNativeScalarTypes(root, emittedLocalTypes, refs, linked);
            RoundtripMetadata.FreezeSourceDeclarations(root);
        }
        var publishedCompanions = physicalDocuments.SelectMany(file => file.Types.OrEmpty())
            .Where(type => type.RoundtripTypeFacts?.Companion != null)
            .ToDictionary(type => type.Name.Value, type => type.RoundtripTypeFacts.Companion, StringComparer.Ordinal);
        foreach (var root in physicalDocuments)
        {
            RoundtripMetadata.BindPublishedClassifiers(root, module.SourceIndex.Classifiers, emittedLocalTypes,
                externalCanonicalTypes, publishedCompanions,
                ownsBuiltinVocabulary: _options.StdlibMode != BuildStdlibMode.App);
            RoundtripMetadata.FinalizeDeclarationRecords(root, _options.SubstituteStdlibBuild, shortenedAccessors, typeVariance,
                publishPhysicalFieldIdentities: true, reportDefinitionRows: true, definitions: definitions,
                firLinks: linked, nativeNames: nativeNames, stdlibReference: _options.RefBuild, linksToPublish: linksToPublish);
        }
        var moduleResource = RoundtripMetadata.PublishSourceDeclarations(publication, _options.Release);
        if (!_options.SubstituteStdlibBuild)
            foreach (var root in physicalDocuments) ExecutableBirCodec.LinkBodies(root, definitions, linksToPublish);
        var hasAssemblyAttributes = physicalDocuments.Any(file => file.AssemblyAttrs.OrEmpty().Length != 0);

        // SERIALIZATION IS THE LAST THING, and not the tail of the loop above. The check that just ran asks each
        // Kotlin body which slot it fills, and the answer is a pass-to-pass record on the declaration that must not
        // reach CIR — so the check consumes it, and it can only do that once every file has been lowered and read.
        // Writing a file's JSON inside the loop froze that record into the CIR of every file but the last.
        // Preserve the assembly-wide fixed-member contract independently of source-root elision below. A valid
        // alias-only compilation can have every lowered source root removed by IsEmptyCir; its synthetic CIR root is
        // then the only surviving carrier, and ilemit must still receive the complete fail-closed role table.
        var fixedMemberSource = physicalRoots.Select(file => file.Root.WellKnownRefs.OrDefault())
            .FirstOrDefault(table => table != null);
        var survivingFacades = physicalDocuments.Where(root => !IsEmptyCir(root))
            .Select(root => root.FileClass.OrDefault()).ToHashSet(StringComparer.Ordinal);
        foreach (var (lowered, outputName) in physicalRoots)
        {
            // A file whose ENTIRE content was @ClrTypeAlias types (e.g. Primitives.kt, Comparable.kt) is now empty after
            // AliasHelperHoist dropped them — emit no CIR file for it (an empty file-class would be a pointless empty
            // static type in the assembly). Assembly declaration metadata also keeps a root alive; never skip in ref.
            // An otherwise empty fragment may still carry the shared header
            // or applied attributes of a facade materialized by a sibling.
            if (!_options.RefBuild && IsEmptyCir(lowered)
                && ((!lowered.DefinitionKey.HasValue && lowered.Attrs.OrEmpty().Length == 0)
                    || !survivingFacades.Contains(lowered.FileClass.OrDefault()))) continue;
            pendingOutput.Add((lowered, outputName));
        }

        ClosureSynthesis.LowerClosureConstructions(pendingOutput.Select(file => file.Root));

        // #220: both stdlib twins define the canonical wide-delegate family. This is a physical CLR declaration,
        // authored directly as CIR after all source-semantic passes have completed; it is not a Kotlin source type
        // and must not be fed back through those passes. The fixed synthetic file also makes the ownership visible in
        // captured CIR instead of letting ilemit manufacture an undeclared ABI from a build-mode switch.
        var physicalDefinitions = new List<CirFile>();
        var nextLocalMethodSlot = Math.Max(nativeViews?.NextMethodSlot ?? 0, delegateDeclarations.NextWideMethodSlot);
        if (_options.StdlibMode != BuildStdlibMode.App)
        {
            if (pendingOutput.Any(f => f.OutputName == CanonicalDelegateSynthesis.OutputName))
                throw new InvalidOperationException(
                    $"bir2cir: reserved synthetic CIR name '{CanonicalDelegateSynthesis.OutputName}' collides with an input file");
            var delegateDefinitions = refs.LocalCanonicalDelegates.File;
            if (fixedMemberSource != null) delegateDefinitions = delegateDefinitions with {
                WellKnownRefs = fixedMemberSource.CopyMembers(),
            };
            physicalDefinitions.Insert(0, new CirFile(CanonicalDelegateSynthesis.OutputName, delegateDefinitions));
            if (pendingOutput.Any(f => f.OutputName == BottomCollectionNativeViews.OutputName))
                throw new InvalidOperationException("bir2cir: reserved collection native-view CIR name collides with an input file");
            var nativeViewFile = nativeViews.File;
            if (fixedMemberSource != null) nativeViewFile = nativeViewFile with {
                WellKnownRefs = fixedMemberSource.CopyMembers(),
            };
            physicalDefinitions.Add(new CirFile(BottomCollectionNativeViews.OutputName, nativeViewFile));
        }

        // Model the round-trip attribute-class candidates once per assembly in a synthetic CIR
        // file (glob-sorted first via the `000-` prefix so its TypeDefs precede the user types, minimizing dump churn).
        // Alias declarations also survive in a stdlib runtime assembly; projection still excludes that assembly
        // by its explicit stdlib marker. Runtime twins also keep representation-type associations and rich-enum API maps.
        CirFile roundtripDefinitions = null;
        if (!_options.SubstituteStdlibBuild || runtimeRepresentationTypes || localRichEnums.Count != 0 || hasAssemblyAttributes
            || module.Preparation.EmbedExtensionMarker)
        {
            const string synthName = "000-dotkt-roundtrip-attrs.cir.json";
            // A real source file must never map to the reserved synthetic name — the two CirFiles would clobber on disk
            // and every Kotlin stamp would then silently vanish (its attr class absent -> BuildCab skips).
            if (pendingOutput.Any(f => f.OutputName == synthName) || physicalDefinitions.Any(file => file.OutputName == synthName))
                throw new InvalidOperationException($"bir2cir: reserved synthetic CIR name '{synthName}' collides with an input file");
            var attributeDefinitions = RoundtripMetadata.SynthDefsFile(refs, _options.StdlibMode, origins);
            if (module.Preparation.EmbedExtensionMarker)
                attributeDefinitions = attributeDefinitions with {
                    Types = [.. attributeDefinitions.Types, RoundtripMetadata.ExtensionMarkerDefinition(
                        refs, nextLocalFieldSlot++, nextLocalMethodSlot++)],
                };
            if (fixedMemberSource != null) attributeDefinitions = attributeDefinitions with {
                WellKnownRefs = fixedMemberSource.CopyMembers(),
            };
            roundtripDefinitions = new CirFile(synthName, attributeDefinitions);
            physicalDefinitions.Insert(0, roundtripDefinitions);
        }

        // These declarations already own physical CIR. Include their names in
        // the module's annotation-admission set, without projecting them to DOM.
        files.AddRange(physicalDefinitions);
        var finalRoots = pendingOutput.Select(file => file.Root).ToArray();
        var finalOwners = DeclarationSelectionCustody.LocalOwners.OfModule(finalRoots);
        foreach (var file in pendingOutput)
            DeclarationSelectionCustody.Validate(file.Root, DeclarationSelectionCustody.Boundary.Binder, file.OutputName, finalOwners);
        RuntimeMethodDefinitions.BindLocalSlots(finalRoots, refs, nextLocalMethodSlot);
        VolatileFieldLowering.ApplyAll(pendingOutput.Select(file => file.Root));
        LocalFieldDefinitions.BindSlots(pendingOutput.Select(file => file.Root), nextLocalFieldSlot, origins);
        // Publish the selected CLR TypeDef in physical slots. Kotlin shapes in
        // declaration/inline payloads were frozen before this projection.
        TypeNode ProjectPhysicalType(TypeNode type)
        {
            // Select the delegate while a nominal return is still distinct from the void atom.
            var selected = SourceDeclarationSignature.RewriteType(type, head => head,
                delegateCarrier: function => BirTypeLowering.SelectedDelegateCarrier(function, refs));
            return localClassifiers.Active ? SourceDeclarationSignature.RewriteType(selected, localClassifiers.Physical) : selected;
        }
        foreach (var file in pendingOutput)
            file.Root.Visit(node => {
                localClassifiers.Restore(node);
                // A constructor reference's void is a protocol marker, not a type use.
                if (node is BirMemberReference { Kind.Value: MemberRefNode.Kinds.Ctor } ctor)
                    ctor.RewritePhysicalFieldsInPlace(
                        (field, _, type) => field == "returnType" ? type : ProjectPhysicalType(type),
                        (_, _, types) => types.Select(ProjectPhysicalType).ToArray(), (_, _, _) => { });
                else node.RewriteTypeFieldsInPlace(ProjectPhysicalType);
            });
        var emitted = pendingOutput.SelectMany(file => file.Root.Types.OrEmpty()).Select(TypedCirProjection.TypeName)
            .Concat(physicalDefinitions.SelectMany(file => file.Model.Types).Select(type => type.Name))
            .Where(name => name != null).ToHashSet(StringComparer.Ordinal);
        // The owning lowering already selected the nominal TypeDefs. CIR
        // projection does not attach a scope by inspecting a bare spelling.
        var projectionContexts = pendingOutput.Select(file => new BirTypeLowering.PhysicalTypeContext(refs,
            refBuild: _options.RefBuild,
            isValue: isValueFqn,
            localTypes: emittedLocalTypes,
            interfaceMarkers: valueRepresentations.InterfaceMarkers,
            file: file.OutputName)).ToArray();
        var declarations = ClrTypeVariance.ApplyAll(pendingOutput.Select((file, index) =>
            new TypedCirProjection(emitted, projectionContexts[index], _options.Release, origins)
                .ProjectCirFileDeclaration(file.Root)).ToArray(), refs, origins);
        for (var index = 0; index < pendingOutput.Count; index++)
        {
            var source = pendingOutput[index].Root;
            if (index == 0 && linksToPublish.References.Count != 0)
                declarations[index] = declarations[index] with { DefinitionReferences = linksToPublish.References.ToArray() };
            if (moduleResource != null && ReferenceEquals(source, publication.Modules.Single().File))
                declarations[index] = declarations[index] with { LinkedResources = new[] { moduleResource } };
            // Dispatch delegates synthesized outside the source roots use the same physical projection.
            var declaration = delegateDeclarations.IncludeDispatchDelegates(source,
                typeVariance.Apply(source, declarations[index], _options.Release, origins),
                ProjectPhysicalType);
            if (!_options.RefBuild) TypedPhysicalValueCoercion.PreserveVirtualTargets(declaration, refs, origins);
            files.Add(new CirFile(pendingOutput[index].OutputName, declaration));
        }
        if (roundtripDefinitions != null) RoundtripMetadata.PruneAttributeDefinitions(files, roundtripDefinitions);
        return files;
    }

    // A lowered CIR root that carries no types, no methods and no fields contributes nothing — its file-class would be
    // an empty static type. True once AliasHelperHoist has dropped a file whose sole content was @ClrTypeAlias types.
    static bool IsEmptyCir(BirFileDeclaration root)
    {
        return root.Types.OrEmpty().Length == 0 && root.Methods.OrEmpty().Length == 0
            && root.Fields.OrEmpty().Length == 0 && root.AssemblyAttrs.OrEmpty().Length == 0;
    }

    // Validate the actual typed output graph, before its one boundary serialization.
    static void CheckCirSanity(IReadOnlyList<CirFile> files)
    {
        try { IrSanity.Check(files.Select(file => file.Model)); }
        catch (IrSanityException ex) { throw new InvalidOperationException($"{ex.Decl}: sanity: {ex.Message}"); }
    }

    // This convention affects output labels only, not how a buffer is decoded.
    static string OutputNameFor(string inputPath)
    {
        var name = Path.GetFileName(inputPath);
        if (name.EndsWith(".bir.json.deflate", StringComparison.Ordinal))
            return name[..^".bir.json.deflate".Length] + ".cir.json";
        if (name.EndsWith(".bir.msgpack", StringComparison.Ordinal))
            return name[..^".bir.msgpack".Length] + ".cir.json";
        if (name.EndsWith(".bir.json", StringComparison.Ordinal))
            return name[..^".bir.json".Length] + ".cir.json";
        if (name.EndsWith(".json", StringComparison.Ordinal))
            return name[..^".json".Length] + ".cir.json";
        return name + ".cir.json";
    }
}

// The three semantic build modes, selected by the single `--build-stdlib` CLI flag (absent = an app build). These
// REPLACE the old env-var soup (the stdlib-build + substitute env flags): metadata = COMPILE-set/SUBSTITUTE-unset,
// runtime = COMPILE-set/SUBSTITUTE-set, app = COMPILE-unset. (The fourth raw env combination — COMPILE-unset yet
// SUBSTITUTE-set — was never a real mode; the flag makes it unrepresentable.)
enum BuildStdlibMode { App, Metadata, Runtime }

sealed record LoweringOptions(IReadOnlyList<string> CompileReferences, BuildStdlibMode StdlibMode,
    bool ReflectionRestricted, bool Release, Action<BirLoweringDiagnostic> Diagnostic = null, bool TraceSuspends = false,
    BirTargetRuntime TargetRuntime = null, int? MaxDegreeOfParallelism = null, string AssemblyName = null)
{
    // The pure-Kotlin REFERENCE stdlib surface (`--build-stdlib=metadata` -> DotKt.Private.Stdlib.dll) keeps kotlin.*
    // type tokens verbatim and retires ordinary executable bodies. ilemit stubs the complete reference image;
    // every other invocation — the runtime stdlib build and app builds — lowers kotlin.* to the CLR vocabulary.
    public bool RefBuild => StdlibMode == BuildStdlibMode.Metadata;

    // The RUNTIME stdlib build (`--build-stdlib=runtime` -> DotKt.Stdlib.dll) — NOT an app build. Since #66 kotc emits
    // one substitute-independent BIR, the rt-only type-param drops (kotlin.Comparable bound / `in` variance) that kotc
    // used to do live here (StdlibSubstituteTypeParams). App builds keep those, substituting the Comparable bound to
    // System.IComparable — so this is the stdlib-runtime build ONLY. Runtime attribute stripping and every other
    // Kotlin-to-CLR representation decision are likewise completed in bir2cir before ilemit sees the CIR.
    public bool SubstituteStdlibBuild => StdlibMode == BuildStdlibMode.Runtime;
}

sealed record DriverOptions(string OutDir, IReadOnlyList<string> Inputs, CirFileFormat CirFormat, LoweringOptions Lowering)
{
    public static DriverOptions Parse(string[] args)
    {
        if (args.Length < 2)
            throw new UsageException("bir2cir: missing output directory or input files");

        var outDir = args[0];
        var refs = new List<string>();
        var inputs = new List<string>();
        var mode = BuildStdlibMode.App;
        var reflectionRestricted = false;
        var release = false;
        BirTargetRuntime targetRuntime = null;
        string assemblyName = null;
        var cirFormat = DotKt.Cir.CirFileFormat.MessagePack;

        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--compile-refs" when i + 1 < args.Length:
                    refs.AddRange(ManagedReferenceCatalog.Split(args[++i]));
                    break;
                case "--compile-refs":
                    throw new UsageException("bir2cir: --compile-refs requires a semicolon-separated path list");
                case "--ref":
                    throw new UsageException("bir2cir: --ref was replaced by --compile-refs");
                case "--assembly-name" when i + 1 < args.Length:
                    assemblyName = args[++i];
                    break;
                case "--assembly-name":
                    throw new UsageException("bir2cir: --assembly-name requires the emitted assembly's simple name");
                case "--target-framework-moniker" when i + 1 < args.Length:
                    try
                    {
                        targetRuntime = BirTargetRuntime.FromFrameworkMoniker(args[++i])
                            ?? throw new UsageException("bir2cir: --target-framework-moniker requires a framework name");
                    }
                    catch (ArgumentException ex) { throw new UsageException($"bir2cir: invalid target framework moniker '{args[i]}': {ex.Message}"); }
                    break;
                case "--target-framework-moniker":
                    throw new UsageException("bir2cir: --target-framework-moniker requires a framework name");
                case "--build-stdlib=metadata":
                    mode = BuildStdlibMode.Metadata;
                    break;
                case "--build-stdlib=runtime":
                    mode = BuildStdlibMode.Runtime;
                    break;
                case "--reflection-restricted":
                    reflectionRestricted = true;
                    break;
                case "--configuration" when i + 1 < args.Length:
                    release = string.Equals(args[++i], "Release", StringComparison.OrdinalIgnoreCase);
                    break;
                case "--configuration":
                    throw new UsageException("bir2cir: --configuration requires the target project's build configuration");
                case "--cir-format=json":
                    cirFormat = DotKt.Cir.CirFileFormat.Json;
                    break;
                case "--cir-format=msgpack":
                    cirFormat = DotKt.Cir.CirFileFormat.MessagePack;
                    break;
                default:
                    if (args[i].StartsWith("--build-stdlib", StringComparison.Ordinal))
                        throw new UsageException($"bir2cir: --build-stdlib requires 'metadata' or 'runtime' (got '{args[i]}')");
                    if (args[i].StartsWith("--", StringComparison.Ordinal))
                        throw new UsageException($"bir2cir: unknown option '{args[i]}'");
                    inputs.Add(args[i]);
                    break;
            }
        }

        if (inputs.Count == 0)
            throw new UsageException("bir2cir: no BIR input files");
        return new DriverOptions(outDir, inputs, cirFormat,
            new LoweringOptions(refs, mode, reflectionRestricted, release, TargetRuntime: targetRuntime,
                AssemblyName: assemblyName));
    }
}

sealed record BirFile(string Path, BirFileDeclaration Root, SuspendShapeAnalysis Suspend);
sealed record LoadedBirModule(IReadOnlyList<BirFile> Files,
    SourceModuleIndex SourceIndex,
    ValueRepresentationLowering ValueRepresentations,
    IReadOnlyDictionary<string, NullableRepresentationFrame> RepresentationMethodFrames,
    ModulePreparation Preparation);
sealed record ModulePreparation(TypedModuleInventory Inventory, EnumPreparation Enums,
    FBoundStarProjectionErasure.CarrierRealizationContinuation Carriers,
    PhysicalAbiPreparation PhysicalAbi,
    CapturedGenericInvocation.PendingDeclarations CapturedInvocations,
    IReadOnlyList<SharedSyntheticSynthesis.CellStorage> SharedCells, PhysicalDelegateDeclarations DelegateDeclarations,
    bool EmbedExtensionMarker, MemberIndexerProjection MemberIndexers, ClrGenericScalarFacades.TaskInputs TaskInputs);
sealed record PhysicalAbiPreparation(HashSet<string> EmittedLocalTypes,
    HashSet<string> ExternalCanonicalTypes,
    ExternalGenericConstraintValidation.Prepared GenericConstraints,
    IReadOnlyDictionary<string, string> PropertyAccessors,
    SourceModuleIndex Declarations);
sealed record EnumPreparation(HashSet<string> Rich, HashSet<string> Basic, bool RuntimeLookup);
sealed record CirFile(string OutputName, DotKt.Cir.CirFileDeclaration Model);

static class JsonOptions
{
    // MaxDepth raised off the STJ default (64) so a deeply-nested-lambda CIR document serializes (#147).
    public static readonly JsonSerializerOptions Indented = new() {
        WriteIndented = true, MaxDepth = DotKt.Bir.BirJson.MaxDepth,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
    };
}

sealed class UsageException : Exception
{
    public UsageException(string message) : base(message) { }
}
