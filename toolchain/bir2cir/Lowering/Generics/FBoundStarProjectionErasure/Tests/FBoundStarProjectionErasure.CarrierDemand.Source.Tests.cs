using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    internal static void CarrierDemandSourceSelfTest()
    {
        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Owning carrier demand: " + message); }
        var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var text = new TypeNode.Fqn("System.String");
        var any = new TypeNode.Fqn("System.Object");
        var unit = new TypeNode.Fqn("kotlin.Unit");
        var tv = new TypeNode.Tv("type", 0);
        TypeNode.Fqn Use(string name, TypeNode argument) => new(name, new[] { argument });
        BirTypeParameter Parameter(string variance = null) => new() { Name = "T",
            Variance = variance == null ? default : variance };
        BirClassDefinition Generic(string name, string kind = "class", string visibility = "private") => new() {
            Name = name, Kind = kind, Vis = visibility, TypeParams = new[] { Parameter() },
        };
        BirFunctionDeclaration Method(string name, params BirParameter[] parameters) => new() {
            Name = name, DeclarationId = name, Params = parameters, Ret = unit, Body = Array.Empty<IBirStatement>(),
        };

        var unused = Generic("Unused", "delegate");
        var frozen = Generic("FrozenOnly", "delegate");
        var contextOnly = Generic("ContextOnly", "delegate");
        var runtime = Generic("Runtime", "delegate");
        var bound = Generic("Bound", "delegate");
        var ancestor = Generic("Ancestor", "interface");
        ancestor.Methods = new[] { Method("sourceOverride") };
        var dependent = Generic("Dependent", "delegate");
        var exported = Generic("Exported", visibility: "public");
        exported.Interfaces = new TypeNode[] { Use("Ancestor", tv) };
        exported.Methods = new[] { Method("produce") with { Ret = Use("Dependent", tv) } };
        var inner = Generic("Inner");
        inner.SemanticOwner = "Exported";
        inner.Mods = new BirModifiers { Inner = true };
        inner.OuterTypeParamCount = 1;
        var ordinary = new BirParameter { Name = "value", Type = Use("Exported", text) };
        var accessor = new BirParameter { Name = "setterValue", Type = unit };
        var native = new BirParameter { Name = "nativeValue", Type = unit };
        var generated = new BirParameter { Name = "generatedValue", Type = unit };
        var inherited = new BirParameter { Name = "inheritedValue", Type = unit };
        var frozenParameter = new BirParameter { Name = "metadata", Type = unit, KotlinType = Use("FrozenOnly", new TypeNode.Star()) };
        var ordinaryMethod = Method("ordinary", ordinary, frozenParameter);
        var accessMethod = Method("setValue", accessor) with { PropertyName = "value", PropertyAccessor = "set" };
        var nativeMethod = Method("Dispose", native) with { Overrides = new[] {
            new BirOverride { Owner = new TypeNode.Fqn("System.IDisposable"), Member = "Dispose" } } };
        var inheritedMethod = Method("sourceOverride", inherited) with { Overrides = new[] {
            new BirOverride { Owner = Use("Ancestor", text), Member = "sourceOverride" } } };
        var generatedMethod = Method("generated", generated) with { Generated = true };
        var body = Method("use") with { TypeParams = new[] { new BirTypeParameter {
            Name = "R", Constraints = new TypeNode[] { Use("Bound", text) } } }, Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = new BirClassReference { Type = Use("Runtime", text), KotlinClassifierRef = true } },
        } };
        var root = new BirFileDeclaration { FileClass = "DemandTests", Methods = new[] { body }, Types = new IBirTypeDeclaration[] {
            unused, frozen, contextOnly, runtime, bound, ancestor, dependent, exported, inner,
            new BirClassDefinition { Name = "Exported" + CarrierMark, Kind = "class" },
            new BirClassDefinition { Name = "Owner", Kind = "class",
                Interfaces = new TypeNode[] { Use("Ancestor", text), new TypeNode.Fqn("System.IDisposable") },
                Methods = new[] { ordinaryMethod, accessMethod, nativeMethod, generatedMethod, inheritedMethod } },
        } };
        var values = GenericRepresentationPolicy.CreateSource(new[] { root }, refs.Vocabulary.Aliases, refs);
        var bindings = PrepareCurrentDeclarations(new[] { root }, values, out var preparation);
        var proofs = PrepareNativeProofs(bindings, refs, values);
        var original = root.DeepClone();
        var plan = PrepareCarrierDemand(preparation, proofs, refs, values);
        var localUse = Use("Unused", text);
        foreach (var imported in new[] { localUse with { Assembly = "Foreign" }, localUse with { KotlinAssembly = "Foreign" } })
            MarkNeededType(imported, plan.Owners, runtimeClassifier: true);
        Require(!plan.Owners["Unused"].Needed, "imported classifier activated the local namesake's carrier");
        MarkNeededType(new TypeNode.Fn(false, unit, Array.Empty<TypeNode>(),
            Ctx: new TypeNode[] { Use("ContextOnly", text) }), plan.Owners, false);
        Require(root.StructurallyEquals(original) && ReferenceEquals(plan.Preparation, preparation)
            && ReferenceEquals(plan.NativeProofs, proofs) && ReferenceEquals(plan.Values, values),
            "demand changed source facts or replaced its existing authorities");
        Require(plan.Owners["Exported"].ErasedName == "Exported" + CarrierMark + "$1"
            && plan.Owners["Exported"].Needed && plan.Owners["Ancestor"].Needed
            && plan.Owners["Dependent"].Needed && plan.Owners["Inner"].Needed
            && plan.Owners["Runtime"].Needed && plan.Owners["Bound"].Needed
            && !plan.Owners["Unused"].Needed && !plan.Owners["FrozenOnly"].Needed && !plan.Owners["ContextOnly"].Needed,
            "collision, visibility, dependent/ancestor/inner closure, bounds, runtime or opaque/partial-type demand changed");
        var parameters = OrdinarySourceParameters(preparation, refs);
        Require(parameters.Contains(ordinary) && parameters.Contains(inherited) && !parameters.Contains(accessor)
            && !parameters.Contains(native) && !parameters.Contains(generated), "ordinary Kotlin parameter ownership changed");

        var invariant = Generic("Invariant");
        invariant.TypeParams = new[] { Parameter("out") };
        var face = new BirInterfaceDefinition { Name = "Face", Kind = "interface", Vis = "private",
            TypeParams = new[] { Parameter("out") }, Methods = new[] { Method("get") with { Ret = tv } } };
        var capturedFace = new BirInterfaceDefinition { Name = "CapturedFace", Kind = "interface", Vis = "private",
            CapturedTypeParams = new[] { new BirTypeParameter { Name = "Captured" } },
            TypeParams = new[] { Parameter("out") }, Methods = new[] {
                Method("getCapturedResult") with { Ret = new TypeNode.Tv("type", 1) } } };
        var leaf = new BirClassDefinition { Name = "Leaf", Kind = "class", Base = Use("Invariant", text) };
        var initialValue = new BirNew { Type = new TypeNode.Fqn("Leaf"), Args = Array.Empty<IBirExpression>() };
        var initializerMethod = Method("initialize") with { Ret = Use("Invariant", any), Body = new IBirStatement[] {
            new BirReturn { Value = new BirCast { Type = Use("Invariant", any), E = new BirValueBlock {
                Result = new BirConditional { Then = initialValue, Else = initialValue with { } } } } },
        } };
        var arrays = new BirFileDeclaration { FileClass = "Arrays", Methods = new[] { initializerMethod },
            Types = new IBirTypeDeclaration[] { invariant, face, capturedFace, leaf } };
        var arrayValues = GenericRepresentationPolicy.CreateSource(new[] { arrays }, refs.Vocabulary.Aliases, refs);
        PrepareCurrentDeclarations(new[] { arrays }, arrayValues, out var arrayPreparation);
        var context = CarrierTypeContext.ForSource(arrayPreparation, refs);
        var capturedOwner = new TypeNode.Fqn("CapturedFace");
        Require(context.Variance(capturedOwner, 2, 0) == null && context.Variance(capturedOwner, 2, 1) == "out"
            && HasKotlinVariantParameter(Use("Face", text), new[] { "out" })
            && !HasKotlinVariantParameter(Use("Face", text), new[] { "out", "in" }),
            "captured physical positions or exact Kotlin variance arity changed");
        Require(TryVarianceProjectedArrayOwner(Use("Invariant", any), new[] { (false, (TypeNode)new TypeNode.Fqn("Leaf")) }, context, out var selected)
            && selected.Name == "Invariant"
            && !TryVarianceProjectedArrayOwner(Use("Invariant", any), new[] { (true, (TypeNode)null) }, context, out _)
            && !TryVarianceProjectedArrayOwner(Use("Face", any), new[] { (false, (TypeNode)Use("Face", text)) }, context, out _)
            && TryVarianceProjectedArrayOwner(Use("Face", any), new[] {
                (false, (TypeNode)Use("Face", new TypeNode.Fqn("System.Int32"))) }, context, out _),
            "array join confused Kotlin class variance, CLR interface variance or all-null elements");
        Require(TrySourceSpreadOwner(new BirSpreadConcat { Elem = Use("Invariant", any), Parts = new[] {
            new BirSpreadPart { Spread = true, E = new BirNewArray { Elem = Use("Invariant", text) } } } }, context, out _)
            && TrySourceInitializerOwner(new BirNewArrayInit { Elem = Use("Invariant", any), Init = new BirNewDelegate {
                CalleeOwner = new TypeNode.Fqn("Arrays"), Method = "initialize", DeclarationId = "initialize" } }, arrayPreparation, context, out _),
            "spread or uniquely selected local initializer lost nested return demand");
        foreach (var foreign in new[] { new TypeNode.Fqn("Arrays") { Assembly = "Foreign" },
            new TypeNode.Fqn("Arrays") { KotlinAssembly = "Foreign" }, new TypeNode.Fqn("Arrays") { ProducerRelative = true } })
        {
            var init = new BirNewArrayInit { Elem = Use("Invariant", any), Init = new BirNewDelegate {
                CalleeOwner = foreign, Method = "initialize" } };
            Require(!TrySourceInitializerOwner(init, arrayPreparation, context, out _)
                && SourceLocalDelegateTarget(init, arrayPreparation.Bindings) == null,
                "a scoped initializer selected or rewrote a local namesake");
        }
        // Noncapturing lambdas are staged on the file until type placement.
        arrays.FileClass = "SourceFile";
        initializerMethod.SemanticOwner = "Arrays";
        var unrelated = Method("initialize") with { DeclarationId = "other", SemanticOwner = "Arrays" };
        var occurrence = RuntimeMethodDefinitions.IdentityOf(initializerMethod);
        arrays.Methods = new[] { unrelated, initializerMethod };
        var overloaded = PrepareDeclarationContinuation(new CurrentDeclarationBindings(new[] { arrays }), arrayValues);
        initializerMethod.SemanticOwner = default;
        var scoped = CarrierTypeContext.ForSource(overloaded, refs);
        BirNewArrayInit ArrayInit(IBirExpression target) => new() { Elem = Use("Invariant", any), Init = OptionalField<IBirExpression>.Of(target) };
        var direct = new BirNewDelegate { CalleeOwner = new TypeNode.Fqn("Arrays"), Method = "initialize",
            DeclarationId = "initialize" };
        var captured = new BirNewClosure { ClosureType = new TypeNode.Fqn("Arrays"), Method = "initialize",
            LocalMethodDefinition = occurrence };
        foreach (var init in new[] { ArrayInit(direct), ArrayInit(captured) })
            Require(TrySourceInitializerOwner(init, overloaded, scoped, out _)
                && ReferenceEquals(SourceLocalDelegateTarget(init, overloaded.Bindings), initializerMethod),
                "array demand and rewriting did not follow the same selected initializer");
        Require(!TrySourceInitializerOwner(ArrayInit(direct with { DeclarationId = "other" }), overloaded, scoped, out _),
            "a namesake supplied an unrelated initializer body");
        foreach (var init in new[] { ArrayInit(direct with { DeclarationId = default }),
            ArrayInit(captured with { LocalMethodDefinition = null }) })
        {
            try { SourceLocalDelegateTarget(init, arrayPreparation.Bindings); }
            catch (InvalidOperationException) { continue; }
            throw new InvalidOperationException("initializer with no selected declaration used the only namesake");
        }

        // The same prepared owners and reservation set remain authoritative;
        // terminal custody does not collect another declaration graph.
        var selectedOwner = plan.Owners["Exported"];
        var reservedNames = plan.ReservedNames;
        var ledger = new SourceDeclarationProjection(new[] { root }, bindings);
        ledger.SealSourceContinuations();
        Require(ReferenceEquals(selectedOwner.DefinitionBinding.Source, exported)
            && ReferenceEquals(selectedOwner.RootBinding.Source, root) && selectedOwner.Needed
            && reservedNames.Contains(selectedOwner.ErasedName), "continuation recollected an owner, demand or name reservation");
        exported.Name = "CurrentPhysicalName";
        Require(((IBirTypeDeclaration)selectedOwner.DefinitionBinding.Source).Name.Value == "CurrentPhysicalName"
            && ReferenceEquals(plan.Owners["Exported"], selectedOwner), "continuation froze the actual declaration or changed its selected key");
        var isolatedRoot = new BirFileDeclaration { FileClass = "Other", Types = new IBirTypeDeclaration[] { Generic("Exported") } };
        var isolatedValues = GenericRepresentationPolicy.CreateSource(new[] { isolatedRoot }, refs.Vocabulary.Aliases, refs);
        var isolatedBindings = PrepareCurrentDeclarations(new[] { isolatedRoot }, isolatedValues, out var isolatedPreparation);
        var isolated = PrepareCarrierDemand(isolatedPreparation, PrepareNativeProofs(isolatedBindings, refs, isolatedValues), refs, isolatedValues);
        Require(isolated.Owners["Exported"].ErasedName == "Exported" + CarrierMark && !isolated.Owners["Exported"].Needed
            && !ReferenceEquals(isolated.ReservedNames, reservedNames) && ReferenceEquals(plan.ReservedNames, reservedNames)
            && reservedNames.Contains(selectedOwner.ErasedName), "a preceding module leaked carrier names or visibility demand");
        var isolatedLedger = new SourceDeclarationProjection(new[] { isolatedRoot }, isolatedBindings);
        isolatedLedger.SealSourceContinuations();
        isolated.CompleteSourceLifetime();
        isolatedBindings.CompleteSourceCustody(isolatedLedger);
        isolatedLedger.Release();
        plan.CompleteSourceLifetime();
        bindings.CompleteSourceCustody(ledger);
        ledger.Release();
        Console.WriteLine("[owning carrier demand] self-test OK (typed demand, shared variance, local arrays, exact live continuation)");
    }
}
