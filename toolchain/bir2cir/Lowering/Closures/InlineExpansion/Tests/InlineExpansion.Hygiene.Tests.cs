using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class InlineExpansion
{
    internal static void SelfTestHygiene()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var file = new BirFileDeclaration { FileClass = "Facade", Methods = new[] {
            new BirFunctionDeclaration { Name = "helper", DeclarationId = "local", Static = true },
        } };
        var engine = new InlineExpansion(new InlinePassContext {
            File = file, References = null, Bodies = null,
            CompanionExtensions = null, NextSpliceIdentity = () => 1,
            AppLocalMethodIds = InlineSplice.CollectAppLocalMethodIds([file]), NextLabelId = 40,
        });
        var localOwner = new TypeNode.Fqn("Facade");
        var foreignOwner = localOwner with { KotlinAssembly = "OtherModule" };
        var local = new BirNewDelegate { Method = "other-spelling", CalleeOwner = localOwner, DeclarationId = "local" };
        var unrelated = local with { Method = "helper", DeclarationId = "other-id" };
        var foreign = unrelated with { CalleeOwner = foreignOwner };
        var sameId = foreign with { DeclarationId = "local" };
        var pending = local with { DeclarationId = "pending" };
        var linked = local with { MemberRef = new BirMemberReference {
            Kind = "method", Assembly = "OtherModule", DeclaringType = localOwner, Name = "helper",
            CallingConvention = "static", GenericArity = 0, ParameterTypes = Array.Empty<TypeNode>(), ReturnType = integer,
        } };
        engine.Pass.PendingHelpers.Add(new BirFunctionDeclaration { Name = "helper", DeclarationId = "pending", Static = true });
        if (engine.HasUnmaterializableNested(local) || engine.HasNonAppLocalDelegate(pending)
            || !engine.HasUnmaterializableNested(unrelated) || !engine.HasNonAppLocalDelegate(foreign)
            || !engine.HasUnmaterializableNested(sameId) || !engine.HasNonAppLocalDelegate(sameId)
            || engine.IsAppLocalDelegate(local with { CalleeOwner = localOwner with { ProducerRelative = true } })
            || engine.IsAppLocalDelegate(local with { CalleeOwner = localOwner with { Assembly = "OtherModule" } })
            || engine.IsAppLocalDelegate(linked))
            throw new InvalidOperationException("Inline delegate admission substituted a spelling match for the selected local declaration");
        engine.Pass.PendingHelpers.Clear();
        var capture = new BirCaptureDescriptor { Name = "receiver", Type = foreignOwner, Outer = true, SourceFieldId = "selected-receiver" };
        var selected = new BirFieldGet { Name = "renamed", Recv = new BirThis(), Outer = true, SourceFieldId = capture.SourceFieldId };
        var namesakeField = selected with { Name = capture.Name, SourceFieldId = "unrelated-receiver" };
        var unidentified = selected with { Name = capture.Name, SourceFieldId = default };
        var separateReceiver = selected with { Recv = new BirLocal { Binding = new BirLocalBinding() } };
        RebindSplicedOuterCaptures(new BirNewClosure {
            Captures = new IBirExpression[] { new BirThis() },
            SynthClass = new BirClosureDefinition {
                Fields = new[] { capture },
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = selected },
                    new BirExpressionStatement { Expr = namesakeField }, new BirExpressionStatement { Expr = unidentified },
                    new BirExpressionStatement { Expr = separateReceiver } },
            },
        });
        if (capture.Outer.IsPresent || selected.Outer.IsPresent || !namesakeField.Outer.OrDefault()
            || !unidentified.Outer.OrDefault() || !separateReceiver.Outer.OrDefault())
            throw new InvalidOperationException("Inline receiver rebinding used display spelling rather than selected capture storage");

        var label = new BirLabel { Id = 2 };
        var jump = new BirGoto { Id = 2 };
        var external = new BirGoto { Id = 99 };
        var result = new BirValueBlock { Stmts = new IBirStatement[] { jump, external }, Result = OptionalField<IBirExpression>.Of(UnitConst()) };
        var declared = new BirValueBlock { Stmts = new IBirStatement[] { label }, Result = OptionalField<IBirExpression>.Of(UnitConst()) };
        engine.FreshenLabelsJoint(declared, result);
        if (label.Id.Value != 40 || jump.Id.Value != 40 || external.Id.Value != 99 || engine.Pass.NextLabelId != 41)
            throw new InvalidOperationException("Inline joint label hygiene changed an external branch or split its region map");

        var outer = new BirVariable { Name = "x", Type = integer };
        var parameter = new BirLambdaParameter { Name = "x", Type = integer };
        var captureBinding = new BirLocalBinding();
        var free = new BirLocalBinding();
        BirLocal Read(BirLocalBinding key, TypeNode type = null) => new() {
            Binding = key, Sty = type == null ? default : OptionalField<TypeNode>.Of(type),
        };
        var nested = new BirInlineLambda {
            Params = new[] { parameter },
            Captures = new[] { new BirInlineCapture { Mode = "free", Binding = outer.Binding,
                Name = "x", Type = integer, Value = Read(outer.Binding.Value) } },
            Body = Array.Empty<IBirStatement>(), Result = Read(parameter.Binding.Value),
        };
        var suspend = new BirNewSuspendLambda {
            Captures = new[] { new BirCaptureDescriptor { Name = "x", Binding = captureBinding, Type = integer } },
            Params = Array.Empty<BirLambdaParameter>(),
            Body = new IBirStatement[] { new BirReturn { Value = Read(captureBinding) } },
            CapValues = new IBirExpression[] { Read(outer.Binding.Value) },
        };
        var original = new BirValueBlock {
            Stmts = new IBirStatement[] { outer, new BirExpressionStatement { Expr = nested },
                new BirExpressionStatement { Expr = Read(free) } },
            Result = suspend,
        };
        var region = ExecutableLocalBindings.Instantiate(original);
        var movedOuter = ((BirVariable)region.Stmts.Value[0]).Binding.Value;
        var movedNested = (BirInlineLambda)((BirExpressionStatement)region.Stmts.Value[1]).Expr.Value;
        var movedFree = (BirLocal)((BirExpressionStatement)region.Stmts.Value[2]).Expr.Value;
        var movedParameter = movedNested.Params.Value[0].Binding.Value;
        var movedSuspend = (BirNewSuspendLambda)region.Result.Value;
        var movedCapture = movedSuspend.Captures.Value[0].Binding.Value;
        var suspendBody = (BirLocal)((BirReturn)movedSuspend.Body.Value[0]).Value.Value;
        var copiedParameterRead = (BirLocal)movedNested.Result.Value;
        if (movedOuter == outer.Binding.Value || movedParameter == parameter.Binding.Value || movedCapture == captureBinding
            || movedFree.Binding.Value != free || movedNested.Captures.Value[0].Binding.Value != movedOuter
            || ((BirLocal)movedNested.Captures.Value[0].Value.Value).Binding.Value != movedOuter
            || ((BirLocal)movedSuspend.CapValues.Value[0]).Binding.Value != movedOuter
            || copiedParameterRead.Binding.Value != movedParameter || suspendBody.Binding.Value != movedCapture
            || !ExecutableLocalBindings.AlphaEquivalent(original, region))
            throw new InvalidOperationException("Executable instantiation did not copy owned locals and preserve free uses");
        movedFree.Binding = new BirLocalBinding();
        if (ExecutableLocalBindings.AlphaEquivalent(original, region))
            throw new InvalidOperationException("Alpha comparison accepted a different free binding");
        movedFree.Binding = free;
        var actual = new BirLocalBinding();
        engine.RewriteLocalRefs(region, new Dictionary<BirLocalBinding, IBirExpression> {
            [movedOuter] = Read(actual), [movedParameter] = Read(new BirLocalBinding()),
        });
        if (((BirLocal)movedSuspend.CapValues.Value[0]).Binding.Value != actual
            || ((BirLocal)movedNested.Captures.Value[0].Value.Value).Binding.Value != actual
            || movedNested.Captures.Value[0].Binding.Value != movedOuter
            || suspendBody.Binding.Value != movedCapture || copiedParameterRead.Binding.Value != movedParameter)
            throw new InvalidOperationException("Caller substitution rewrote the body of a deferred construction");

        BirInlineLambda Carrier(BirLocalBinding binding, BirLocalBinding operand, IBirExpression body) => new() {
            Params = Array.Empty<BirLambdaParameter>(), Body = Array.Empty<IBirStatement>(),
            Captures = new[] { new BirInlineCapture { Mode = "binding", Binding = binding,
                Name = "captured", Type = integer, Value = Read(operand) } },
            Result = OptionalField<IBirExpression>.Of(body),
        };
        var captured = new BirLocalBinding();
        var location = new BirLocalBinding();
        var caller = new BirLocalBinding();
        var hostFormal = new BirLocalBinding();
        var leafFormal = new BirLocalBinding();
        var callee = Carrier(captured, location, Read(captured));
        var leaf = Carrier(leafFormal, hostFormal, new BirFunctionInvoke {
            Recv = Read(leafFormal), Args = Array.Empty<IBirExpression>(),
        });
        // A local with the capture's display name must not shadow either edge.
        var shadowLocal = new BirVariable { Name = "captured", Type = integer };
        var host = Carrier(hostFormal, caller, new BirValueBlock {
            Stmts = new IBirStatement[] { shadowLocal }, Result = leaf,
        });
        engine.SpliceLambdaInvokes(host, new Dictionary<BirLocalBinding, BirInlineLambda> { [caller] = callee });
        if (host.Captures.Value is not [{ Binding.Value: var forwarded, Value.Value: BirLocal hostValue }]
            || hostValue.Binding.Value != location || forwarded == shadowLocal.Binding.Value || forwarded == captured
            || leaf.Captures.Value is not [{ Binding.Value: var leafBinding, Value.Value: BirLocal leafInput }]
            || leafInput.Binding.Value != forwarded || leafBinding == forwarded
            || leaf.Result.Value is not BirValueBlock { Result.Value: BirLocal leafRead } || leafRead.Binding.Value != leafBinding)
            throw new InvalidOperationException("Virtual lambda forwarding lost an explicitly selected capture");

        // Ref reads reach their selected declaration once, without turning a
        // borrowed pointer into the address of that pointer's own variable.
        var refType = new TypeNode.ByRef(integer);
        var address = new BirVariable { Name = "address", Type = refType };
        var valueSlot = new BirVariable { Name = "valueSlot", Type = integer };
        var load = new BirByRefLoad { Ptr = Read(address.Binding.Value, refType), Elem = integer };
        var store = new BirByRefStore { Ptr = new BirByRefOf { Inner = Read(valueSlot.Binding.Value, integer) },
            Elem = integer, Value = load };
        var shadow = new BirParameter { Name = "address" };
        var helperRead = Read(shadow.Binding.Value);
        var helper = new BirLocalFunction { Decl = new BirFunctionDeclaration {
            Params = new[] { shadow }, Body = new IBirStatement[] { new BirReturn { Value = helperRead } },
        } };
        var operand = new BirValueBlock { Stmts = new IBirStatement[] { address, valueSlot, helper }, Result = store };
        var originalAddress = address.Binding;
        var originalValue = valueSlot.Binding;
        var originalShadow = shadow.Binding;
        ExecutableLocalBindings.Freshen(operand);
        if (address.Binding == originalAddress || valueSlot.Binding == originalValue || shadow.Binding == originalShadow
            || ((BirLocal)load.Ptr.Value).Binding != address.Binding || helperRead.Binding != shadow.Binding
            || ((BirLocal)((BirByRefOf)store.Ptr.Value).Inner.Value).Binding != valueSlot.Binding)
            throw new InvalidOperationException("Local instantiation lost a capture operand, ref edge or helper parameter");
        var callerAddress = new BirLocalBinding();
        var callerValue = new BirLocalBinding();
        engine.RewriteLocalRefs(store, new Dictionary<BirLocalBinding, IBirExpression> {
            [address.Binding.Value] = Read(callerAddress, refType),
            [valueSlot.Binding.Value] = Read(callerValue, integer),
            [callerAddress] = Read(new BirLocalBinding(), refType),
            [callerValue] = Read(new BirLocalBinding(), integer),
        });
        if (load.Ptr.Value is not BirLocal { Sty.Value: TypeNode.ByRef } selectedPointer || selectedPointer.Binding.Value != callerAddress
            || store.Ptr.Value is not BirByRefOf { Inner.Value: BirLocal selectedLocation } || selectedLocation.Binding.Value != callerValue)
            throw new InvalidOperationException("Indirect load/store confused a ref read with the address of a value");

        var source = new BirVariable { Name = "source", Type = integer, SourceLocal = new BirSourceLocal {
            Id = "declaration", SourceName = "value", ScopeId = "lexical" } };
        var scopedBody = SourceScopeBinding.InlineBody(new IBirStatement[] {
            new BirSourcePoint { Scope = new BirSourceScope { Id = "lexical", Enter = true } },
            source, new BirReturn { Value = Read(source.Binding.Value) },
            new BirSourcePoint { Scope = new BirSourceScope { Id = "lexical", Enter = false } },
        });
        var scopedReturn = engine.RouteReturns(scopedBody.Stmts.Value, false, integer, "debug$");
        if (scopedBody.SourceScope.OrDefault() != "lexical"
            || scopedReturn.Body is not [BirVariable { Name.Value: "source" }]
            || scopedReturn.Result is not BirLocal scopedRead || scopedRead.Binding != source.Binding)
            throw new InvalidOperationException("Source scope binding added an inline result spill or lost its declaration slot");
        var hiddenTail = engine.RouteReturns(scopedBody.Stmts.Value.Append<IBirStatement>(new BirSourcePoint()).ToArray(),
            false, integer, "hidden$");
        if (hiddenTail.Body is not [BirVariable] || hiddenTail.Result is not BirLocal hiddenRead || hiddenRead.Binding != source.Binding)
            throw new InvalidOperationException("A stripped source-provenance boundary added an inline return spill");

        var transfer = new BirReturnExpression { Value = OptionalField<IBirExpression>.Of(new BirConstant {
            Type = integer, Value = new BirLiteral.IntegerLiteral(7),
        }) };
        var branch = new BirValueBlock { Result = OptionalField<IBirExpression>.Of(transfer) };
        var routed = engine.RouteReturns(new IBirStatement[] {
            new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(branch) },
            new BirReturn { Value = OptionalField<IBirExpression>.Of(new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(8) }) },
        }, false, integer, "r$");
        if (branch.Stmts.IsPresent || branch.Result.Value is not BirValueBlock expressionTransfer
            || expressionTransfer.Stmts.Value is not [BirSetLocal, BirGoto]
            || routed.Body is not [BirVariable, BirExpressionStatement, BirSetLocal, BirGoto, BirLabel]
            || ((BirGoto)expressionTransfer.Stmts.Value[1]).Id.Value != ((BirLabel)routed.Body[^1]).Id.Value)
            throw new InvalidOperationException("Inline return routing lost expression ownership, vector expansion or absent statement facts");

        var call = new BirCallStatic {
            Sig = new TypeNode[] { new TypeNode.Tv("method", 9) },
            ResolvedMemberReturn = new TypeNode.Tv("method", 10),
            TypeArgs = new TypeNode[] { new TypeNode.Tv("method", 2) }, Ret = new TypeNode.Tv("method", 3),
        };
        var signature = call.Sig.Value;
        var keys = new SortedSet<(string scope, int i)>();
        CollectTvKeys(call, keys);
        if (!keys.SetEquals(new[] { ("method", 2), ("method", 3) }) || !ReferenceEquals(signature, call.Sig.Value))
            throw new InvalidOperationException("Inline caller TV collection entered foreign descriptors or mutated their vector identity");
        RenumberTvs(call, new Dictionary<(string, int), int> { [("method", 2)] = 0, [("method", 3)] = 1 }, true);
        if (call.TypeArgs.Value[0] != new TypeNode.Tv("type", 0) || call.Ret.Value != new TypeNode.Tv("type", 1)
            || call.ResolvedMemberReturn.Value != new TypeNode.Tv("method", 10) || call.Sig.Value[0] != new TypeNode.Tv("method", 9))
            throw new InvalidOperationException("Inline caller TV remap changed a selected declaration's independent frame");

        var samType = new TypeNode.Fqn("OwnedSam");
        var foreignType = samType with { KotlinAssembly = "ForeignProducer" };
        var operandTypes = new BirCallStatic { TypeArgs = new TypeNode[] { samType, foreignType } };
        var ownedSam = new BirNewSam { SamType = samType, SynthClass = new BirClassDefinition {
            Name = samType.Name, SemanticOwner = "SourceClass",
        } };
        var ownedClosure = new BirNewClosure { ClosureType = new TypeNode.Fqn("OwnedClosure"), SynthClass = new BirClosureDefinition {
            Name = "OwnedClosure", SemanticOwner = "SourceClass", Body = new IBirStatement[] { new BirReturn { Value = ownedSam } },
        } };
        var detached = new BirValueBlock { Stmts = new IBirStatement[] { new BirExpressionStatement { Expr = operandTypes } }, Result = ownedClosure };
        FreshenOwnedSyntheticTypes(detached, "$copy");
        if (ownedClosure.ClosureType.Value is not TypeNode.Fqn { Name: "OwnedClosure$copy" }
            || ownedClosure.SynthClass.Value is not { Name.Value: "OwnedClosure$copy", SemanticOwner.Value: "SourceClass" }
            || ownedSam.SamType.Value is not TypeNode.Fqn { Name: "OwnedSam$copy" }
            || ownedSam.SynthClass.Value is not { Name.Value: "OwnedSam$copy", SemanticOwner.Value: "SourceClass" }
            || operandTypes.TypeArgs.Value[0] != ownedSam.SamType.Value || operandTypes.TypeArgs.Value[1] != foreignType)
            throw new InvalidOperationException("Synthetic clone did not freshen the owned definitions and only their local uses");

        var cell = new TypeNode.Fqn("Cell");
        var captureSlot = new FieldDefinitionIdentity();
        var request = new InlineBoxRequest(source.Binding.Value, cell, integer,
            LocalFieldDefinitions.SharedCellStorage.Of(new FieldDefinitionIdentity(), SharedSyntheticSynthesis.CellConstructorId("Cell")),
            new() { captureSlot });
        var suspendCapture = new BirNewSuspendLambda {
            Captures = new[] { new BirCaptureDescriptor { Name = "storage", Binding = new BirLocalBinding(),
                Type = cell, LocalFieldDefinition = captureSlot } },
            CapValues = new IBirExpression[] { Read(source.Binding.Value) },
        };
        var namesake = suspendCapture with {
            Captures = new[] { suspendCapture.Captures.Value[0] with { LocalFieldDefinition = new FieldDefinitionIdentity() } },
        };
        if (!MaterializedCaptureSources(suspendCapture.DeepClone(), request).SequenceEqual(new[] { source.Binding.Value })
            || MaterializedCaptureSources(namesake, request).Any())
            throw new InvalidOperationException("Inline boxing did not follow the selected suspend capture occurrence");
        suspendCapture.CapValues = new IBirExpression[] { new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(1) } };
        if (MaterializedCaptureSources(suspendCapture, request).Any())
            throw new InvalidOperationException("Inline boxing inferred a source for a non-local explicit operand");

        var normalizer = new InlineExpansion(new InlinePassContext {
            File = new BirFileDeclaration(), References = ReferenceMetadataIndex.Build(Array.Empty<string>()),
            Bodies = null, CompanionExtensions = null,
            NextSpliceIdentity = () => 1, AppLocalMethodIds = new(StringComparer.Ordinal),
        });
        foreach (var makeBody in new Func<IBirStatement[], BirGraphValue>[] {
            body => new BirBlock { Body = body }, body => new BirForArray { Body = body },
            body => new BirForIn { Body = body }, body => new BirFor { Body = body },
            body => new BirForRange { Body = body }, body => new BirWhile { Body = body },
        })
        {
            var spliced = normalizer.Spliced(new BirVariable { Name = "value", Type = new TypeNode.Nullable(integer) });
            var notSpliced = new BirVariable { Name = "__inl$value", Type = new TypeNode.Nullable(integer) };
            var destination = new BirVariable { Name = "result", Type = integer, Init = Read(spliced.Binding.Value) };
            var unchanged = new BirVariable { Name = "result", Type = integer, Init = Read(notSpliced.Binding.Value) };
            var initializerBody = makeBody(new IBirStatement[] { spliced, notSpliced, destination, unchanged });
            var initializer = new BirValueBlock { Stmts = new[] { (IBirStatement)initializerBody } };
            normalizer.NormalizeImplicitNullableUnwrap(new BirFileDeclaration {
                Fields = new[] { new BirFieldDeclaration { Init = OptionalField<IBirExpression>.Of(initializer) } },
            });
            if (destination.Init.Value is not BirNullableValue { Elem.HasValue: true } unwrapped || unwrapped.Elem.Value != integer
                || unchanged.Init.Value is not BirLocal unchangedRead || unchangedRead.Binding != notSpliced.Binding)
                throw new InvalidOperationException("Inline nullable normalization missed an initializer's " + ((BirGraphNode)initializerBody).Tag + " body");
        }
        Console.WriteLine("[typed inline hygiene] self-test OK (labels, captures, shadowing, return regions, TV roles, suspend cells, initializer bodies)");
    }
}
