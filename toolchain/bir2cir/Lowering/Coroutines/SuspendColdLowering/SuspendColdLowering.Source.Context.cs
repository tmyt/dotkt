using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    // One compilation's suspend clocks. These are the actual continuing declarations,
    // not a second signature catalogue or projected MethodDef stand-ins.
    internal sealed class SuspendModuleContext
    {
        internal IReadOnlyList<BirFileDeclaration> Roots { get; private set; }
        internal ReferenceMetadataIndex References { get; }
        internal IReadOnlySet<string> EmittedTypeNames { get; }
        internal bool AppBuild { get; }
        internal IReadOnlyDictionary<string, string> ExistentialOwners { get; }
        internal ValueTypeOracle IsValue { get; }
        internal IDictionary<string, int[]> PhysicalParameterIndices { get; }
        internal IDictionary<string, string> PhysicalDeclarationSources { get; }
        internal SourceDeclarationTransitions Transitions { get; }
        internal Func<string, SourceModuleIndex.Declaration?> SelectedStdlibDeclaration { get; }
        internal Action<BirLoweringDiagnostic> Diagnostic { get; }
        internal Func<string, string> AllocateTypeName { get; }
        internal IReadOnlyList<SourceNamedEntry> NamedEntries { get; private set; }
        readonly Dictionary<MethodDefinitionIdentity, MethodDefinitionIdentity> coldDefinitions = new();
        internal MethodDefinitionIdentity ColdDefinitionOf(MethodDefinitionIdentity selected)
        {
            // Selection may be projected before its declaring type has been lowered.
            if (!coldDefinitions.TryGetValue(selected, out var cold))
                coldDefinitions.Add(selected, cold = new MethodDefinitionIdentity { OverrideOrigin = selected.OverrideOrigin });
            return cold;
        }
        ILookup<string, SourceNamedEntry> suspendSlots;
        internal SourceNamedEntry TaskSlot(string id) => (suspendSlots ??= NamedEntries.Where(e =>
            e.Owner != null && !e.Method.Static.OrDefault() && e.Method.DeclarationId.HasValue)
            .ToLookup(e => e.Method.DeclarationId.Value, StringComparer.Ordinal))[id].SingleOrDefault();
        internal IReadOnlyList<SourceHelperDeclaration> HelperDeclarations { get; private set; }
        TypeNode continuationStar;
        internal TypeNode ContinuationStar => continuationStar ??= ResolveContinuationStar();
        internal TypeNode.Fqn ContinuationOf(TypeNode argument) =>
            References.CompilerRuntimeDeclaration(ContinuationFqn) with { Args = [BirGraphValue.CopyType(argument)] };
        internal bool ContinuationBaseIsLocal => References.OwnsStdlibRuntimeDeclaration(ContinuationImplFqn);
        static TypeNode NullableAny() => new TypeNode.Nullable(AnyTn);
        ReferenceMetadataIndex.RuntimeInstanceSlot invokeSuspendSlot;
        ReferenceMetadataIndex.RuntimeInstanceSlot invokeSuspendInitialSlot;
        readonly ReferenceMetadataIndex.RuntimeInstanceSlot[] createSlots = new ReferenceMetadataIndex.RuntimeInstanceSlot[3];
        internal ReferenceMetadataIndex.RuntimeInstanceSlot InvokeSuspendSlot => invokeSuspendSlot ??=
            References.CompilerRuntimeInstanceSlot(BaseContinuationImplFqn, "invokeSuspend", [NullableAny()]);
        internal ReferenceMetadataIndex.RuntimeInstanceSlot InvokeSuspendInitialSlot => invokeSuspendInitialSlot ??=
            References.CompilerRuntimeInstanceSlot(BaseContinuationImplFqn, "invokeSuspendInitial", [NullableAny()]);
        internal ReferenceMetadataIndex.RuntimeInstanceSlot CreateSlot(int arity)
        {
            var completion = ContinuationOf(new TypeNode.Star());
            var role = Math.Min(arity, 2);
            return createSlots[role] ??= References.CompilerRuntimeInstanceSlot(BaseContinuationImplFqn, "create", role switch {
                0 => [completion],
                1 => [NullableAny(), completion],
                _ => [new TypeNode.Array(NullableAny()), completion],
            });
        }
        internal HashSet<IBirTypeDeclaration> ConsumedIntrinsicClosures { get; } = new(ReferenceEqualityComparer.Instance);
        internal IReadOnlyDictionary<string, BirTypeParameter[]> LambdaOwnerParameters { get; private set; }
        internal bool Stage0Complete { get; private set; }
        bool sourceReleased;

        internal SuspendModuleContext(IReadOnlyList<BirFileDeclaration> roots,
            ReferenceMetadataIndex references, IReadOnlySet<string> emittedTypeNames, bool appBuild,
            IReadOnlyDictionary<string, string> existentialOwners, ValueTypeOracle isValue,
            SourceDeclarationSignatures sourceSignatures,
            IDictionary<string, int[]> physicalParameterIndices,
            IDictionary<string, string> physicalDeclarationSources,
            SourceDeclarationTransitions transitions,
            Func<string, SourceModuleIndex.Declaration?> selectedStdlibDeclaration = null,
            Action<BirLoweringDiagnostic> diagnostic = null,
            Func<string, string> allocateTypeName = null)
        {
            Roots = roots; References = references; EmittedTypeNames = emittedTypeNames;
            AppBuild = appBuild; ExistentialOwners = existentialOwners; IsValue = isValue ?? (_ => false);
            PhysicalParameterIndices = physicalParameterIndices;
            PhysicalDeclarationSources = physicalDeclarationSources;
            Transitions = transitions ?? throw new ArgumentNullException(nameof(transitions));
            SelectedStdlibDeclaration = selectedStdlibDeclaration ?? references.SelectedStdlibDeclaration;
            Diagnostic = diagnostic;
            // Standalone suspend lowering uses the same reservation rule as the full pipeline.
            if (allocateTypeName == null)
            {
                var names = CurrentTypeNames(roots).ToHashSet(StringComparer.Ordinal);
                names.UnionWith(emittedTypeNames);
                allocateTypeName = name => FBoundStarProjectionErasure.CarrierDemandPlan.AllocateTypeName(names, name);
            }
            AllocateTypeName = allocateTypeName;
            var entries = new List<SourceNamedEntry>();
            var helpers = new List<SourceHelperDeclaration>();
            foreach (var file in roots)
            {
                var fileClass = file.FileClass.OrDefault();
                RecordMethods(file.Methods.OrEmpty(), null, fileClass, file);
                foreach (var owner in file.Types.OrEmpty())
                {
                    var name = owner.Name.OrDefault();
                    RecordMethods(owner.Methods.OrEmpty(), owner, name, file);
                }
            }
            NamedEntries = entries; HelperDeclarations = helpers;

            void RecordMethods(BirFunctionDeclaration[] methods, IBirTypeDeclaration owner,
                string ownerName, BirFileDeclaration file)
            {
                foreach (var method in methods)
                {
                    if (method.DeclarationId.HasValue
                        && sourceSignatures?.TryGetValue(method.DeclarationId.Value, out var signature) == true)
                        helpers.Add(new(ownerName, method, signature));
                    var name = method.Name.OrDefault();
                    if (name == null || owner != null && ownerName == null
                        || !IsSourceColdCandidate(method, owner == null, appBuild)) continue;
                    entries.Add(new(file, owner, method));
                    if (!method.SuspendRet.HasValue)
                        throw new InvalidOperationException($"bir2cir: suspend-lowering: the suspend declaration `{ownerName}.{name}` carries no `suspendRet` slot.");
                }
            }
        }

        internal static IEnumerable<string> CurrentTypeNames(IEnumerable<BirFileDeclaration> roots) =>
            roots.SelectMany(file => file.Types.OrEmpty().Select(type => type.Name.OrDefault())
                .Append(file.FileClass.OrDefault())).OfType<string>();

        TypeNode ResolveContinuationStar()
        {
            var continuation = References.CompilerRuntimeDeclaration(ContinuationFqn);
            if (continuation.DeclarationAssembly == null)
            {
                if (ExistentialOwners.TryGetValue(continuation.Name, out var local))
                    return new TypeNode.Fqn(local);
            }
            else if (References.TryReferenceExistentialCarrier(continuation, out var imported))
                return imported;
            throw new InvalidOperationException("suspend lowering requires the trusted Continuation<*> existential ABI");
        }

        // Stage0 is unconditional, including a module containing only suspend-lambda values.
        internal void PrepareStage0()
        {
            if (Stage0Complete) throw new InvalidOperationException("Suspend operand plans were prepared twice");
            PlanSuspensionBearingOperands(Roots, new SourceExprTyper(References), IsValue,
                (method, topLevel) => ShouldCheckSuspendBodySource(method, topLevel, AppBuild), Transitions.RetireDiscardedSubtree);
            Stage0Complete = true;
        }

        internal IBirStatement[] AcquireBody(SourceFunctionInput input)
        {
            if (input is SourceFunctionInput.Named named)
            {
                var body = named.Method.Body.OrEmpty();
                if (ContinuationBaseIsLocal)
                {
                    var detached = body.Select(statement => Transitions.CloneIndependent((BirGraphValue)statement)).ToArray();
                    ExecutableLocalBindings.Freshen(detached);
                    return detached.Cast<IBirStatement>().ToArray();
                }
                named.Method.Body = Array.Empty<IBirStatement>();
                return body;
            }
            if (input is SourceFunctionInput.Lambda lambda)
            {
                var body = lambda.Declaration.Body.OrEmpty();
                lambda.Declaration.Body = Array.Empty<IBirStatement>();
                return body;
            }
            throw new InvalidOperationException("Unknown suspend body owner");
        }

        // The lambda phase sees the completed Cold outputs. Do not take this first-wins
        // declaration-frame snapshot at the earlier named-entry collection clock.
        internal void BeginLambdaPhase()
        {
            if (!Stage0Complete || LambdaOwnerParameters != null)
                throw new InvalidOperationException("Invalid suspend-lambda preparation clock");
            var parameters = new Dictionary<string, BirTypeParameter[]>(StringComparer.Ordinal);
            foreach (var owner in Roots.SelectMany(file => file.Types.OrEmpty()))
                if (owner.Name.HasValue && !parameters.ContainsKey(owner.Name.Value))
                    parameters.Add(owner.Name.Value,
                        ConstrainedTypeParameterReceiverBinding.CloneTypeParametersWithErasedSourceBounds(owner));
            LambdaOwnerParameters = parameters;
        }

        internal void ReleaseSourceDeclarations()
        {
            if (!Stage0Complete || sourceReleased) throw new InvalidOperationException("Invalid suspend source release clock");
            sourceReleased = true;
            Roots = Array.Empty<BirFileDeclaration>(); NamedEntries = Array.Empty<SourceNamedEntry>();
            suspendSlots = null;
            HelperDeclarations = Array.Empty<SourceHelperDeclaration>();
            ConsumedIntrinsicClosures.Clear(); LambdaOwnerParameters = null;
        }
    }

    internal sealed record SourceNamedEntry(BirFileDeclaration File, IBirTypeDeclaration Owner,
        BirFunctionDeclaration Method);
    internal sealed record SourceHelperDeclaration(string Owner, BirFunctionDeclaration Method,
        SourceDeclarationSignature Signature);

    internal abstract record SourceFunctionInput(BirFileDeclaration File, IBirTypeDeclaration Owner)
    {
        internal sealed record Named(BirFileDeclaration File, IBirTypeDeclaration Owner,
            BirFunctionDeclaration Method, string StateMachineSuffix, BirTypeParameter[] OwnerParameters)
            : SourceFunctionInput(File, Owner);
        internal sealed record Lambda(BirFileDeclaration File, IBirTypeDeclaration Owner,
            BirNewSuspendLambda Declaration, string StateMachineName, BirTypeParameter[] DeclarationParameters,
            int OwnerParameterCount, bool Restricted)
            : SourceFunctionInput(File, Owner);
    }

    internal sealed record SourceMethodProjection(BirFunctionDeclaration Origin, BirFunctionDeclaration Projection);
    internal sealed record SourceBuildResult(IReadOnlyList<BirFunctionDeclaration> Methods,
        IReadOnlyList<IBirTypeDeclaration> Types, bool NeedsRootContinuation,
        IReadOnlyList<SourceMethodProjection> MethodProjections);

}
