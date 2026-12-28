using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClosureSynthesis
{
    internal static void TypedMaterializedSelfTest()
    {
        var text = new TypeNode.Fqn("System.String");
        var unit = new TypeNode.Fqn("kotlin.Unit");
        var lexical = new TypeNode.Tv("method", 2);
        var parameterFacts = new BirParameter {
            Name = "p", Type = lexical, Outer = true, Mods = new BirModifiers(),
            Default = new BirDefaultParameter { Idx = 0 },
            DefaultBir = new BirDefaultBody { Index = 0, Body = new BirDefaultParameter { Idx = 0 } },
            CtxFnType = 1, SharedCellType = text,
            Attrs = new[] { new BirAttribute { Attr = new TypeNode.Fqn("Probe.Attribute") } },
            SuspendFnTypePre = text, FunctionSignatureType = unit, KotlinType = lexical,
            NullableGeneric = new TypeNode.Nullable(lexical), NullableFlags = new[] { 2 },
            NominalParameterSignatureIdentity = text, GenericParameterSignatureBounds = new TypeNode[] { text },
        };
        if (!parameterFacts.StructurallyEquals(ToParameter(ToLambdaParameter(parameterFacts))))
            throw new InvalidOperationException("Typed closure parameter conversion lost declaration or representation facts");
        BirNewClosure Closure(string name) => new() {
            ClosureType = new TypeNode.Fqn(name), Method = "invoke", Captures = Array.Empty<IBirExpression>(),
            FuncType = new TypeNode.Fn(false, unit, Array.Empty<TypeNode>()),
            SynthClass = new BirClosureDefinition {
                Name = name, Fields = Array.Empty<BirCaptureDescriptor>(), Params = Array.Empty<BirLambdaParameter>(),
                Ret = unit, Body = Array.Empty<IBirStatement>(),
            },
        };
        var capture = Closure("TypedMaterialized.Capture");
        var inner = Closure("TypedMaterialized.Inner");
        IBirStatement[] ReadSlot(string first, string second, bool readFirst)
        {
            var left = new BirVariable { Name = first, Type = text };
            var right = new BirVariable { Name = second, Type = text };
            var iterator = new BirVariable { Name = "cursor:" + first, Type = text, Init = new BirLocal { Binding = left.Binding } };
            return [
                left,
                right,
                new BirExpressionStatement { Expr = new BirLocal { Binding = (readFirst ? left : right).Binding } },
                new BirForIn {
                    Label = "target:" + first, Iterator = iterator,
                    HasNext = new BirLocal { Binding = iterator.Binding }, Next = new BirLocal { Binding = iterator.Binding },
                    Var = "item:" + second, Elem = text,
                    Body = new IBirStatement[] { new BirBreak { Label = "target:" + first } },
                },
            ];
        }
        inner.SynthClass.Value.Body = ReadSlot("a", "b", true);
        var outer = Closure("TypedMaterialized.Outer");
        outer.Captures = new IBirExpression[] { capture };
        outer.TypeArgs = new TypeNode[] { lexical, lexical };
        var source = outer.SynthClass.Value;
        source.TypeParams = new[] { new BirTypeParameter { Name = "T" }, new BirTypeParameter { Name = "Duplicate" } };
        source.SemanticOwner = "TypedMaterialized.Owner";
        source.OuterTypeParamCount = 1;
        source.OuterTypeParamOffset = 1;
        source.Fields = new[] { new BirCaptureDescriptor { Name = "captured", Type = lexical, Outer = true, SourceFieldId = "capture-id" } };
        var read = new BirFieldGet { Name = "captured", Recv = new BirThis(), SourceFieldId = "capture-id",
            OwnerType = new TypeNode.Fqn(source.Name.Value, [lexical]) };
        var referenced = new BirCallStatic { Method = "selected", Ret = lexical, Sig = new TypeNode[] { lexical } };
        source.Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = inner },
            new BirExpressionStatement { Expr = read },
            new BirExpressionStatement { Expr = referenced },
        };
        var statement = new BirExpressionStatement { Expr = outer };
        var method = new BirFunctionDeclaration {
            Name = "source", Body = new IBirStatement[] { statement },
            Pos = new BirDeclarationPosition { F = "/source/TypedMaterialized.kt", L = 17 },
        };
        var file = new BirFileDeclaration {
            FileClass = "TypedMaterialized.Owner", Methods = new[] { method }, Types = Array.Empty<IBirTypeDeclaration>(),
        };
        var roots = new[] { new MaterializedOccurrence(new BirGraphSlot(() => (BirGraphValue)statement.Expr.Value,
            value => statement.Expr = OptionalField<IBirExpression>.Of((IBirExpression)value)), ContextFor(method, new CaptureContext("<file>", null, null))) };
        var duplicate = (BirNewClosure)outer.DeepClone();
        var copiedInner = (BirNewClosure)((BirExpressionStatement)duplicate.SynthClass.Value.Body.Value[0]).Expr.Value;
        copiedInner.SynthClass.Value.Body = ReadSlot("x", "y", true);
        var origins = new HostedDefinitionOrigins();
        origins.ReadInput(file);
        var result = ApplyMaterialized(file, roots, null, origins: origins);
        if (!result.AppendedTypes.Select(type => type.Name.Value).SequenceEqual(new[] {
                "TypedMaterialized.Capture", "TypedMaterialized.Inner", "TypedMaterialized.Outer" })
            || !ReferenceEquals(statement.Expr.Value, outer) || outer.SynthClass.IsPresent || inner.SynthClass.IsPresent
            || !ReferenceEquals(file.Methods.Value[0], method)
            || !ReferenceEquals(file.Types.Value[^1], result.AppendedTypes[^1]))
            throw new InvalidOperationException("Typed materialized closures lost bottom-up ordering or owning occurrence identity");
        var declaration = result.AppendedTypes[^1];
        var dense = new TypeNode.Tv("type", 0);
        var invoke = declaration.Methods.Value.Single();
        var stamped = (BirFieldGet)((BirExpressionStatement)invoke.Body.Value[1]).Expr.Value;
        var formal = (BirCallStatic)((BirExpressionStatement)invoke.Body.Value[2]).Expr.Value;
        var assignment = (BirSetField)declaration.Ctors.Value.Single().Body.Value.Single();
        var fieldIdentity = declaration.Fields.Value.Single().LocalFieldDefinition;
        if (declaration.Fields.Value.Single().Type.Value != dense || stamped.Sty.Value != dense || !stamped.Outer.Value
            || formal.Ret.Value != dense || formal.Sig.Value.Single() != lexical
            || !assignment.Outer.Value || !((BirLocal)assignment.Value.Value).Outer.Value
            || ((BirLocal)assignment.Value.Value).Binding.Value != declaration.Ctors.Value.Single().Params.Value.Single().Binding.Value
            || assignment.OwnerType.OrDefault() is not TypeNode.Fqn { Name: "TypedMaterialized.Outer", Args: [var capturedParameter, var repeatedParameter] }
            || capturedParameter != dense || repeatedParameter != new TypeNode.Tv("type", 1)
            || stamped.OwnerType.Value != assignment.OwnerType.Value
            || fieldIdentity == null || stamped.LocalFieldDefinition != fieldIdentity || assignment.LocalFieldDefinition != fieldIdentity
            || declaration.OuterTypeParamOffset.Value != 1 || declaration.SemanticOwner.Value != "TypedMaterialized.Owner"
            || outer.TypeArgs.Value[0] != lexical || read.Sty.IsPresent
            || ReferenceEquals(declaration.Fields.Value.Single().Type.Value, source.Fields.Value.Single().Type.Value)
            || result.Provenance[0].Ingredients is not BirClosureDefinition snapshot
            || ((BirNewClosure)((BirExpressionStatement)snapshot.Body.Value[0]).Expr.Value).SynthClass.IsPresent != true)
            throw new InvalidOperationException("Typed closure synthesis lost generic ownership, capture stamps or independent provenance");

        var duplicateStatement = new BirExpressionStatement { Expr = duplicate };
        var duplicateResult = ApplyMaterialized(file, new[] { new MaterializedOccurrence(
            new BirGraphSlot(() => (BirGraphValue)duplicateStatement.Expr.Value,
                value => duplicateStatement.Expr = OptionalField<IBirExpression>.Of((IBirExpression)value)), roots[0].Context) }, null);
        var selected = RuntimeMethodDefinitions.IdentityOf(declaration.Methods.Value.Single());
        if (duplicateResult.AppendedTypes.Count != 0 || duplicate.SynthClass.IsPresent
            || !ReferenceEquals(outer.LocalMethodDefinition, selected) || !ReferenceEquals(duplicate.LocalMethodDefinition, selected))
            throw new InvalidOperationException("Duplicate closure occurrence did not retain the admitted invoke declaration");

        var conflict = Closure("TypedMaterialized.Inner");
        conflict.SynthClass.Value.Body = ReadSlot("x", "y", false);
        statement.Expr = conflict;
        try
        {
            ApplyMaterialized(file, roots, null);
            throw new InvalidOperationException("A different closure body reused an admitted invoke declaration");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("conflicting type declarations")) { }
        statement.Expr = outer;

        var liveCapture = new BirParameter { Type = lexical };
        IBirExpression[] liveCaptures = [new BirLocal { Binding = liveCapture.Binding }];
        var link = new BirExpressionStatement { Expr = outer with { Captures = liveCaptures } };
        var final = new BirFileDeclaration { Types = file.Types, Methods = new[] { new BirFunctionDeclaration {
            Params = new[] { liveCapture }, Body = new IBirStatement[] { link },
        } } };
        LowerClosureConstructions(new[] { final });
        if (link.Expr.Value is not BirNewBoundDelegate { Recv.Value: BirNew allocation } bound
            || !ReferenceEquals(bound.LocalMethodDefinition, selected) || bound.Virtual.Value
            || allocation.LocalCtorIndex.Value != 0 || !ReferenceEquals(allocation.Args.Value, liveCaptures)
            || allocation.ArgTypes.Value.Single() != lexical
            || bound.CalleeOwner.Value != allocation.Type.Value
            || allocation.Type.Value is not TypeNode.Fqn { Args: [var first, var second] }
            || first != lexical || second != lexical)
            throw new InvalidOperationException("Final closure linkage did not preserve the selected target, frame and live captures");
        if (invoke.Body.Value[0] is not BirExpressionStatement { Expr.Value: BirNewBoundDelegate innerLink }
            || !ReferenceEquals(innerLink.LocalMethodDefinition, result.AppendedTypes[1].ClosureInvokeDefinition))
            throw new InvalidOperationException("Preparing an outer closure dropped its nested closure's selected invoke");
        CheckProjectedClosureOrigins(declaration, origins);

        foreach (var materialized in new[] { false, true })
        {
            var scalar = new TypeNode.Tv("type", 0);
            BirNewClosure Generic(string name, bool native)
            {
                var value = Closure(name);
                value.FuncType = new TypeNode.Fn(false, lexical, Array.Empty<TypeNode>());
                value.TypeArgs = new TypeNode[] { lexical };
                value.SynthClass.Value.Ret = lexical;
                value.SynthClass.Value.TypeParams = new[] { new BirTypeParameter { Name = "T" } };
                if (native) value.DotktDelegateSlot = new TypeNode.Fqn("ExactDelegate");
                return value;
            }
            var ordinary = Generic("ScalarClosure", false);
            var native = Generic("NativeClosure", true);
            var expressions = new IBirStatement[] { new BirExpressionStatement { Expr = ordinary }, new BirExpressionStatement { Expr = native } };
            var container = new BirFunctionDeclaration { Name = "generic", Body = expressions };
            var scalarFile = new BirFileDeclaration { Methods = new[] { container }, Types = Array.Empty<IBirTypeDeclaration>() };
            var projected = 0;
            void Project(BirFunctionDeclaration actual, NullableRepresentationFrame frame)
            {
                if (actual.Ret.Value != scalar) throw new InvalidOperationException("Scalar closure projection lost its prepared frame");
                actual.RetKotlinType = actual.Ret;
                actual.Ret = new TypeNode.Fqn("object");
                projected++;
            }
            if (materialized)
                ApplyMaterialized(scalarFile, new[] { new MaterializedOccurrence(new BirGraphSlot(() => container,
                    value => throw new InvalidOperationException("Unexpected declaration replacement")), roots[0].Context) }, null, Project);
            else Apply(scalarFile, null, Project);
            if (projected != 1 || scalarFile.Types.Value[0].Methods.Value[0].Ret.Value != new TypeNode.Fqn("object")
                || scalarFile.Types.Value[0].Methods.Value[0].RetKotlinType.Value != scalar
                || scalarFile.Types.Value[1].Methods.Value[0].Ret.Value != scalar
                || scalarFile.Types.Value[1].Methods.Value[0].RetKotlinType.IsPresent)
                throw new InvalidOperationException("Ordinary closure scalar results must project before use flow; native slots remain exact");
        }

        var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        try
        {
            TypedFileSelfTest(refs);
            var target = new TypeNode.Fqn("System.Action");
            var sam = new BirNewSam {
                SamType = new TypeNode.Fqn("TypedMaterialized.Delegate"), Captures = Array.Empty<IBirExpression>(),
                SynthClass = new BirClassDefinition {
                    Name = "TypedMaterialized.Delegate", Fields = Array.Empty<BirFieldDeclaration>(),
                    Interfaces = new TypeNode[] { target }, Methods = new[] { new BirFunctionDeclaration {
                        Name = "Invoke", Params = Array.Empty<BirParameter>(), Ret = unit, Body = Array.Empty<IBirStatement>(),
                    } },
                },
            };
            var conversion = new BirSamConversion { Type = target, E = sam };
            var samStatement = new BirExpressionStatement { Expr = conversion };
            var samResult = ApplyMaterialized(file, new[] { new MaterializedOccurrence(
                new BirGraphSlot(() => (BirGraphValue)samStatement.Expr.Value,
                    value => samStatement.Expr = OptionalField<IBirExpression>.Of((IBirExpression)value)), roots[0].Context) }, refs);
            // A nonliteral samConvert remains explicit, while its SAM operand
            // becomes a closure and carries the exact projected delegate slot.
            if (!ReferenceEquals(samStatement.Expr.Value, conversion)
                || conversion.E.Value is not BirNewClosure normalized || normalized.DotktDelegateSlot.Value != target
                || normalized.FuncType.Value is not TypeNode.Fn { Ret: TypeNode.Fqn { Name: "kotlin.Unit" } }
                || samResult.Provenance.Single().Ingredients is not BirClosureDefinition)
                throw new InvalidOperationException("Typed CLR SAM normalization lost its explicit conversion or closure-shaped provenance");
            var literal = Closure("TypedMaterialized.Literal");
            var literalStatement = new BirExpressionStatement { Expr = new BirSamConversion { Type = target, E = literal } };
            ApplyMaterialized(file, new[] { new MaterializedOccurrence(
                new BirGraphSlot(() => (BirGraphValue)literalStatement.Expr.Value,
                    value => literalStatement.Expr = OptionalField<IBirExpression>.Of((IBirExpression)value)), roots[0].Context) }, refs);
            if (!ReferenceEquals(literalStatement.Expr.Value, literal) || literal.DotktDelegateSlot.Value != target
                || !ClrMemberResolution.MarkDelegateSlot(literal, text, refs, new HashSet<string>()))
                throw new InvalidOperationException("Typed delegate marking lost literal retargeting or an existing slot");
            var replacementTarget = new TypeNode.Fqn("System.Func`1", new TypeNode[] { text });
            ClrMemberResolution.MarkDelegateSlot(literal, replacementTarget, refs, new HashSet<string>());
            if (literal.DotktDelegateSlot.Value != replacementTarget)
                throw new InvalidOperationException("Typed delegate marking lost last-writer-wins selection");

            var illegal = Closure("TypedMaterialized.IllegalCapture");
            illegal.SynthClass.Value.Fields = new[] { new BirCaptureDescriptor {
                Name = "span", Type = new TypeNode.Fqn("System.Span`1", new TypeNode[] { new TypeNode.Fqn("System.Int32") }),
            } };
            var illegalStatement = new BirExpressionStatement { Expr = illegal };
            var captureFile = new BirFileDeclaration {
                FileClass = "TypedMaterialized.CaptureOwner", Types = Array.Empty<IBirTypeDeclaration>(),
            };
            var refused = ApplyMaterialized(captureFile, new[] { new MaterializedOccurrence(
                new BirGraphSlot(() => (BirGraphValue)illegalStatement.Expr.Value,
                    value => illegalStatement.Expr = OptionalField<IBirExpression>.Of((IBirExpression)value)), roots[0].Context) }, refs);
            // Check the actual owning surviving-type gate against the same deferred registry.
            var refusedAtFinalGate = false;
            try { AssertSurvivingCapturesLegal(new[] { captureFile }); }
            catch (NotSupportedException error)
            {
                refusedAtFinalGate = error.Message.Contains("TypedMaterialized.kt:17: closure-synthesis: in `source`")
                    && error.Message.Contains("`span`") && error.Message.Contains("TypedMaterialized.IllegalCapture");
            }
            if (!refusedAtFinalGate) throw new InvalidOperationException("Typed capture refusal did not reach the shared surviving-type gate");
            // The recorded verdict cannot be erased by reclassifying a subsequently rewritten field.
            captureFile.Types.Value.Single().Fields.Value.Single().Type = new TypeNode.Fqn("System.String");
            var retainedVerdict = false;
            try { AssertSurvivingCapturesLegal(new[] { captureFile }); }
            catch (NotSupportedException error) { retainedVerdict = error.Message.Contains("`span`"); }
            if (!retainedVerdict) throw new InvalidOperationException("Surviving capture check recomputed its deferred verdict");
            captureFile.Types = Array.Empty<IBirTypeDeclaration>();
            AssertSurvivingCapturesLegal(new[] { captureFile });
        }
        finally { refs.Dispose(); }
        Console.WriteLine("[typed materialized closures] self-test OK (owning slots, bottom-up classes, generic frames, provenance and delegate slots)");
    }

    static void CheckProjectedClosureOrigins(BirClassDefinition declaration, HostedDefinitionOrigins origins)
    {
        // This is the same pair of owned-definition rebindings used when
        // generic storage projection copies a closure into another frame.
        var copy = RuntimeMethodDefinitions.CloneForNewDefinitions(declaration);
        LocalFieldDefinitions.BindProjectedCopies(new[] { copy });
        if (ReferenceEquals(copy.ClosureInvokeDefinition, declaration.ClosureInvokeDefinition)
            || !ReferenceEquals(copy.ClosureInvokeDefinition, copy.Methods.Value.Single().LocalMethodDefinition)
            || ReferenceEquals(copy.Fields.Value.Single().LocalFieldDefinition, declaration.Fields.Value.Single().LocalFieldDefinition))
            throw new InvalidOperationException("A projected closure did not own its selected copied definitions");

        CirTypeDeclaration Project(BirClassDefinition source)
        {
            // Equal names cannot select one of these physical occurrences.
            var method = new CirMethod { Name = "invoke", Static = false, Override = false, Virtual = false,
                Params = [], Ret = new TypeNode.Fqn("System.Void") };
            var constructor = new CirConstructor { Params = [], Body = [] };
            var field = new CirField { Name = "captured", Type = new TypeNode.Fqn("System.String") };
            var type = new CirTypeDeclaration { Name = source.Name.Value, Kind = CirTypeKind.Class,
                Methods = new[] { method }, Ctors = new[] { constructor }, Fields = new[] { field } };
            origins.Project(source, type);
            origins.Project(source.Methods.Value.Single(), method);
            origins.Project(source.Ctors.Value.Single(), constructor);
            origins.Project(source.Fields.Value.Single(), field);
            return type;
        }

        var types = new[] { Project(declaration), Project(copy) };
        var facts = origins.Finish(new[] { new CirFile("output", new CirFileDeclaration {
            FileClass = "", Methods = [], Fields = [], Types = types,
        }) });
        if (facts.Count != 8 || facts.Any(fact => !fact.CaptureIds.SequenceEqual(new[] { "capture-id" }))
            || types.Any(type => !Has(type, BirDefinitionOriginKind.ClosureType)
                || !Has(type.Methods.Value.Single(), BirDefinitionOriginKind.ClosureInvoke)
                || !Has(type.Ctors.Value.Single(), BirDefinitionOriginKind.ClosureConstructor)
                || !Has(type.Fields.Value.Single(), BirDefinitionOriginKind.ClosureField, "capture-id")))
            throw new InvalidOperationException("A projected closure lost or conflated a copied origin");
        Console.Error.WriteLine("[hosted closure origin copies] self-test OK (each actual definition, original and re-bound, reports the same capture origin)");

        bool Has(object definition, BirDefinitionOriginKind kind, string sourceId = null) =>
            facts.Count(fact => ReferenceEquals(fact.Definition, definition) && fact.Kind == kind && fact.SourceId == sourceId) == 1;
    }
}
