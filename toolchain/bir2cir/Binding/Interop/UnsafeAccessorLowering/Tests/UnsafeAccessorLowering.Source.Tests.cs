using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class UnsafeAccessorLowering
{
    static void RequireSourceAccess(bool value, string message)
    { if (!value) throw new InvalidOperationException("Typed lexical access: " + message); }
    // Generated accessors bind [UnsafeAccessor] in the configured System.Runtime contract.
    static readonly Lazy<ReferenceMetadataIndex> SourceTestReferences = new(() => BuildSourceTestReferences());
    static ReferenceMetadataIndex BuildSourceTestReferences(BirTargetRuntime runtime = null)
    {
        var core = typeof(object).Assembly.Location;
        return ReferenceMetadataIndex.Build([core, Path.Combine(Path.GetDirectoryName(core)!, "System.Runtime.dll")],
            targetRuntime: runtime);
    }

    static BirExpressionStatement SourceTestStatement(IBirExpression expression)
        => new() { Expr = OptionalField<IBirExpression>.Of(expression) };
    static IBirExpression SourceTestExpression(BirFunctionDeclaration method, int index)
        => ((BirExpressionStatement)method.Body.Value[index]).Expr.Value;
    sealed class SourceAccessTestTransitions : SuspendColdLowering.SourceDeclarationTransitions
    {
        internal override (BirFunctionDeclaration Method, IBirTypeDeclaration Owner) LocalDelegateTarget(IBirExpression target) => throw new InvalidOperationException("Unexpected delegate body lookup");
        internal readonly List<BirFunctionDeclaration> Methods = new();
        internal readonly List<IBirTypeDeclaration> Types = new();
        internal override BirGraphValue CloneIndependent(BirGraphValue source) => throw new InvalidOperationException("UnsafeAccess cloned an executable occurrence");
        internal override void RetireDiscardedSubtree(BirGraphValue source) => throw new InvalidOperationException("UnsafeAccess discarded an executable occurrence");
        internal override void RetireMethod(BirFileDeclaration file, IBirTypeDeclaration owner, BirFunctionDeclaration method) => throw new InvalidOperationException();
        internal override void ProjectMethod(BirFunctionDeclaration origin, BirFunctionDeclaration projection) => throw new InvalidOperationException();
        internal override void RetireTypes(BirFileDeclaration file, IReadOnlyList<IBirTypeDeclaration> removed) => throw new InvalidOperationException();
        internal override void PublishMethods(BirFileDeclaration file, IBirTypeDeclaration owner, IReadOnlyList<BirFunctionDeclaration> methods)
        {
            foreach (var method in methods) RequireSourceAccess((owner?.Methods.OrEmpty() ?? file.Methods.OrEmpty())
                .Any(current => ReferenceEquals(current, method)), "method birth preceded attachment");
            Methods.AddRange(methods);
        }
        internal override void PublishTypes(BirFileDeclaration file, IReadOnlyList<IBirTypeDeclaration> types)
        {
            foreach (var type in types) RequireSourceAccess(file.Types.OrEmpty().Any(current => ReferenceEquals(current, type)), "holder birth preceded attachment");
            Types.AddRange(types);
        }
    }

    internal static void SourceSelfTest()
    {
        var integer = new TypeNode.Fqn("System.IO.MemoryStream");
        var ownerVariable = new TypeNode.Tv("type", 0);
        var methodVariable = new TypeNode.Tv("method", 0);
        var receiverType = new TypeNode.Fqn("Target", new TypeNode[] { integer });
        var receiverDeclaration = new BirLocalFunction { Id = "receiverLocal", Decl = new BirFunctionDeclaration {
            Name = "receiverLocal", Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Fqn("kotlin.Unit"), Body = Array.Empty<IBirStatement>() } };
        var receiver = new BirValueBlock { Stmts = new IBirStatement[] { receiverDeclaration },
            Result = OptionalField<IBirExpression>.Of(new BirLocal { Binding = new BirLocalBinding(), Sty = receiverType }), Sty = receiverType };
        var argumentDeclaration = new BirLocalFunction { Id = "argumentLocal", Decl = new BirFunctionDeclaration {
            Name = "argumentLocal", Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Fqn("kotlin.Unit"), Body = Array.Empty<IBirStatement>() } };
        var argument = new BirValueBlock { Stmts = new IBirStatement[] { argumentDeclaration },
            Result = OptionalField<IBirExpression>.Of(new BirLocal { Binding = new BirLocalBinding() }) };
        BirCallInstance Call(IBirExpression recv, IBirExpression arg) => new() {
            Target = BirInstanceTarget.Kotlin(receiverType, "target-secret"), Recv = OptionalField<IBirExpression>.Of(recv), Method = "secret",
            Sig = new TypeNode[] { methodVariable }, TypeArgs = new TypeNode[] { integer }, Args = new[] { arg },
            MemberVisibility = "private", MemberOwnerTypeParams = new[] { new BirTypeParameter { Name = "T" } },
            MemberMethodTypeParams = new[] { new BirTypeParameter { Name = "M", Constraints = new TypeNode[] { ownerVariable } } },
            MemberReturnType = ownerVariable, DynRet = integer, Sty = integer,
        };
        var first = Call(receiver, argument);
        var secondReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = receiverType };
        var secondArgument = new BirLocal { Binding = new BirLocalBinding() };
        var caller = new BirFunctionDeclaration { Name = "run", Params = new[] {
            SourceParameter("target", receiverType), SourceParameter("arg", integer),
            SourceParameter("second", receiverType), SourceParameter("secondArg", integer) }, Body = new IBirStatement[] {
            SourceTestStatement(first), SourceTestStatement(Call(secondReceiver, secondArgument)) } };
        var target = new BirFunctionDeclaration { Name = "secret", DeclarationId = "target-secret", Vis = "private",
            Params = new[] { SourceParameter("value", methodVariable) }, Ret = ownerVariable,
            NullableGenericRet = new TypeNode.Nullable(ownerVariable), TypeParams = new[] {
                new BirTypeParameter { Name = "M", Constraints = new TypeNode[] { ownerVariable }, SpecialConstraints = new[] { "class" } } } };
        var targetType = new BirClassDefinition { Name = "Target", TypeParams = new[] { new BirTypeParameter {
            Name = "T", Constraints = new TypeNode[] { new TypeNode.Fqn("System.IDisposable") } } }, Methods = new[] { target } };
        var root = new BirFileDeclaration { FileClass = "Caller", Methods = new[] { caller }, Types = new IBirTypeDeclaration[] { targetType } };
        SourceMethodRelaySelfTest((BirFileDeclaration)root.DeepClone());
        SourceMethodRelayFactsSelfTest();
        var transitions = new SourceAccessTestTransitions();
        using var references = BuildSourceTestReferences(BirTargetRuntime.FromFrameworkMoniker(".NETCoreApp,Version=v9.0"));
        var candidates = new ModuleNames();
        candidates.Accessor(target.Name.Value);
        var occupied = new BirClassDefinition { Name = candidates.Holder() };
        root.Types = new IBirTypeDeclaration[] { targetType, occupied };
        ApplyAll([root], references, transitions, new());
        var rewritten = (BirCallStatic)SourceTestExpression(caller, 0);
        var repeated = (BirCallStatic)SourceTestExpression(caller, 1);
        var holder = (BirClassDefinition)transitions.Types.Single();
        var accessor = holder.Methods.Value[0];
        var wrapper = holder.Methods.Value[1];
        RequireSourceAccess(ReferenceEquals(rewritten.Args.Value[0], receiver) && ReferenceEquals(rewritten.Args.Value[1], argument)
            && ReferenceEquals(receiver.Stmts.Value[0], receiverDeclaration) && ReferenceEquals(argument.Stmts.Value[0], argumentDeclaration)
            && ReferenceEquals(repeated.Args.Value[0], secondReceiver) && ReferenceEquals(repeated.Args.Value[1], secondArgument),
            "receiver/arguments or registered descendants were copied");
        RequireSourceAccess(holder.Name.Value != occupied.Name.Value
            && transitions.Methods.Count == 0 && root.Types.Value.Length == 3 && root.Methods.Value.Length == 1
            && repeated.Method.Value == rewritten.Method.Value && repeated.DeclarationId.Value == wrapper.DeclarationId.Value,
            "cache reuse, actual birth count, or holder ownership changed");
        RequireSourceAccess(accessor.TypeParams.Value[0].Constraints.Value[0] is TypeNode.Tv { Scope: "type", I: 0 }
            && holder.TypeParams.Value[0].Constraints.Value[0] is TypeNode.Fqn { Name: "System.IDisposable" }
            && accessor.UnsafeTargetDeclarationId.Value == "target-secret" && wrapper.UnsafeSignatureTargetDeclarationId.Value == "target-secret"
            && wrapper.NullableErasureOwnershipKnown.Value && !accessor.NullableErasureOwnershipKnown.IsPresent
            && wrapper.NullableGenericRet.Value is TypeNode.Nullable { Of: TypeNode.Tv { I: 0 } }
            && !ReferenceEquals(accessor.TypeParams.Value[0], target.TypeParams.Value[0]), "physical frames/nullable ownership were not retained independently");
        RequireSourceAccess(rewritten.Sty.Value is TypeNode.Fqn { Name: "System.IO.MemoryStream" }
            && !first.MemberVisibility.IsPresent && !first.MemberMethodTypeParams.IsPresent, "continuing call result or consumed facts changed");
        SourceFieldAndConstructorSelfTest(genericCaller: false);
        SourceFieldAndConstructorSelfTest(genericCaller: true);
        SourceGenericStorageRelaySelfTest();
        SourceConstructorScopeSelfTest();
        SelectedForwarderTargetSourceSelfTest();
        Console.WriteLine("[typed UnsafeAccessor] self-test OK (owning operands, exact frames, immediate births, cache and storage)");
    }

    static void SourceMethodRelaySelfTest(BirFileDeclaration root)
    {
        var host = root.Types.Value.Single();
        var target = host.Methods.Value.Single();
        var caller = root.Methods.Value.Single();
        var first = (BirCallInstance)SourceTestExpression(caller, 0);
        var second = (BirCallInstance)SourceTestExpression(caller, 1);
        first.Virtual = second.Virtual = true;
        var closedType = first.Sty.Value;
        var owner = first.OwnerType.Value;
        var receiverType = new TypeNode.Tv("method", 0);
        var receiverParameter = SourceParameter("constrained", receiverType);
        caller.TypeParams = new[] { new BirTypeParameter { Name = "B", Constraints = new[] { owner } } };
        caller.Params = caller.Params.Value.Append(receiverParameter).ToArray();
        var constrainedReceiver = SourceLocal(receiverParameter);
        var constrained = new BirConstrainedCall {
            Target = BirConstrainedTarget.Kotlin(owner, first.DeclarationId), Method = first.Method,
            Virtual = true, RecvType = receiverType, Recv = constrainedReceiver,
            Args = new IBirExpression[] { SourceLocal(caller.Params.Value[1]) }, Sig = first.Sig,
            TypeArgs = first.TypeArgs, Ret = closedType, Sty = closedType,
        };
        var nonvirtual = second with { Virtual = false, Recv = SourceLocal(caller.Params.Value[2]),
            Args = new IBirExpression[] { SourceLocal(caller.Params.Value[3]) } };
        var boundReceiver = SourceLocal(caller.Params.Value[0]);
        var function = new TypeNode.Fn(false, closedType, new[] { closedType });
        var bound = new BirNewBoundDelegate { OwnerType = first.OwnerType, Recv = boundReceiver,
            Method = first.Method, DeclarationId = first.DeclarationId, Sig = first.Sig, TypeArgs = first.TypeArgs,
            FuncType = function, Virtual = true };
        caller.Body = caller.Body.Value.Concat(new[] {
            SourceTestStatement(bound), SourceTestStatement(constrained), SourceTestStatement(nonvirtual),
        }).ToArray();

        var transitions = new SourceAccessTestTransitions();
        ApplyAll([root], SourceTestReferences.Value, transitions, new());
        RequireSourceAccess(transitions.Methods.Count == 2, "one private target requires distinct virtual and nonvirtual relays");
        var relay = transitions.Methods[0];
        var nonvirtualRelay = transitions.Methods[1];
        var forwarded = (BirCallInstance)((BirReturn)relay.Body.Value.Single()).Value.Value;
        var nonvirtualForwarded = (BirCallInstance)((BirReturn)nonvirtualRelay.Body.Value.Single()).Value.Value;
        var rewritten = (BirCallInstance)SourceTestExpression(caller, 0);
        var repeated = (BirCallInstance)SourceTestExpression(caller, 1);
        var rebound = (BirNewBoundDelegate)SourceTestExpression(caller, 2);
        var constrainedCall = (BirConstrainedCall)SourceTestExpression(caller, 3);
        var nonvirtualCall = (BirCallInstance)SourceTestExpression(caller, 4);
        RequireSourceAccess(transitions.Types.Count == 0 && ReferenceEquals(host.Methods.Value[1], relay)
            && target.Vis.Value == "private" && relay.Vis.Value == "internal" && !relay.Extern.OrDefault()
            && relay.ProjectedAccessBinding == null && relay.LocalBodyEntry?.Id == relay.DeclarationId.Value,
            "generic access relay did not remain a local body on the selected host");
        RequireSourceAccess(ReferenceEquals(rewritten.Recv.Value, first.Recv.Value) && ReferenceEquals(rewritten.Args.Value, first.Args.Value)
            && rewritten.OwnerType.Value == first.OwnerType.Value && repeated.LocalMethodDefinition == rewritten.LocalMethodDefinition
            && rebound.LocalMethodDefinition == rewritten.LocalMethodDefinition && ReferenceEquals(rebound.Recv.Value, boundReceiver)
            && rebound.OwnerType.Value == owner && rebound.CalleeOwner.Value == owner && !rebound.Virtual.Value
            && rebound.TypeArgs.Value.SequenceEqual(bound.TypeArgs.Value) && rebound.FuncType.Value == function,
            "generic relay lost the caller's owner, operands or reused MethodDef");
        RequireSourceAccess(ReferenceEquals(constrainedCall.Recv.Value, constrainedReceiver)
            && ReferenceEquals(constrainedCall.Args.Value, constrained.Args.Value)
            && constrainedCall.Iface.Value == owner && constrainedCall.RecvType.Value == receiverType
            && constrainedCall.TypeArgs.Value.SequenceEqual(constrained.TypeArgs.Value)
            && constrainedCall.Ret.Value == closedType && constrainedCall.Virtual.Value
            && constrainedCall.LocalMethodDefinition == rewritten.LocalMethodDefinition
            && !constrainedCall.SuspendFunctionReturnFact.IsPresent,
            "constrained relay lost its receiver, closed application, dispatch or selected MethodDef");
        RequireSourceAccess(!nonvirtualCall.Virtual.Value && !nonvirtualForwarded.Virtual.Value
            && ReferenceEquals(nonvirtualCall.LocalMethodDefinition, nonvirtualRelay.LocalMethodDefinition)
            && ReferenceEquals(nonvirtualForwarded.LocalMethodDefinition, target.LocalMethodDefinition),
            "nonvirtual call reused the virtual relay or changed its target dispatch");
        RequireSourceAccess(forwarded.Virtual.Value && forwarded.Recv.Value is BirThis
            && forwarded.TypeArgs.Value is [TypeNode.Tv { Scope: "method", I: 0 }]
            && forwarded.OwnerType.Value is TypeNode.Fqn { Args: [TypeNode.Tv { Scope: "type", I: 0 }] }
            && ReferenceEquals(forwarded.LocalMethodDefinition, target.LocalMethodDefinition)
            && relay.TypeParams.Value[0].StructurallyEquals(target.TypeParams.Value[0])
            && relay.NullableGenericRet.Value == target.NullableGenericRet.Value,
            "generic relay lost the selected dispatch, open slots, constraints or nullable return");
    }

    static void SourceMethodRelayFactsSelfTest()
    {
        var refs = SourceTestReferences.Value;
        var unit = new TypeNode.Fqn("kotlin.Unit");
        var integer = new TypeNode.Fqn("kotlin.Int");
        var owner = new TypeNode.Fqn("Receiver");
        TypeNode Container(TypeNode argument) => new TypeNode.Fqn("Invariant", [argument]);
        var invariant = Container(new TypeNode.Tv("method", 0));
        var projected = Container(new TypeNode.Star());
        foreach (var isStatic in new[] { true, false })
        {
            var value = SourceParameter("value", projected);
            var receiver = SourceParameter("receiver", owner);
            var defaultValue = new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(12) };
            var signatureAttribute = new BirAttribute { Attr = new TypeNode.Fqn("Probe.Parameter") };
            var target = new BirFunctionDeclaration { Name = "invoke", DeclarationId = "original", Static = isStatic,
                Vis = "private", TypeParams = new[] { new BirTypeParameter { Name = "M" } },
                Ret = unit, DotktValueReturn = true, Params = new[] { SourceParameter("value", invariant),
                    SourceParameter("count", integer) with { Attrs = new[] { signatureAttribute },
                        DefaultBir = new BirDefaultBody { Index = 1, Body = defaultValue } } } };
            var actuals = new IBirExpression[] { SourceLocal(value) with { Sty = projected },
                new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(7) } };
            IBirExpression call = isStatic
                ? new BirCallStatic { Target = BirStaticTarget.Kotlin("original", owner: owner), Method = target.Name,
                    Args = actuals, Sig = new[] { invariant, integer }, TypeArgs = new[] { integer }, Sty = unit }
                : new BirCallInstance { Target = BirInstanceTarget.Kotlin(owner, "original"), Method = target.Name,
                    Args = actuals, Sig = new[] { invariant, integer }, TypeArgs = new[] { integer }, Sty = unit,
                    Recv = SourceLocal(receiver), Virtual = true };
            var root = new BirFileDeclaration { FileClass = "AccessSite",
                Methods = new[] { new BirFunctionDeclaration { Name = "read", Params = new[] { receiver, value },
                    Body = new IBirStatement[] { SourceTestStatement(call) } } },
                Types = new IBirTypeDeclaration[] {
                    new BirClassDefinition { Kind = "class", Name = owner.Name, Methods = new[] { target } },
                    new BirClassDefinition { Kind = "class", Name = "Invariant", TypeParams = new[] { new BirTypeParameter { Name = "E" } } },
                } };
            root = CapturedGenericInvocation.PreserveSourceFacts([DefaultBirCarrier.FreezeSourceDefaults(root)], refs).Single();
            var caller = root.Methods.Value.Single();
            target = root.Types.Value[0].Methods.Value.Single();
            var original = (BirGraphValue)SourceTestExpression(caller, 0);
            var (arguments, result, witnessTarget) = Capture(original);
            RequireSourceAccess(arguments.OrEmpty() is [var captured] && captured.Argument.Value == 0
                && captured.OwnerPositions.Value is [0] && result.Value == unit && witnessTarget.Value == "original"
                && target.Params.Value[1].Attrs.Value.Any(DefaultBirCarrier.IsDefault), "capture/default fixture missed its source facts");
            var transitions = new SourceAccessTestTransitions();
            ApplyAll([root], refs, transitions, new());
            var relay = transitions.Methods.Single();
            var replacement = (BirGraphValue)SourceTestExpression(caller, 0);
            var (keptArguments, keptResult, keptTarget) = Capture(replacement);
            RequireSourceAccess(ReferenceEquals(arguments.Value, keptArguments.Value)
                && keptResult.Value == result.Value && keptTarget.Value == witnessTarget.Value
                && ReferenceEquals(replacement.LocalMethodDefinition, relay.LocalMethodDefinition)
                && replacement.SelectedGenericCallable == relay.LocalBodyEntry?.Id,
                "generic capture witnesses did not stay on the original declaration across relay selection");
            RequireSourceAccess(relay.DotktValueReturn.Value
                && relay.Body.Value is [BirReturn { Value.HasValue: true } returned]
                && ReferenceEquals(((BirGraphValue)returned.Value.Value).LocalMethodDefinition, target.LocalMethodDefinition),
                "Unit-valued relay discarded the selected call result");
            RequireSourceAccess(relay.Params.Value[1].Attrs.Value is [var retained] && retained.StructurallyEquals(signatureAttribute)
                && target.Params.Value[1].Attrs.Value.Any(DefaultBirCarrier.IsDefault),
                "relay copied the executable default or removed a parameter attribute from the selected declaration");
        }

        static (OptionalField<CapturedGenericArgument[]>, OptionalField<TypeNode>, OptionalField<string>) Capture(BirGraphValue call) =>
            call switch {
                BirCallStatic s => (s._capturedGenericArgument, s._capturedGenericResult, s._capturedGenericTarget),
                BirCallInstance i => (i._capturedGenericArgument, i._capturedGenericResult, i._capturedGenericTarget),
                _ => throw new InvalidOperationException("Expected the original relay call form"),
            };
    }

    static void SelectedForwarderTargetSourceSelfTest()
    {
        var owner = new TypeNode.Fqn("ForwarderStorage");
        var integer = new TypeNode.Fqn("System.Int32");
        var text = new TypeNode.Fqn("System.String");
        var receiver = new BirLocal { Binding = new BirLocalBinding(), Sty = owner };
        BirFunctionDeclaration Secret(string clrName, string id) => new() {
            Name = clrName, DeclarationId = id, Vis = "private", Ret = integer,
            Params = Array.Empty<BirParameter>(),
        };
        BirNewBoundDelegate Bind(string id) => new() {
            OwnerType = owner, Recv = receiver, Method = "read", DeclarationId = id,
            MemberVisibility = "private", FuncType = new TypeNode.Fn(false, integer, Array.Empty<TypeNode>()),
            Sig = Array.Empty<TypeNode>(),
        };

        foreach (var reversed in new[] { false, true })
        {
            var selectedMethod = Secret("allocatedRead", "selected-read");
            selectedMethod.DeclarationId = default;
            var decoyMethod = Secret("read", "decoy-read");
            var selectedField = new BirFieldDeclaration { Name = "allocatedSlot", Type = integer, Vis = "private" };
            var decoyField = new BirFieldDeclaration { Name = "slot", Type = text, Vis = "private" };
            var read = LocalFieldDefinitions.Select(new BirFieldGet { OwnerType = owner, Name = "slot", Recv = receiver },
                selectedField);
            var unselectedRead = new BirFieldGet { OwnerType = owner, Name = "slot", Recv = receiver };
            var selectedCallback = Bind("decoy-read");
            selectedCallback.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(selectedMethod);
            var caller = new BirFunctionDeclaration { Name = "use", Params = new[] { SourceParameter("target", owner) },
                Body = new IBirStatement[] { SourceTestStatement(selectedCallback), SourceTestStatement(Bind("decoy-read")),
                    SourceTestStatement(read), SourceTestStatement(unselectedRead) } };
            var target = new BirClassDefinition {
                Name = owner.Name,
                Methods = reversed ? new[] { decoyMethod, selectedMethod } : new[] { selectedMethod, decoyMethod },
                Fields = reversed ? new[] { decoyField, selectedField } : new[] { selectedField, decoyField },
            };
            var root = new BirFileDeclaration { FileClass = "ForwarderConsumer", Methods = new[] { caller },
                Types = new IBirTypeDeclaration[] { target } };
            var transitions = new SourceAccessTestTransitions();
            ApplyAll([root], SourceTestReferences.Value, transitions, new());
            var first = SourceTestExpression(caller, 0) as BirNewBoundDelegate;
            var second = SourceTestExpression(caller, 1) as BirNewBoundDelegate;
            var load = SourceTestExpression(caller, 2) as BirByRefLoad;
            var selectedKey = first?.DeclarationId.OrDefault();
            var selectedEntry = transitions.Methods.SingleOrDefault(method => method.DeclarationId.OrDefault() == selectedKey);
            var correctCallbacks = first != null && second != null && first.DeclarationId.Value != second.DeclarationId.Value
                && selectedEntry != null && !selectedEntry.UnsafeTargetDeclarationId.IsPresent
                && selectedEntry.Attrs.Value.Single().NamedArgs.Value.Single().Value.Value
                    is BirAttributeLiteral { Value.Value: BirLiteral.TextLiteral { Value: "allocatedRead" } }
                && transitions.Methods.Any(method => method.UnsafeTargetDeclarationId.OrDefault() == "decoy-read");
            var correctField = load?.Elem.OrDefault() == integer
                && ReferenceEquals(SourceTestExpression(caller, 3), unselectedRead)
                && transitions.Methods.Any(method => method.Attrs.OrEmpty().Any(attribute => attribute.NamedArgs.OrEmpty().Any(argument =>
                    argument.Value.OrDefault() is BirAttributeLiteral { Value.Value: BirLiteral.TextLiteral { Value: "allocatedSlot" } })));
            RequireSourceAccess(correctCallbacks && correctField,
                $"selected forwarder used a spelling instead of declaration identity (callbacks={correctCallbacks}, field={correctField})");
        }

        // The two calls have the same owner spelling and signature but denote
        // different MethodDefs. In particular, the native call has no local ID.
        var objectType = new TypeNode.Fqn("System.Object");
        var nativeAssembly = typeof(object).Assembly.GetName().Name;
        BirNewBoundDelegate CloneMember() => new() {
            OwnerType = objectType, Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = objectType },
            Method = "MemberwiseClone", MemberVisibility = "protected", Sig = Array.Empty<TypeNode>(),
            FuncType = new TypeNode.Fn(false, objectType, Array.Empty<TypeNode>()),
        };
        var native = CloneMember();
        native.MemberRef = BirMemberReference.FromPhysical(new MemberRefNode(MemberRefNode.Kinds.Method,
            nativeAssembly, objectType, "MemberwiseClone", 0, objectType,
            MemberRefNode.Instance, Array.Empty<TypeNode>()));
        var local = CloneMember();
        local.DeclarationId = "local-clone";
        var localDeclaration = new BirFunctionDeclaration {
            Name = local.Method, DeclarationId = local.DeclarationId, Vis = "protected", Ret = objectType,
            Params = Array.Empty<BirParameter>(),
        };
        var namesake = new BirClassDefinition { Name = objectType.Name, Methods = new[] { localDeclaration } };
        var callSite = new BirFunctionDeclaration { Name = "bindBoth", Params = new[] { SourceParameter("target", objectType) },
            Body = new IBirStatement[] { SourceTestStatement(native), SourceTestStatement(local) } };
        var scope = new BirFileDeclaration { FileClass = "NamesakeConsumer", Methods = new[] { callSite },
            Types = new IBirTypeDeclaration[] { namesake } };
        var scopedTransitions = new SourceAccessTestTransitions();
        ApplyAll([scope], SourceTestReferences.Value, scopedTransitions, new());
        var firstForwarder = (BirNewBoundDelegate)SourceTestExpression(callSite, 0);
        var secondForwarder = (BirNewBoundDelegate)SourceTestExpression(callSite, 1);
        var nativeForwarder = scopedTransitions.Methods.Single(m => m.DeclarationId == firstForwarder.DeclarationId);
        var localForwarder = scopedTransitions.Methods.Single(m => m.DeclarationId == secondForwarder.DeclarationId);
        RequireSourceAccess(firstForwarder.DeclarationId != secondForwarder.DeclarationId
            && !nativeForwarder.UnsafeTargetDeclarationId.IsPresent
            && nativeForwarder.Params.Value[0].Type.Value is TypeNode.Fqn { Assembly: var assembly } && assembly == nativeAssembly
            && localForwarder.UnsafeTargetDeclarationId.OrDefault() == "local-clone"
            && localForwarder.Params.Value[0].Type.Value is TypeNode.Fqn { DeclarationAssembly: null },
            "a referenced MethodDef was replaced by the local namesake or reused its bridge");
    }

    static void SourceConstructorScopeSelfTest()
    {
        var tv = new TypeNode.Tv("type", 0);
        var derivedOwner = new TypeNode.Fqn("ConstructorDerived", new TypeNode[] { tv });
        var baseOwner = new TypeNode.Fqn("ConstructorBase", new TypeNode[] { tv });
        BirCallInstance Read(BirVariable alias) => new() { Target = BirInstanceTarget.Kotlin(baseOwner, "constructor-base-read"),
            Recv = OptionalField<IBirExpression>.Of(new BirLocal { Binding = alias.Binding }),
            Method = "read", Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(), Ret = tv };
        (BirConstructor Constructor, BirCallInstance Call) Constructor(bool delegatesBase)
        {
            var derived = SourceParameter("derived", derivedOwner);
            var alias = new BirVariable { Name = "alias", Type = derivedOwner,
                Init = OptionalField<IBirExpression>.Of(SourceLocal(derived)) };
            var call = Read(alias);
            var ctor = new BirConstructor { Params = new[] { derived }, PreStmts = new IBirStatement[] { alias }, Body = Array.Empty<IBirStatement>() };
            if (delegatesBase) ctor.BaseArgs = new IBirExpression[] { call };
            else ctor.ThisArgs = new IBirExpression[] { call };
            return (ctor, call);
        }
        var (first, baseRead) = Constructor(true);
        var (second, thisRead) = Constructor(false);
        var root = new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = "ConstructorBase", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
                Methods = new[] { new BirFunctionDeclaration { Name = "read", DeclarationId = "constructor-base-read",
                    Vis = "protected", Params = Array.Empty<BirParameter>(), Ret = tv } } },
            new BirClassDefinition { Name = "ConstructorDerived", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
                Base = baseOwner, Ctors = new[] { first, second } },
        } };
        var transitions = new SourceAccessTestTransitions();
        ApplyAll(new[] { root }, SourceTestReferences.Value, transitions, new());
        RequireSourceAccess(ReferenceEquals(first.BaseArgs.Value[0], baseRead) && ReferenceEquals(second.ThisArgs.Value[0], thisRead)
            && transitions.Methods.Count == 0 && transitions.Types.Count == 0, "constructor delegation lost preceding-local family scope");
    }

    static void SourceFieldAndConstructorSelfTest(bool genericCaller)
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var owner = new TypeNode.Fqn("Storage");
        var recv = new BirLocal { Binding = new BirLocalBinding(), Sty = owner };
        var assigned = new BirValueBlock { Stmts = Array.Empty<IBirStatement>(), Result = OptionalField<IBirExpression>.Of(new BirLocal { Binding = new BirLocalBinding() }) };
        var read = new BirFieldGet { OwnerType = owner, Name = "slot", Recv = OptionalField<IBirExpression>.Of(recv) };
        var writeRecv = new BirLocal { Binding = new BirLocalBinding(), Sty = owner };
        var write = new BirSetField { OwnerType = owner, Name = "slot", Recv = OptionalField<IBirExpression>.Of(writeRecv), Value = OptionalField<IBirExpression>.Of(assigned) };
        var ctorArgument = new BirLocal { Binding = new BirLocalBinding() };
        var otherParameter = new TypeNode.Fqn("kotlin.String");
        var construction = new BirNew { Type = owner, LocalCtorIndex = 1, ConstructorDeclarationId = "storage-ctor",
            MemberSignature = new TypeNode[] { otherParameter }, Args = new IBirExpression[] { ctorArgument } };
        var caller = new BirFunctionDeclaration { Name = "run", Body = new IBirStatement[] { SourceTestStatement(read), write, SourceTestStatement(construction) } };
        var field = new BirFieldDeclaration { Name = "slot", Type = integer, Vis = "private", Volatile = true };
        LocalFieldDefinitions.Select(read, field);
        LocalFieldDefinitions.Select(write, field);
        var storage = new BirClassDefinition { Name = "Storage", Fields = new[] { field }, Ctors = new[] {
            new BirConstructor { DeclarationId = "other-ctor", Vis = "private", Params = new[] { SourceParameter("value", otherParameter) } },
            new BirConstructor { DeclarationId = "storage-ctor", Vis = "private", Params = new[] { SourceParameter("value", integer) } } }, Methods = Array.Empty<BirFunctionDeclaration>() };
        var root = new BirFileDeclaration { FileClass = "StorageCaller", Methods = new[] { caller }, Types = new IBirTypeDeclaration[] { storage } };
        if (genericCaller)
        {
            root.Methods = Array.Empty<BirFunctionDeclaration>();
            root.Types = root.Types.Value.Append(new BirClassDefinition {
                Name = "GenericStorageCaller", TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { caller },
            }).ToArray();
        }
        var transitions = new SourceAccessTestTransitions();
        var sameConstructors = (BirClassDefinition)storage.DeepClone();
        sameConstructors.Fields = default;
        var duplicate = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { sameConstructors } };
        ApplyAll(new[] { root, duplicate }, SourceTestReferences.Value, transitions, new());
        var load = (BirByRefLoad)SourceTestExpression(caller, 0);
        var store = (BirByRefStore)SourceTestExpression(caller, 1);
        var made = (BirCallStatic)SourceTestExpression(caller, 2);
        var address = (BirCallStatic)load.Ptr.Value;
        var writeAddress = (BirCallStatic)store.Ptr.Value;
        RequireSourceAccess(load.Volatile.Value && store.Volatile.Value && ReferenceEquals(address.Args.Value[0], recv)
            && ReferenceEquals(writeAddress.Args.Value[0], writeRecv) && ReferenceEquals(store.Value.Value, assigned)
            && address.DeclarationId == writeAddress.DeclarationId
            && ReferenceEquals(made.Args.Value[0], ctorArgument), "volatile byref/constructor operands were not moved once");
        BirFunctionDeclaration Entry(BirCallStatic call)
        {
            if (!genericCaller) return transitions.Methods.Single(method => method.DeclarationId == call.DeclarationId);
            var holder = transitions.Types.Single(type => call.OwnerType.Value is TypeNode.Fqn { Args: null } owner
                && type.Name.Value == owner.Name);
            RequireSourceAccess(TypeParameterFrame.Count(holder) == 0, "nongeneric target acquired owner parameters");
            var wrapper = holder.Methods.Value.Single(method => method.DeclarationId == call.DeclarationId);
            var inner = (BirCallStatic)((BirReturn)wrapper.Body.Value.Single()).Value.Value;
            var accessor = holder.Methods.Value.Single(method => method.DeclarationId == inner.DeclarationId);
            RequireSourceAccess(wrapper.Ret.Value == accessor.Ret.Value && inner.Ret.Value == wrapper.Ret.Value
                && wrapper.UnsafeSignatureTargetDeclarationId.OrDefault() == accessor.UnsafeSignatureTargetDeclarationId.OrDefault()
                && wrapper.Params.Value.Select(p => p.Type.Value).SequenceEqual(accessor.Params.Value.Select(p => p.Type.Value)),
                "relocated access changed the wrapper's signature");
            return wrapper;
        }
        var fieldEntry = Entry(address);
        var ctorEntry = Entry(made);
        RequireSourceAccess((genericCaller ? transitions.Methods.Count == 0 && transitions.Types.Count == 2
                : transitions.Methods.Count == 2 && transitions.Types.Count == 0)
            && fieldEntry.NullableErasureOwnershipKnown.Value && fieldEntry.Ret.Value == new TypeNode.ByRef(integer)
            && ctorEntry.UnsafeSignatureTargetDeclarationId.Value == "storage-ctor"
            && ctorEntry.Params.Value.Single().Type.Value == integer
            && !ctorEntry.UnsafeTargetDeclarationId.IsPresent, "accessor identity, field address or birth count changed");
        var newClr = new BirNewClr { Type = owner, MemberSignature = OptionalField<TypeNode[]>.Null };
        var retained = new BirNew { Type = owner, MemberSignature = Array.Empty<TypeNode>(), MemberVisibility = "private" };
        caller.Body = new IBirStatement[] { SourceTestStatement(newClr), SourceTestStatement(retained) };
        DropFacts(new[] { root });
        RequireSourceAccess(newClr.MemberSignature.IsNull && retained.MemberSignature.HasValue && !retained.MemberVisibility.IsPresent,
            "reference-build fact dropping lost constructor signature presence");
    }

    internal static void SuperForwarderSelfTest()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var receiver = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Fqn("Child") };
        var call = new BirCallInstance { Super = true, Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("Base"), "base-read"),
            Method = "read", Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(), Ret = integer,
            Recv = OptionalField<IBirExpression>.Of(receiver) };
        var invoke = new BirFunctionDeclaration { Name = "invoke", Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(call) } } };
        var child = new BirClassDefinition { Name = "Child", Base = new TypeNode.Fqn("Base"), Methods = Array.Empty<BirFunctionDeclaration>() };
        var carrier = new BirClassDefinition { Name = "Carrier", NestedIn = "Child", Methods = new[] { invoke } };
        var root = new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = "Base", Methods = new[] { new BirFunctionDeclaration { Name = "read", DeclarationId = "base-read", Params = Array.Empty<BirParameter>(), Ret = integer } } }, child, carrier } };
        var transitions = new SourceAccessTestTransitions();
        ApplyAll(new[] { root }, SourceTestReferences.Value, transitions, new());
        var forwarder = child.Methods.Value.Single();
        var replacement = (BirCallInstance)((BirReturn)invoke.Body.Value[0]).Value.Value;
        var baseCall = (BirCallInstance)((BirReturn)forwarder.Body.Value[0]).Value.Value;
        RequireSourceAccess(!replacement.DeclarationId.IsPresent && replacement.Method.Value == forwarder.Name.Value
            && ReferenceEquals(replacement.Recv.Value, receiver) && baseCall.DeclarationId.Value == "base-read" && baseCall.Recv.Value is BirThis
            && ReferenceEquals(replacement.LocalMethodDefinition, forwarder.LocalMethodDefinition)
            && baseCall.LocalMethodDefinition != null && !ReferenceEquals(baseCall.LocalMethodDefinition, replacement.LocalMethodDefinition)
            && transitions.Methods.Single() == forwarder, "super forwarder confused physical and selected declaration identity");
        // A published inline occurrence must survive without the module-local link.
        var inline = new BirFunctionDeclaration { Name = "readBase", DeclarationId = "inline-read",
            Mods = new BirModifiers { Inline = true }, Params = Array.Empty<BirParameter>(), Ret = integer,
            Body = new IBirStatement[] { new BirReturn { Value = call with { Recv = new BirThis() } } } };
        child.Methods = new[] { inline };
        PrepareInlineSuper([root], SourceTestReferences.Value, new());
        var published = (BirCallInstance)((BirReturn)inline.Body.Value[0]).Value.Value;
        var entry = child.Methods.Value.Single(m => !ReferenceEquals(m, inline));
        DeclarationSelectionCustody.Publish(published, "inline super");
        var codec = ExecutableBirCodec.Codec;
        var decoded = (BirCallInstance)ExecutableBirCodec.ReadExpression(codec, ExecutableBirCodec.EncodeExpression(codec, published));
        RequireSourceAccess(ReferenceEquals(published.LocalMethodDefinition, entry.LocalMethodDefinition)
            && decoded.LocalMethodDefinition == null && decoded.DeclarationId.Value == entry.DeclarationId.Value
            && decoded.OwnerType.Value is TypeNode.Fqn { Name: "Child" }, "inline super lost its portable target");
        ScopedOpenSuperSignaturesSelfTest();
        // A DLL consumer cannot synthesize a generic access on runtimes
        // without generic UnsafeAccessor. The body stays on the authorized
        // class, while the call uses the operand's (not this's) instantiation.
        using var older = BuildSourceTestReferences(BirTargetRuntime.FromFrameworkMoniker(".NETCoreApp,Version=v8.0"));
        var typeSlot = new TypeNode.Tv("type", 0);
        var openBase = new TypeNode.Fqn("StorageBase") { Args = [typeSlot] };
        var storageBase = new BirClassDefinition {
            Name = openBase.Name, TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Fields = new[] { new BirFieldDeclaration { Name = "field", Type = typeSlot, Vis = "protected" } },
        };
        var actual = new TypeNode.Fqn("Child") { Args = [integer] };
        var other = receiver with { Sty = actual };
        var field = new BirFieldGet {
            OwnerType = openBase with { Args = [integer] }, Name = "field", MemberVisibility = "protected",
            MemberType = typeSlot, Ret = integer, Sty = integer, Recv = other,
        };
        var access = inline with {
            Vis = "protected", Body = new IBirStatement[] {
                SourceTestStatement(new BirByRefOf { Inner = field }),
            },
        };
        var generic = child with {
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Base = openBase, Methods = new[] { access },
        };
        PrepareInlineSuper([root with { Types = new IBirTypeDeclaration[] { storageBase, generic } }], older, new());
        var loan = (BirByRefLoad)((BirByRefOf)SourceTestExpression(access, 0)).Inner.Value;
        var read = (BirCallInstance)loan.Ptr.Value;
        var emitted = generic.Methods.Value.Single(m => !ReferenceEquals(m, access));
        RequireSourceAccess(ReferenceEquals(read.Recv.Value, other) && read.OwnerType.Value == actual
            && read.Ret.Value == new TypeNode.ByRef(integer) && emitted.Ret.Value == new TypeNode.ByRef(typeSlot)
            && emitted.Vis.Value == "public"
            && read.DeclarationId.Value == emitted.DeclarationId.Value, "lost the selected protected field application");
        read.Recv = new BirThis();
        DeclarationSelectionCustody.Publish(loan, "inline field address");
        var roundtripped = (BirByRefLoad)ExecutableBirCodec.ReadExpression(codec, ExecutableBirCodec.EncodeExpression(codec, loan));
        RequireSourceAccess(roundtripped.ReplayableFieldAddress.OrDefault()
            && ((BirCallInstance)roundtripped.Ptr.Value).DeclarationId.Value == emitted.DeclarationId.Value,
            "published field address lost its selected target or replay semantics");

        var open = new TypeNode.Fqn("Face");
        var exact = open with { Args = [integer] };
        child.Interfaces = new TypeNode[] { open with { Args = [new TypeNode.Fqn("kotlin.String")] }, exact };
        CollectSourceHosts([root], out var hosts);
        var context = new SourceAccessContext([root], hosts, SourceTestReferences.Value, transitions, new());
        RequireSourceAccess(SourceConstructedAncestor(hosts["Child"], exact, context) == exact,
            "super forwarder replaced a selected constructed interface with an earlier edge");
        try
        {
            SourceConstructedAncestor(hosts["Child"], open, context);
            throw new Exception("super forwarder selected an ambiguous application by traversal order");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("Multiple declaring applications")) { }
        try
        {
            SourceConstructedAncestor(hosts["Child"], open with { Args = [new TypeNode.Fqn("kotlin.Long")] }, context);
            throw new Exception("super forwarder accepted a conflicting closed application");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("Inconsistent declaring application")) { }
        Console.WriteLine("[super forwarder] self-test OK (owning receiver, selected base identity and distinct open CLR signatures)");
    }

    static void ScopedOpenSuperSignaturesSelfTest()
    {
        var text = new TypeNode.Fqn("System.String");
        var integer = new TypeNode.Fqn("System.Int32");
        var typeVariable = new TypeNode.Tv("type", 0);
        var open = new TypeNode.Fqn("NativeBase`1", new TypeNode[] { text });
        var external = open with { Assembly = "NativePublisher" };
        var lexical = new TypeNode.Fqn("LexicalReceiver");
        var receiver = new BirLocal { Binding = new BirLocalBinding(), Sty = lexical };
        BirCallInstance Select(TypeNode parameter) => new() {
            Super = true, Target = BirInstanceTarget.Lowered(external), Method = "Pick", Recv = receiver, Ret = integer,
            MemberSignature = new[] { parameter }, Sig = new TypeNode[] { text },
            Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding(), Sty = text } },
            MemberRef = BirMemberReference.FromPhysical(new MemberRefNode(MemberRefNode.Kinds.Method,
                external.Assembly, open, "Pick", 0, integer, "instance", new[] { parameter })),
        };
        var selections = new[] { Select(typeVariable), Select(text) };
        var use = new BirFunctionDeclaration { Name = "use", Body = selections.Select<BirCallInstance, IBirStatement>(SourceTestStatement).ToArray() };
        var declaration = new BirClassDefinition { Name = lexical.Name, Base = new TypeNode.Fqn("Intermediate"),
            Interfaces = new TypeNode[] { open }, Methods = Array.Empty<BirFunctionDeclaration>() };
        var root = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { declaration,
            new BirClassDefinition { Name = "Intermediate", Base = external },
            new BirInterfaceDefinition { Name = open.Name },
            new BirClassDefinition { Name = "Relocated", NestedIn = lexical.Name, Methods = new[] { use } },
        } };
        ApplyAll([root], SourceTestReferences.Value, new SourceAccessTestTransitions(), new());
        var forwards = declaration.Methods.Value.Select(method =>
            (BirCallInstance)((BirReturn)method.Body.Value.Single()).Value.Value).ToArray();
        RequireSourceAccess(forwards.Length == selections.Length && forwards.Zip(selections).All(pair =>
            pair.First.Super.Value && pair.First.OwnerType.Value == external
            && pair.First.MemberRef.Value.StructurallyEquals(pair.Second.MemberRef.Value))
            && selections.Select((selection, index) => (selection, call: (BirCallInstance)SourceTestExpression(use, index)))
                .All(pair => ReferenceEquals(pair.call.Recv.Value, receiver) && ReferenceEquals(pair.call.Args.Value, pair.selection.Args.Value)),
            "forwarders with the same applied signature must keep their distinct open CLR targets and original operands");
    }
}
