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
        var label = new BirLabel { Id = 2 };
        var jump = new BirGoto { Id = 2 };
        var external = new BirGoto { Id = 99 };
        var result = new BirValueBlock { Stmts = new IBirStatement[] { jump, external }, Result = OptionalField<IBirExpression>.Of(UnitConst()) };
        var declared = new BirValueBlock { Stmts = new IBirStatement[] { label }, Result = OptionalField<IBirExpression>.Of(UnitConst()) };
        engine.FreshenLabelsJoint(declared, result);
        if (label.Id.Value != 40 || jump.Id.Value != 40 || external.Id.Value != 99 || engine.Pass.NextLabelId != 41)
            throw new InvalidOperationException("Inline joint label hygiene changed an external branch or split its region map");

        var outer = new BirVariable { Name = "x", Type = integer };
        var capturedRead = new BirLocal { Name = "x", Sty = integer };
        var parameterRead = new BirLocal { Name = "x", Sty = integer };
        var nested = new BirInlineLambda {
            Params = new[] { new BirLambdaParameter { Name = "x", Type = integer } },
            Captures = new[] { new BirInlineCapture { Name = "free", Type = integer, Value = OptionalField<IBirExpression>.Of(capturedRead) } },
            Body = Array.Empty<IBirStatement>(), Result = OptionalField<IBirExpression>.Of(parameterRead),
        };
        var suspendRead = new BirLocal { Name = "x", Sty = integer };
        var constructionRead = new BirLocal { Name = "x", Sty = integer };
        var suspend = new BirNewSuspendLambda {
            Captures = new[] { new BirCaptureDescriptor { Name = "x", Type = integer } },
            Params = Array.Empty<BirLambdaParameter>(),
            Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(suspendRead) } },
            CapValues = new IBirExpression[] { constructionRead },
        };
        var region = new BirValueBlock {
            Stmts = new IBirStatement[] { outer, new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(nested) } },
            Result = OptionalField<IBirExpression>.Of(suspend),
        };
        PrefixLocalsJoint("clone$", region);
        if (outer.Name.Value != "clone$x" || parameterRead.Name.Value != "x" || capturedRead.Name.Value != "clone$x"
            || suspend.Captures.Value[0].Name.Value != "x" || suspendRead.Name.Value != "x" || constructionRead.Name.Value != "clone$x")
            throw new InvalidOperationException("Inline local hygiene crossed a capture's enclosing/body binding boundary");
        engine.RewriteLocalRefs(region, new Dictionary<string, IBirExpression> {
            ["clone$x"] = new BirLocal { Name = "actual" }, ["x"] = new BirLocal { Name = "unrelated" },
        });
        if (suspend.CapValues.Value[0] is not BirLocal { Name.Value: "actual" }
            || nested.Captures.Value[0].Value.Value is not BirLocal { Name.Value: "actual" }
            || suspend.Captures.Value[0].Name.Value != "x" || suspendRead.Name.Value != "x" || parameterRead.Name.Value != "x")
            throw new InvalidOperationException("Caller substitution rewrote a same-spelled inner binding");

        BirInlineLambda Carrier(string binding, string operand, IBirExpression body) => new() {
            Params = Array.Empty<BirLambdaParameter>(), Body = Array.Empty<IBirStatement>(),
            Captures = new[] { new BirInlineCapture { Name = binding, Type = integer, Value = new BirLocal { Name = operand } } },
            Result = OptionalField<IBirExpression>.Of(body),
        };
        var callee = Carrier("captured", "location", new BirLocal { Name = "captured" });
        var leaf = Carrier("innerCallback", "hostCallback", new BirFunctionInvoke {
            Recv = new BirLocal { Name = "innerCallback" }, Args = Array.Empty<IBirExpression>(),
        });
        // In a scoped carrier a local declaration can live in the Result block.
        // Its name collides with a separately allocated capture of the caller.
        var host = Carrier("hostCallback", "outerCallback", new BirValueBlock {
            Stmts = new IBirStatement[] { new BirVariable { Name = "captured", Type = integer } },
            Result = leaf,
        });
        engine.SpliceLambdaInvokes(host, new Dictionary<string, BirInlineLambda> { ["outerCallback"] = callee });
        if (host.Captures.Value is not [{ Name.Value: var forwardedName, Value.Value: BirLocal { Name.Value: "location" } }]
            || forwardedName == "captured"
            || leaf.Captures.Value is not [{ Name.Value: "captured", Value.Value: BirLocal { Name.Value: var input } }]
            || input != forwardedName || leaf.Result.Value is not BirValueBlock { Result.Value: BirLocal { Name.Value: "captured" } })
            throw new InvalidOperationException("Virtual lambda forwarding lost its selected capture across enclosing carriers");

        // The ref slot is created inside a capture operand; a nested method parameter is a different binding.
        var refType = new TypeNode.ByRef(integer);
        var address = new BirVariable { Name = "address", Type = refType };
        var valueSlot = new BirVariable { Name = "valueSlot", Type = integer };
        var load = new BirByRefLoad { Ptr = new BirLocal { Name = "address", Sty = refType }, Elem = integer };
        var store = new BirByRefStore { Ptr = new BirByRefOf { Inner = new BirLocal { Name = "valueSlot", Sty = integer } },
            Elem = integer, Value = load };
        var shadow = new BirLocal { Name = "address" };
        var helper = new BirLocalFunction { Decl = new BirFunctionDeclaration {
            Params = new[] { new BirParameter { Name = "address" } },
            Body = new IBirStatement[] { new BirReturn { Value = shadow } },
        } };
        var operand = new BirValueBlock { Stmts = new IBirStatement[] { address, valueSlot, helper }, Result = store };
        PrefixLocalsJoint("site$", new BirNewSuspendLambda { CapValues = new IBirExpression[] { operand },
            Captures = new[] { new BirCaptureDescriptor { Name = "result", Type = integer } } });
        if (address.Name.Value != "site$address" || load.Ptr.Value is not BirLocal { Name.Value: "site$address" }
            || store.Ptr.Value is not BirByRefOf { Inner.Value: BirLocal { Name.Value: "site$valueSlot" } }
            || shadow.Name.Value != "address")
            throw new InvalidOperationException("Local rebinding lost a capture operand, ref edge or helper parameter");
        engine.RewriteLocalRefs(store, new Dictionary<string, IBirExpression> {
            ["site$address"] = new BirLocal { Name = "callerAddress", Sty = refType },
            ["site$valueSlot"] = new BirLocal { Name = "callerValue", Sty = integer },
            ["callerAddress"] = new BirLocal { Name = "otherAddress", Sty = refType },
            ["callerValue"] = new BirLocal { Name = "otherValue", Sty = integer },
        });
        if (load.Ptr.Value is not BirLocal { Name.Value: "callerAddress", Sty.Value: TypeNode.ByRef }
            || store.Ptr.Value is not BirByRefOf { Inner.Value: BirLocal { Name.Value: "callerValue" } })
            throw new InvalidOperationException("Indirect load/store confused a read of the selected ref slot with the address of a value");

        var scopedBody = SourceScopeBinding.InlineBody(new IBirStatement[] {
            new BirSourcePoint { Scope = new BirSourceScope { Id = "lexical", Enter = true } },
            new BirVariable { Name = "source", Type = integer, SourceLocal = new BirSourceLocal {
                Id = "declaration", SourceName = "value", ScopeId = "lexical" } },
            new BirReturn { Value = OptionalField<IBirExpression>.Of(new BirLocal { Name = "source" }) },
            new BirSourcePoint { Scope = new BirSourceScope { Id = "lexical", Enter = false } },
        });
        var scopedReturn = engine.RouteReturns(scopedBody.Stmts.Value, false, integer, "debug$");
        if (scopedBody.SourceScope.OrDefault() != "lexical"
            || scopedReturn.Body is not [BirVariable { Name.Value: "source" }]
            || scopedReturn.Result is not BirLocal { Name.Value: "source" })
            throw new InvalidOperationException("Source scope binding added an inline result spill or lost its declaration slot");
        var hiddenTail = engine.RouteReturns(scopedBody.Stmts.Value.Append<IBirStatement>(new BirSourcePoint()).ToArray(),
            false, integer, "hidden$");
        if (hiddenTail.Body is not [BirVariable] || hiddenTail.Result is not BirLocal { Name.Value: "source" })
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
        var request = new InlineBoxRequest("storage", cell.Name, cell, integer, LocalFieldDefinitions.SharedCellStorage.Of(new FieldDefinitionIdentity(), SharedSyntheticSynthesis.CellConstructorId("Cell")),
            new() { captureSlot });
        var suspendCapture = new BirNewSuspendLambda {
            Captures = new[] { new BirCaptureDescriptor { Name = "storage", Type = cell, LocalFieldDefinition = captureSlot } },
            CapValues = new IBirExpression[] { new BirLocal { Name = "source" } },
        };
        var namesake = suspendCapture with {
            Captures = new[] { suspendCapture.Captures.Value[0] with { LocalFieldDefinition = new FieldDefinitionIdentity() } },
        };
        if (!MaterializedCaptureSources(suspendCapture.DeepClone(), request).SequenceEqual(new[] { "source" })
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
            var destination = new BirVariable {
                Name = "result", Type = integer,
                Init = OptionalField<IBirExpression>.Of(new BirLocal { Name = "__inl$value" }),
            };
            var initializerBody = makeBody(new IBirStatement[] {
                new BirVariable { Name = "__inl$value", Type = new TypeNode.Nullable(integer) }, destination,
            });
            var initializer = new BirValueBlock { Stmts = new[] { (IBirStatement)initializerBody } };
            normalizer.NormalizeImplicitNullableUnwrap(new BirFileDeclaration {
                Fields = new[] { new BirFieldDeclaration { Init = OptionalField<IBirExpression>.Of(initializer) } },
            });
            if (destination.Init.Value is not BirNullableValue { Elem.HasValue: true } unwrapped || unwrapped.Elem.Value != integer)
                throw new InvalidOperationException("Inline nullable normalization missed an initializer's " + ((BirGraphNode)initializerBody).Tag + " body");
        }
        Console.WriteLine("[typed inline hygiene] self-test OK (labels, captures, shadowing, return regions, TV roles, suspend cells, initializer bodies)");
    }
}
