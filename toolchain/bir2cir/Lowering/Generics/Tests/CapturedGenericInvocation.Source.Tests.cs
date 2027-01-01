using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CapturedGenericInvocation
{
    static readonly TypeNode String = new TypeNode.Fqn("string");

    static void LiveResultDisplayNamesSelfTest(ReferenceMetadataIndex refs)
    {
        var sourceParameter = new BirParameter { Name = "incoming", Type = Int };
        var named = new BirVariable { Name = "emitter-display", Type = Int, SourceLocal = new BirSourceLocal { SourceName = "value" } };
        var unnamed = new BirVariable { Type = Int };
        var byref = new TypeNode.ByRef(Int);
        var target = new BirMemberReference { DeclaringType = Object,
            ReturnType = new TypeNode.ByRef(new TypeNode.Tv("method", 0)) };
        var call = new BirCallStatic { Target = BirStaticTarget.Lowered(Object).Bound(target), TypeArgs = new TypeNode[] { Int },
            MethodWitnessFacts = new[] { new BirMethodWitness { Argument = 0 } } };
        var producer = new BirVariable { Name = "result", Type = byref, Init = new BirByRefOf { Inner = call } };
        static BirExpressionStatement Read(BirLocalBinding binding) => new() { Expr = new BirLocal { Binding = binding } };
        var enclosing = new BirFunctionDeclaration { Params = new[] { sourceParameter }, Ret = Int, Body = new IBirStatement[] {
            named, unnamed, producer, Read(sourceParameter.Binding.Value), Read(named.Binding.Value), Read(unnamed.Binding.Value),
        } };
        var use = LiveResultUse.Find(enclosing, "Probe", [], false, refs,
            new Dictionary<BirLocalBinding, TypeNode> { [sourceParameter.Binding.Value] = Int },
            key => key == sourceParameter.Binding.Value ? sourceParameter.Name.Value : null,
            () => "consume", finishFixed: true);
        Require(use != null && use.TryClose(byref, [], refs, out _, out _), "a borrowed result did not select its continuation");
        use.Replacement = new BirConstant { Type = Int, Value = new BirLiteral.IntegerLiteral(0) };
        var continuation = use.Finish(_ => null, refs);
        var parameters = continuation.Params.Value;
        Require(parameters is [{ Name.Value: "result" }, { Name.Value: "incoming" }, { Name.Value: "value" }, { Name.IsPresent: false }]
            && continuation.Body.Value.Select((statement, index) =>
                statement is BirExpressionStatement { Expr.Value: BirByRefLoad { Ptr.Value: BirLocal input } }
                && input.Binding == parameters[index + 1].Binding).All(selected => selected),
            "borrowed continuation parameters lost source displays or the exact inputs");
    }

    internal static void ScopedFixedFactsSelfTest(ReferenceMetadataIndex refs)
    {
        var iface = ReferenceMetadataIndex.ClrDefinitionType(typeof(IDisposable));
        var @class = ReferenceMetadataIndex.ClrDefinitionType(typeof(Exception));
        var @struct = ReferenceMetadataIndex.ClrDefinitionType(typeof(DateTime));
        var files = new[] { new BirFileDeclaration { FileClass = "Shadow", Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = iface.Name, Kind = "class" },
            new BirInterfaceDefinition { Name = @class.Name, Kind = "interface" },
            new BirClassDefinition { Name = @struct.Name, Kind = "class" },
        } } };
        var pending = PrepareLocalDeclarations(files, false);
        _ = BindPhysicalDeclarations(pending, files);
        var source = new TypeNode.Tv("type", 0);
        var scope = new CallableWitnessScope([new BirTypeParameter { Name = "T" }], [new(0, iface, false)]);
        bool Reopens(TypeNode.Fqn bound, IReadOnlyDictionary<string, ContainerBinding> locals) =>
            BindFixedWitnesses([new BirTypeParameter { Constraints = new TypeNode[] { bound } }], [], [], [source], [], [0],
                scope, default, refs, locals: locals).Facets.Length != 0;
        var fixedCall = Reopens(iface, null) && !Reopens(@class, null)
            && Reopens(iface, pending.Types) && !Reopens(@class, pending.Types)
            && !Reopens(iface with { Assembly = null }, pending.Types) && Reopens(@class with { Assembly = null }, pending.Types);
        var nullOperand = !AcceptsNullConstruction(@struct, refs, null) && !AcceptsNullConstruction(@struct, refs, pending.Types)
            && AcceptsNullConstruction(@struct with { Assembly = null }, refs, pending.Types)
            && AcceptsNullConstruction(new TypeNode.Nullable(@struct), refs, pending.Types);
        Require(fixedCall && nullOperand, $"a local namesake changed selected fixed-call witnesses ({fixedCall}) or null operand admission ({nullOperand})");
    }

    internal static void SelfTestPhysicalInvocation()
    {
        SourceParameterWitnessSelfTest();
        using var references = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location], runtimeStdlibBuild: true);
        references.SetLocalEmittedTypes(new HashSet<string> { RuntimeOwner, FunctionValueRepresentation.FunctionRuntime, OperationContract });
        var variable = new TypeNode.Tv("method", 0);
        var parameter = new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { variable },
            ErasedInnerConstraints = new TypeNode[] { variable }, Variance = "out" };
        var cloned = CloneParameter(parameter, type => Map(type, tv => new TypeNode.Tv("type", tv.I)));
        Require(cloned.Constraints.Value[0] == new TypeNode.Tv("type", 0)
            && cloned.ErasedInnerConstraints.Value[0] == variable && cloned.Variance.Value == "out"
            && !ReferenceEquals(cloned.ErasedInnerConstraints.Value, parameter.ErasedInnerConstraints.Value),
            "selected constraints must move frames without remapping erased constraints");

        var key = new TypeNode.Fqn("Key", new TypeNode[] { variable });
        BirCallStatic Call() => new() { Target = BirStaticTarget.Kotlin("selected-id", owner: new TypeNode.Fqn("Local")),
        Method = "selected",
            TypeArgs = new TypeNode[] { Object }, Sig = new TypeNode[] { key }, Ret = Object,
            Args = new IBirExpression[] { new BirConstant { Type = new TypeNode.Fqn("Key", new TypeNode[] { new TypeNode.Star() }),
                Value = new BirLiteral.NullLiteral() } } };
        BirFunctionDeclaration Caller() => Method("caller", [], [], Object,
            new IBirStatement[] { new BirReturn { Value = Call() } }, true, "public");
        var selected = Method("selected", new[] { new BirTypeParameter { Name = "T" } }, new TypeNode[] { key }, Object, [], true, "public");
        selected.DeclarationId = "selected-id";
        var runtimeSignature = RuntimeSignature(references, ClrMemberReferences.MethodHandleResult(references));
        var runtime = Method("starProjectionInvokeCapturedHelper", [], runtimeSignature, Object, [], true, "public");
        runtime.DeclarationId = "runtime-id";
        var operationParameter = new TypeNode.Mod(false, references.PlatformTypeNode("System.ObsoleteAttribute"),
            new TypeNode.Array(Object));
        var operationDeclaration = Method("applyCaptured", [new BirTypeParameter { Name = "T" }],
            [operationParameter], Object, [], false, "public") with {
            DeclarationId = "operation-slot", Abstract = true, Virtual = true, Body = default,
        };
        var roots = PreserveSourceFacts(new[] {
            new BirFileDeclaration { FileClass = "First", Methods = new[] { Caller() }, Types = new IBirTypeDeclaration[] {
                new BirClassDefinition { Name = "Key", Kind = "class", TypeParams = new[] { new BirTypeParameter { Name = "T" } } },
                new BirClassDefinition { Name = "Local", Kind = "class", Methods = new[] { selected } },
            } },
            new BirFileDeclaration { FileClass = "Second", Types = Array.Empty<IBirTypeDeclaration>(), Methods = new[] { Caller() } },
            new BirFileDeclaration { FileClass = RuntimeOwner, Methods = new[] { runtime }, Types = new IBirTypeDeclaration[] {
                new BirInterfaceDefinition { Name = OperationContract, Kind = "interface", Methods = new[] { operationDeclaration } },
            } },
            new BirFileDeclaration { FileClass = FunctionValueRepresentation.FunctionRuntime, Methods = new[] {
                Method("kotlinGenericSlot", [], [Object, references.PlatformTypeNode("System.Type")], Object, [], true, "public"),
            } },
        }, references);
        references.CaptureCompilerRuntimeDeclarations(roots);
        CaptureParameterWitnesses(roots);
        var selectedSource = roots[0].Types.Value[1].Methods.Value[0];
        var pending = PrepareLocalDeclarations(roots, flattenMissingOwners: false);
        var originalRoots = pending.Roots;
        var selectedDefinition = RuntimeMethodDefinitions.IdentityOf(selectedSource);
        var bindings = new CurrentDeclarationBindings(roots);
        var projection = new SourceDeclarationProjection(roots, bindings);
        foreach (var root in roots) RoundtripMetadata.PrepareMetadata(root, runtimeMode: false, projection.ReportMetadataIdentityTransfer);
        Require(!selectedSource.DeclarationId.IsPresent && selectedSource.RoundtripDeclarationIdentity.HasValue,
            "test must cross the real ID-consuming metadata phase");
        projection.SealSourceContinuations();
        bindings.CompleteSourceCustody(projection);
        projection.Release();
        var physical = roots;
        var prepared = BindPhysicalDeclarations(pending, physical);
        var target = physical[0].Types.Value[1].Methods.Value[0];
        Require(ReferenceEquals(target, selectedSource) && ReferenceEquals(target.LocalMethodDefinition, selectedDefinition)
            && pending.Roots == null
            && originalRoots.All(root => root.Source == null && root.SourceOccurrences == null
                && root.File.Source == null && root.File.SourceOccurrences == null
                && root.Types.All(type => type.Source == null && type.SourceOccurrences == null && type.SourceHeaders == null)),
            "same-record completion must retain the selected definition and release only staging anchors");
        Reject(() => BindPhysicalDeclarations(pending, physical));

        // Membership is fixed, while the selected declaration value is live.
        target.Ret = String;
        var late = Method("late", [], [], Object, [], true, "public");
        late.DeclarationId = "late-id";
        physical[0].Types.Value[1].Methods = new[] { target, late };
        var lateCall = Call() with { LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(late) };
        Require(prepared.LocalTarget(new Invocation(lateCall)) == null, "later methods must not be recaptured into membership");
        var firstMethod = physical[0].Methods.Value[0];
        var firstBody = firstMethod.Body.Value;
        var firstType = physical[0].Types.Value[1];
        var emitted = new HashSet<string>(physical.SelectMany(root => root.Types.OrEmpty()).Select(type => type.Name.Value), StringComparer.Ordinal);
        // A capture ID identifies the source of the witnesses, not a missing
        // physical call target, even with exactly one same-named declaration.
        Reject(() => prepared.Apply((BirFileDeclaration)physical[1].DeepClone(), references, emitted));
        foreach (var root in physical.Take(2))
        {
            var call = (BirCallStatic)((BirReturn)root.Methods.Value[0].Body.Value[0]).Value.Value;
            call.LocalMethodDefinition = selectedDefinition;
            call.SelectedGenericCallable = call.DeclarationId.Value;
            call.Target = call.Target.ConsumeDeclaration();
        }
        prepared.Apply(physical[0], references, emitted);
        prepared.Apply(physical[1], references, emitted);
        var helper = (BirClassDefinition)physical[0].Types.Value[^2];
        var operation = (BirClassDefinition)physical[0].Types.Value[^1];
        var forward = (BirCallStatic)((BirCast)((BirReturn)helper.Methods.Value[0].Body.Value[0]).Value.Value).E.Value;
        var replacement = (BirCallStatic)((BirReturn)firstBody[0]).Value.Value;
        Require(ReferenceEquals(firstMethod, physical[0].Methods.Value[0]) && ReferenceEquals(firstBody, firstMethod.Body.Value)
            && ReferenceEquals(firstType, physical[0].Types.Value[1]) && ReferenceEquals(target, firstType.Methods.Value[0])
            && helper.Name.Value == "First.dotkt$captured$0" && physical[1].Types.Value[0].Name.Value == "Second.dotkt$captured$1"
            && emitted.Contains(helper.Name.Value) && forward.Ret.Value == String && forward.TypeArgs.Value.Single() == variable
            && !forward._capturedGenericArgument.HasValue && !forward._capturedGenericTarget.HasValue
            && !forward._capturedGenericResult.HasValue && !forward._resolvedMethodTypeParams.HasValue
            && replacement.Method.Value == runtime.Name.Value && replacement.Args.Value.Length == runtimeSignature.Length
            && !helper.RoundtripTypeHeaderPending.HasValue && !helper.Methods.Value[0].RoundtripMetadataPending.HasValue,
            "typed invocation must continue live owners, preserve module order and append fresh unmarked helpers");
        RuntimeMethodDefinitions.BindLocalSlots(physical, references);
        var secondHelper = physical[1].Types.Value[0];
        var operationBody = operation.Methods.Value.Single();
        var contractDeclaration = physical[2].Types.Value.Single().Methods.Value.Single();
        var operationImplementation = operationBody.ClrInterfaceImpls.Value.Single();
        var direct = (BirCallStatic)((BirReturn)operationBody.Body.Value.Single()).Value.Value;
        Require(replacement.Args.Value[^1] is BirNew { Type.Value: TypeNode.Fqn op } && op.Name == operation.Name.Value
            && direct.LocalMethodDefinitionSlot.Value == helper.Methods.Value[0].LocalMethodDefinitionSlot.Value
            && direct.TypeArgs.Value.Single() == variable
            && operationImplementation.LocalMethodDefinitionSlot.HasValue
            && operationImplementation.LocalMethodDefinitionSlot == contractDeclaration.LocalMethodDefinitionSlot
            && operationImplementation.Params.Value.Single() == operationParameter
            && operationBody.Params.Value.Single().Type.Value == operationParameter,
            "the generic virtual operation must implement the selected runtime slot and call the selected helper");
        Require(replacement.LocalMethodDefinitionSlot.HasValue
            && forward.LocalMethodDefinitionSlot.Value == target.LocalMethodDefinitionSlot.Value
            && replacement.LocalMethodDefinitionSlot == physical[2].Methods.Value.Single().LocalMethodDefinitionSlot
            && replacement.Args.Value[0] is BirMethodDefinition definition && !definition.MemberRef.IsPresent
            && definition.LocalMethodDefinitionSlot.Value == helper.Methods.Value[0].LocalMethodDefinitionSlot.Value
            && secondHelper.Methods.Value[0].LocalMethodDefinitionSlot.Value != definition.LocalMethodDefinitionSlot.Value,
            "captured helper operands must link to their exact declarations, not an identically named Invoke sibling");
        var coordinates = (BirNewArray)replacement.Args.Value[3];
        var tokenType = references.PlatformTypeNode("System.Type");
        Require(replacement.Args.Value[1] is BirNewArray fallback && fallback.Elem.Value == tokenType
            && replacement.Args.Value[2] is BirNewArray owners && owners.Elem.Value == tokenType
            && replacement.Sig.Value[1] is TypeNode.Array { Elem: TypeNode.Fqn carried } && carried == tokenType
            && replacement.Sig.Value[2] == replacement.Sig.Value[1],
            "captured helper argument arrays and call signature must retain the same framework TypeDef");
        Require(coordinates.Elems.Value.Select(e => ((BirLiteral.IntegerLiteral)((BirConstant)e).Value.Value).Value)
                .SequenceEqual(new long[] { 0, 0, 0, -1, (long)WitnessSource.Nominal }),
            "source capture witnesses must survive the metadata frontier");
        FrontierGuards();
        CapturedValueReceiverInvocation.SelfTest();
        LiveResultDisplayNamesSelfTest(references);

        static void FrontierGuards()
        {
            static (BirFileDeclaration Source, PendingDeclarations Pending) Start()
            {
                var source = new BirFileDeclaration { FileClass = "Guard", Types = Array.Empty<IBirTypeDeclaration>(),
                    Methods = new[] {
                        new BirFunctionDeclaration { Name = "same", Static = true, DeclarationId = "guard-id" },
                        new BirFunctionDeclaration { Name = "idless", Static = false },
                    } };
                return (source, PrepareLocalDeclarations(new[] { source }, false));
            }
            void RejectSourceChange(Action<BirFileDeclaration> change)
            {
                var state = Start(); change(state.Source);
                Reject(() => BindPhysicalDeclarations(state.Pending, new[] { state.Source }));
                Require(state.Pending.Roots[0].Source != null && state.Pending.Roots[0].File.SourceOccurrences != null,
                    "failed completion must not partially release or re-admit membership");
            }
            RejectSourceChange(file => file.Methods.Value[0] = (BirFunctionDeclaration)file.Methods.Value[0].DeepClone());
            RejectSourceChange(file => file.Methods.Value[1] = (BirFunctionDeclaration)file.Methods.Value[1].DeepClone());
            RejectSourceChange(file => (file.Methods.Value[0], file.Methods.Value[1]) = (file.Methods.Value[1], file.Methods.Value[0]));
            RejectSourceChange(file => file.Methods = file.Methods.Value.Append(new BirFunctionDeclaration { Name = "unreported" }).ToArray());
            RejectSourceChange(file => file.Methods = file.Methods.Value.ToArray());
            RejectSourceChange(file => file.Methods.Value[1].Name = "changed-idless");
            RejectSourceChange(file => file.Methods.Value[1].Static = true);
            RejectSourceChange(file => file.FileClass = "other");
            RejectSourceChange(file => file.Types = OptionalField<IBirTypeDeclaration[]>.Null);

            // Absence and explicit null stay distinct even for empty vectors.
            foreach (var nullVector in new[] { false, true })
            {
                var source = new BirFileDeclaration { FileClass = "Presence",
                    Methods = nullVector ? OptionalField<BirFunctionDeclaration[]>.Null : default };
                var pending = PrepareLocalDeclarations(new[] { source }, false);
                source.Methods = nullVector ? default : OptionalField<BirFunctionDeclaration[]>.Null;
                Reject(() => BindPhysicalDeclarations(pending, new[] { source }));
            }
            var wrongRoot = Start();
            Reject(() => BindPhysicalDeclarations(wrongRoot.Pending, new[] { (BirFileDeclaration)wrongRoot.Source.DeepClone() }));

            var one = new BirFunctionDeclaration { Name = "one", DeclarationId = "shared-id" };
            var two = new BirFunctionDeclaration { Name = "two", DeclarationId = "shared-id" };
            var earlier = new BirClassDefinition { Name = "Earlier", Kind = "class", Methods = new[] { one } };
            var later = new BirClassDefinition { Name = "Later", Kind = "class", Methods = new[] { two } };
            var last = new BirClassDefinition { Name = "Earlier", Kind = "class", Methods = Array.Empty<BirFunctionDeclaration>() };
            var files = new[] { new BirFileDeclaration { FileClass = "First", Types = new IBirTypeDeclaration[] { earlier, later } },
                new BirFileDeclaration { FileClass = "Last", Types = new IBirTypeDeclaration[] { last } } };
            var captured = PrepareLocalDeclarations(files, true);
            var first = RuntimeMethodDefinitions.IdentityOf(one);
            var second = RuntimeMethodDefinitions.IdentityOf(two);
            Require(ReferenceEquals(captured.Types["Earlier"], captured.Roots[1].Types[0]) && captured.FlattenMissingOwners,
                "last type membership or flatten mode changed");
            Reject(() => BindPhysicalDeclarations(captured, files.Reverse().ToArray()));
            var prepared = BindPhysicalDeclarations(captured, files);
            BirFunctionDeclaration Linked(MethodDefinitionIdentity selected) => prepared.LocalTarget(
                new Invocation(new BirCallStatic { LocalMethodDefinition = selected, SelectedGenericCallable = "shared-id" })).Method;
            Require(ReferenceEquals(Linked(first), one) && ReferenceEquals(Linked(second), two)
                && ReferenceEquals(captured.Types["Earlier"].Type, last), "typed completion reselected a method or type");

            foreach (var change in new Action<BirClassDefinition>[] {
                type => type.Name = "different",
                type => type.Kind = "interface",
                type => type.Methods = type.Methods.Value.ToArray(),
            })
            {
                var type = new BirClassDefinition { Name = "Owner", Kind = "class", Methods = new[] { new BirFunctionDeclaration { Name = "method" } } };
                var file = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { type } };
                var pending = PrepareLocalDeclarations(new[] { file }, false);
                change(type);
                Reject(() => BindPhysicalDeclarations(pending, new[] { file }));
            }
            // The same actual declaration cannot own two physical slots.
            var shared = new BirFunctionDeclaration { Name = "shared" };
            var duplicate = new BirFileDeclaration { Methods = new[] { shared, shared } };
            Reject(() => BindPhysicalDeclarations(PrepareLocalDeclarations(new[] { duplicate }, false), new[] { duplicate }));
        }
    }

    static void SourceParameterWitnessSelfTest()
    {
        var variable = new TypeNode.Tv("method", 0);
        var signature = new TypeNode.Fqn("Key", new TypeNode[] { variable });
        var frame = new NullableRepresentationFrame(1, Array.Empty<int>());
        var method = new BirFunctionDeclaration { Name = "selected", DeclarationId = "capture-witness",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Params = new[] { new BirParameter { Name = "key", Type = signature } }, NullableRepresentationFrame = frame };
        var member = new BirFunctionDeclaration { Name = "member", DeclarationId = "member-witness",
            Params = new[] { new BirParameter { Name = "value", Type = new TypeNode.Tv("type", 0) } } };
        var sibling = new BirFunctionDeclaration { Name = "sibling", DeclarationId = "sibling-witness",
            Params = Array.Empty<BirParameter>() };
        var owner = new BirClassDefinition { Name = "Owner", Kind = "class", Methods = new[] { member },
            TypeParams = new[] { new BirTypeParameter { Name = "T" } } };
        var files = new[] { new BirFileDeclaration { Methods = new[] { method }, Types = new IBirTypeDeclaration[] { owner } },
            new BirFileDeclaration { Methods = new[] { sibling } } };
        CaptureParameterWitnesses(files);
        Require(_parameterWitnesses["capture-witness"].Single() is TypeNode.Fqn captured
            && captured.Args.Single() == variable && !ReferenceEquals(captured, signature)
            && !ReferenceEquals(captured.Args, signature.Args)
            && _parameterWitnesses["member-witness"].Single() == new TypeNode.Tv("type", 0)
            && _parameterWitnesses["sibling-witness"].Length == 0
            && ReferenceEquals(_methodWitnessFrames["capture-witness"], frame)
            && ReferenceEquals(files[0].Methods.Value[0], method) && ReferenceEquals(owner.Methods.Value[0], member),
            "typed witness capture changed module membership/frame or kept a mutable source type vector");
        signature.Args[0] = String;
        method.Params.Value[0].Type = Object;
        Require(((TypeNode.Fqn)_parameterWitnesses["capture-witness"][0]).Args[0] == variable,
            "late physical parameter mutation changed the earlier witness authority");
    }

    static void Require(bool value, string message)
    { if (!value) throw new InvalidOperationException("Typed captured invocation: " + message); }
    static void Reject(Action action)
    {
        try { action(); } catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Captured declaration frontier accepted a changed or consumed occurrence");
    }
}
