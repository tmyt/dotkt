using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClosureSynthesis
{
    static void TypedFileSelfTest(ReferenceMetadataIndex refs)
    {
        var unit = new TypeNode.Fqn("kotlin.Unit");
        var lexical = new TypeNode.Tv("method", 2);
        BirNewClosure Closure(string name) => new() {
            ClosureType = new TypeNode.Fqn(name), Method = "invoke", Captures = Array.Empty<IBirExpression>(),
            FuncType = new TypeNode.Fn(false, unit, Array.Empty<TypeNode>()),
            SynthClass = new BirClosureDefinition { Name = name, Fields = Array.Empty<BirCaptureDescriptor>(),
                Params = Array.Empty<BirLambdaParameter>(), Ret = unit, Body = Array.Empty<IBirStatement>() },
        };
        BirExpressionStatement Statement(IBirExpression expression) => new() { Expr = OptionalField<IBirExpression>.Of(expression) };
        var capture = Closure("TypedFile.Capture");
        var inner = Closure("TypedFile.Inner");
        var outer = Closure("TypedFile.Outer");
        outer.Captures = new IBirExpression[] { capture };
        outer.SynthClass.Value.Body = new IBirStatement[] { Statement(inner) };
        var duplicate = (BirNewClosure)inner.DeepClone();
        var fieldClosure = Closure("TypedFile.Field");
        var memberClosure = Closure("TypedFile.Member");
        var samInner = Closure("TypedFile.SamInner");
        var ownerFrame = new NullableRepresentationFrame(1, new[] { 0 });
        var sourceParameter = new BirParameter { Name = "value", Type = lexical, NullableGeneric = lexical };
        var sourceInvoke = new BirFunctionDeclaration {
            Name = "accept", Static = false, Virtual = true, Override = true, Params = new[] { sourceParameter }, Ret = lexical,
            Overrides = new[] { new BirOverride { Owner = new TypeNode.Fqn("TypedFile.KotlinSam"), DeclarationId = "selected:sam-slot" } },
            Body = new IBirStatement[] { Statement(samInner) },
        };
        var sourceSam = new BirClassDefinition {
            Name = "TypedFile.Sam", Kind = "class", Generated = true, Fields = Array.Empty<BirFieldDeclaration>(),
            Methods = new[] { sourceInvoke }, Interfaces = new TypeNode[] { new TypeNode.Fqn("TypedFile.KotlinSam") },
            Ctors = new[] { new BirConstructor { Params = Array.Empty<BirParameter>(), Body = Array.Empty<IBirStatement>() } },
            TypeParams = new[] { new BirTypeParameter { Name = "T" }, new BirTypeParameter { Name = "TNullable" } },
            KotlinSupertypesPre = SourceTypeFacts.Empty.MergeNullableFrame(ownerFrame),
        };
        var sam = new BirNewSam { SamType = new TypeNode.Fqn("TypedFile.Sam"), Captures = Array.Empty<IBirExpression>(),
            TypeArgs = new TypeNode[] { lexical, new TypeNode.Tv("method", 3) }, SynthClass = sourceSam };
        var method = new BirFunctionDeclaration {
            Name = "source", DeclarationId = "typed-file:source", Params = Array.Empty<BirParameter>(), Ret = unit,
            Body = new IBirStatement[] { Statement(outer), Statement(duplicate), Statement(sam) },
        };
        var field = new BirFieldDeclaration {
            Name = "initializer", Type = new TypeNode.Fn(false, unit, Array.Empty<TypeNode>()), Init = fieldClosure,
            Pos = new BirDeclarationPosition { F = "/source/TypedFile.kt", L = 23 },
        };
        var member = new BirFunctionDeclaration {
            Name = "member", DeclarationId = "typed-file:member", Params = Array.Empty<BirParameter>(), Ret = unit,
            Body = new IBirStatement[] { Statement(memberClosure) },
        };
        var existing = new BirClassDefinition { Name = "TypedFile.Existing", Kind = "class", Methods = new[] { member } };
        var methods = new[] { method };
        var fields = new[] { field };
        var file = new BirFileDeclaration { FileClass = "TypedFile", Methods = methods, Fields = fields, Types = new IBirTypeDeclaration[] { existing } };
        var identities = new SourceModuleIndex(new[] { file }, new Dictionary<string, string>()).DeclarationIds;
        var callbacks = 0;
        var ordinaryCallbacks = new List<string>();
        BirFunctionDeclaration projected = null;
        NullableRepresentationFrame projectedFrame = null;
        Apply(file, refs, (actual, frame) => {
            if (actual.Ret.OrDefault() == unit && actual.Params.OrEmpty().Length == 0 && frame == null)
            {
                ordinaryCallbacks.Add(actual.Name.OrDefault());
                return;
            }
            callbacks++;
            projected = actual;
            projectedFrame = frame;
            if (ReferenceEquals(actual, sourceInvoke) || ReferenceEquals(actual.Params.Value[0], sourceParameter)
                || frame == null || frame.SourceArity != 1 || frame.PhysicalArity != 2
                || actual.Params.Value[0].Type.Value is not TypeNode.Tv { Scope: "type", I: 0 }
                || actual.Params.Value[0].NullableGeneric.Value is not TypeNode.Tv { Scope: "type", I: 0 })
                throw new InvalidOperationException("Typed full closure synthesis projected a source SAM or lost its explicit owner frame");
            actual.Ret = new TypeNode.Fqn("object");
        });
        var synthesizedSam = file.Types.Value.OfType<BirClassDefinition>().Single(type => type.Name.OrDefault() == "TypedFile.Sam");
        if (ordinaryCallbacks.Count != 7 || ordinaryCallbacks.Any(name => name != "invoke")
            || callbacks != 1 || !ReferenceEquals(synthesizedSam.Methods.Value.Single(), projected)
            || !ReferenceEquals(projectedFrame, synthesizedSam.KotlinSupertypesPre.Value.NullableFrame)
            || ReferenceEquals(synthesizedSam, sourceSam) || sourceInvoke.Ret.Value != lexical
            || !ReferenceEquals(sourceInvoke.Params.Value[0], sourceParameter) || sourceParameter.Type.Value != lexical
            || projected.Ret.Value is not TypeNode.Fqn { Name: "object" }
            || synthesizedSam.KotlinSupertypesPre.Value.NullableFrame.SourceArity != 1)
            throw new InvalidOperationException("Typed full closure synthesis did not project only the cloned SAM declaration");
        if (!ReferenceEquals(file.Methods.Value, methods) || !ReferenceEquals(file.Fields.Value, fields)
            || !ReferenceEquals(file.Types.Value[0], existing) || !ReferenceEquals(existing.Methods.Value[0], member)
            || !new SourceModuleIndex(new[] { file }, new Dictionary<string, string>()).DeclarationIds.SetEquals(identities)
            || !file.Types.Value.Select(type => type.Name.Value).SequenceEqual(new[] {
                "TypedFile.Existing", "TypedFile.Capture", "TypedFile.Inner", "TypedFile.Outer", "TypedFile.SamInner", "TypedFile.Sam",
                "TypedFile.Field", "TypedFile.Member" })
            || outer.SynthClass.IsPresent || duplicate.SynthClass.IsPresent || sam.SynthClass.IsPresent)
            throw new InvalidOperationException("Typed full closure synthesis changed source identity/order, bottom-up append or name deduplication");
        if (SourceInputContext(field) != new CaptureContext("initializer", "/source/TypedFile.kt", 23))
            throw new InvalidOperationException("Typed full closure synthesis lost its field initializer source context");

        var allocation = Statement(sam);
        var scope = (TypeNode.Fqn)sam.SamType.Value;
        // The full closure test above leaves a nested closure in this SAM's
        // body; the allocation test only needs the admitted type and ctor.
        var selected = new BirClassDefinition { Name = synthesizedSam.Name, Ctors = synthesizedSam.Ctors };
        var allocations = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { selected },
            Methods = new[] { new BirFunctionDeclaration { Body = new IBirStatement[] { allocation } } } };
        Reject(sam with { SamType = scope with { Assembly = "Foreign" } }, "no selected local constructor");
        Reject(sam with { LocalCtorIndex = default }, "no selected local constructor");
        Reject(sam with { LocalCtorIndex = 1 }, "disagrees with its selected constructor");
        // Model the placement result: the old definition still exists, but the
        // allocation now points at a constructed copy with a different capture slot.
        selected.Ctors = new[] { new BirConstructor { Params = new[] { new BirParameter { Name = "capture", Type = new TypeNode.Tv("type", 0) } } } };
        var projectedOwner = scope with { Name = "TypedFile.ProjectedSam" };
        var projectedSam = new BirClassDefinition { Name = projectedOwner.Name, TypeParams = synthesizedSam.TypeParams,
            Ctors = new[] { new BirConstructor { Params = new[] { new BirParameter { Name = "capture", Type = new TypeNode.Tv("type", 1) } } } } };
        allocations.Types = new IBirTypeDeclaration[] { selected, projectedSam };
        var selectedCapture = new BirParameter { Name = "captured", Type = sam.TypeArgs.Value[1] };
        var captured = new BirLocal { Binding = selectedCapture.Binding };
        allocation.Expr = sam with { SamType = projectedOwner, Captures = new IBirExpression[] { captured } };
        LowerClosureConstructions(new[] { allocations });
        var projection = new TypedCirProjection(new HashSet<string> { scope.Name, projectedOwner.Name },
            new BirTypeLowering.PhysicalTypeContext(refs));
        var physicalMethod = projection.ProjectCirMethod(new BirFunctionDeclaration {
            Name = "allocate", Params = new[] { selectedCapture }, Ret = unit, Body = new IBirStatement[] { allocation },
        });
        var physical = (CirNew)((CirExpressionStatement)physicalMethod.Body.Value[0]).Expr;
        if (physical.LocalCtorIndex.OrDefault() != 0 || !physical.LocalCtorIndex.HasValue || physical.MemberRef.IsPresent
            || physical.Type != projectedOwner with { Args = sam.TypeArgs.Value }
            || physical.ArgTypes.OrEmpty() is not [var parameter] || parameter != sam.TypeArgs.Value[1]
            || physical.Args is not [CirLocal { Operand: { Kind: CirStorageKind.Argument, Index: 0 } }])
            throw new InvalidOperationException("Projected SAM allocation lost the selected constructor, captures or generic application");

        void Reject(BirNewSam invalid, string diagnostic)
        {
            allocation.Expr = invalid;
            try { LowerClosureConstructions(new[] { allocations }); }
            catch (InvalidOperationException ex) when (ex.Message.Contains(diagnostic, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException("SAM allocation accepted a missing or invalid constructor link");
        }

        var action = new TypeNode.Fqn("System.Action");
        var nominal = new BirNewSam {
            SamType = new TypeNode.Fqn("TypedFile.Nominal"), Captures = Array.Empty<IBirExpression>(),
            SynthClass = new BirClassDefinition { Name = "TypedFile.Nominal", Interfaces = new TypeNode[] { action },
                Fields = Array.Empty<BirFieldDeclaration>(), Methods = new[] { new BirFunctionDeclaration {
                    Name = "Invoke", Params = Array.Empty<BirParameter>(), Ret = unit, Body = Array.Empty<IBirStatement>(),
                } } },
        };
        var nominalField = new BirFieldDeclaration { Name = "callback", Init = new BirSamConversion { Type = action, E = nominal } };
        var nominalFile = new BirFileDeclaration { Fields = new[] { nominalField }, Types = Array.Empty<IBirTypeDeclaration>() };
        Apply(nominalFile, refs, (_, _) => throw new InvalidOperationException("CLR delegate SAM reached the ordinary SAM callback"));
        if (nominalField.Init.Value is not BirSamConversion { E.Value: BirNewClosure normalized }
            || normalized.SynthClass.IsPresent || normalized.DotktDelegateSlot.Value != action
            || nominalFile.Types.Value is not [BirClassDefinition { Name.Value: "TypedFile.Nominal" }])
            throw new InvalidOperationException("Typed full closure synthesis lost nominal CLR delegate normalization");
        Console.WriteLine("[typed file closures] self-test OK (actual source records, append order/dedup, explicit SAM frame/callback and nominal delegate)");
    }
}
