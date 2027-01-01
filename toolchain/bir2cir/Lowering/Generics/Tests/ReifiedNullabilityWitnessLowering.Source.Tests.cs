using System;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ReifiedNullabilityWitnessLowering
{
    internal static void SourceSelfTest()
    {
        using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location]);
        SourceMethodWitnessSelfTest(refs);
        SourceDefinitelyNotNullSelfTest(refs);
        SourceCallWitnessMaterializationSelfTest(refs);
        SourceGeneratedDelegateSelfTest(refs);
        SourceCaptureWitnessSelfTest(refs);
        SourceSuspendWitnessSelfTest(refs);
        SourceRepresentationWitnessSelfTest(refs);
    }

    static BirConstant SourceNull() => new() {
        Type = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")), Value = new BirLiteral.NullLiteral(),
    };
    static BirTypeParameter SourceParameter(string name) => new() { Name = name, Reified = true };
    static BirIsInstance SourceTest(TypeNode type) => new() { Type = type, E = SourceNull() };
    static IBirStatement SourceReturn(IBirExpression value) => new BirReturn { Value = OptionalField<IBirExpression>.Of(value) };
    static BirFunctionDeclaration SourceMethod(string name, string id, BirTypeParameter[] parameters, params IBirStatement[] body) => new() {
        Name = name, DeclarationId = id, Static = true, TypeParams = parameters, Params = Array.Empty<BirParameter>(),
        Ret = new TypeNode.Fqn("kotlin.Boolean"), Body = body,
    };
    static BirFileDeclaration SourceFile(params BirFunctionDeclaration[] methods) => new() {
        FileClass = "WitnessProbe", Types = Array.Empty<IBirTypeDeclaration>(), Methods = methods,
    };
    static TypeNode ProbeKType() => new TypeNode.Fqn("kotlin.reflect.KType");
    static void SourceRun(BirFileDeclaration file, ReferenceMetadataIndex refs) =>
        Apply([file], NullableWitnessDemand.Collect([file], null), refs, null, null, ProbeKType);
    static void SourceCheck(bool condition, string context)
    {
        if (!condition) throw new InvalidOperationException("typed nullable-witness self-test: " + context);
    }

    static void SourceMethodWitnessSelfTest(ReferenceMetadataIndex refs)
    {
        var variable = new TypeNode.Tv("method", 0);
        var test = SourceTest(variable);
        var declared = new BirParameter { Name = Prefix + "0", Type = new TypeNode.Fqn("kotlin.Int") };
        var method = SourceMethod("test", "witness:test", new[] { SourceParameter("T") }, SourceReturn(test));
        method.Params = new[] { declared };
        var call = new BirCallStatic {
            Target = BirStaticTarget.Kotlin("witness:test", owner: new TypeNode.Fqn("WitnessProbe")), Method = "test",
            TypeArgs = new TypeNode[] { new TypeNode.Nullable(new TypeNode.Fqn("kotlin.String")) },
            Args = new IBirExpression[] { KotlinTypeWitness.ConstantValue(0) }, Sig = new TypeNode[] { new TypeNode.Fqn("kotlin.Int") },
            Ret = new TypeNode.Fqn("kotlin.Boolean"),
        };
        var caller = SourceMethod("caller", "witness:caller", Array.Empty<BirTypeParameter>(), SourceReturn(call));
        var file = SourceFile(method, caller);
        SourceRun(file, refs);
        SourceCheck(ReferenceEquals(file.Methods.Value[0], method) && ReferenceEquals(method.Params.Value[0], declared)
            && ReferenceEquals(((BirReturn)method.Body.Value[0]).Value.Value, test), "continuing declaration/parameter/body identity");
        SourceCheck(method.Params.Value.Length == 2 && method.Params.Value[1].Name.Value == Prefix + "0$"
            && method.SemanticReifiedIndices.Value.SequenceEqual(new[] { 0 }) && method.NullableWitnessIndices.Value.SequenceEqual(new[] { 0 })
            && !method.TypeParams.Value[0].Reified.IsPresent, "hidden parameter collision and declaration metadata");
        var flags = (BirFieldGet)test.KotlinTypeWitness.Value;
        var classifier = (BirFieldGet)test.KotlinRuntimeTypeWitness.Value;
        var predicate = (BirFieldGet)test.KotlinClassifierPredicate.Value;
        var storageType = KotlinRuntimeTypeWitness.StorageType(refs);
        SourceCheck(!ReferenceEquals(flags.Recv.Value, classifier.Recv.Value) && !ReferenceEquals(classifier.Recv.Value, predicate.Recv.Value)
            && flags.Type.HasValue && flags.Sty.HasValue && test.NullWitness.HasValue
            && method.Params.Value[1].Type.Value == storageType
            && storageType.DeclarationAssembly != null
            && classifier.Type.Value == refs.PlatformTypeNode("System.Type"),
            "independent operands, selected witness storage and exact field facts");
        var reflectedSlot = (BirFieldGet)KotlinRuntimeTypeWitness.ReflectedValue(new BirLocal { Binding = new BirLocalBinding() }, refs);
        var witnessAssembly = refs.CoreType("System.ValueTuple`4").Assembly.GetName().Name;
        SourceCheck(new[] { flags, classifier, predicate, reflectedSlot }.Select((read, index) =>
            read.MemberRef.OrDefault() is { } actual
            && actual.Kind.OrDefault() == MemberRefNode.Kinds.Field
            && actual.Assembly.OrDefault() == witnessAssembly && actual.Name.OrDefault() == "Item" + (index + 1)
            && actual.DeclaringType.OrDefault() is TypeNode.Fqn { Name: "System.ValueTuple`4", Args.Length: 4 }
            && actual.ReturnType.OrDefault() == new TypeNode.Tv("type", index)).All(value => value),
            "the producer owns each of the four framework FieldDefs before any consumer reads the witness");
        SourceCheck(call.NullablePendingWitnesses.Value is [BirNew nullableKnown]
            && nullableKnown.Args.Value is [
                BirBinaryOperation { Op.Value: "|",
                    Lhs.Value: BirConstant { Value.Value: BirLiteral.IntegerLiteral { Value: 0 } },
                    Rhs.Value: BirConstant { Value.Value: BirLiteral.IntegerLiteral { Value: 1 } } },
                BirClassReference { Type.Value: TypeNode.Fqn { Name: "kotlin.String" }, KotlinClassifierRef.Value: true },
                BirConstant { Value.Value: BirLiteral.NullLiteral },
                BirConstant { Value.Value: BirLiteral.NullLiteral }], "known nullable flags/classifier/predicate and absent reflection");
        var pending = call.NullablePendingWitnesses.Value[0];
        var originalArgument = call.Args.Value[0];
        var pendingFile = (BirFileDeclaration)file.DeepClone();
        MaterializeCallWitnesses(file, refs);
        SourceCheck(!call.NullablePendingWitnesses.IsPresent && call.NullableWitnessCount.Value == 1
            && call.Args.Value.Length == 2 && ReferenceEquals(call.Args.Value[0], originalArgument)
            && call.Sig.Value.Length == 2 && call.Sig.Value[1] == storageType
            && !ReferenceEquals(call.Args.Value[1], pending)
            && ((BirGraphValue)call.Args.Value[1]).StructurallyEquals((BirGraphValue)pending),
            "owning witness consumption, independent argument copy and signature finalization");
        var rejected = false;
        try { SourceRun(pendingFile, refs); } catch (InvalidOperationException error) when (error.Message.Contains("assigned nullable witnesses twice", StringComparison.Ordinal)) { rejected = true; }
        SourceCheck(rejected, "pending witness non-reentrance");
    }

    static void SourceDefinitelyNotNullSelfTest(ReferenceMetadataIndex refs)
    {
        var variable = new TypeNode.Tv("method", 0) { DefinitelyNotNull = true };
        var test = SourceTest(variable);
        var method = SourceMethod("test", "witness:non-null-use", new[] { SourceParameter("T") }, SourceReturn(test));
        SourceRun(SourceFile(method), refs);
        SourceCheck(test.KotlinTypeWitness.Value is BirBinaryOperation {
                Op.Value: "&", Lhs.Value: BirFieldGet { Name.Value: "Item1" },
                Rhs.Value: BirConstant { Value.Value: BirLiteral.IntegerLiteral { Value: -2 } },
            } && test.KotlinRuntimeTypeWitness.Value is BirFieldGet { Name.Value: "Item2" }
            && test.KotlinClassifierPredicate.Value is BirFieldGet { Name.Value: "Item3" },
            "a qualified use clears only witness nullability, not its classifier or predicate");
    }

    static void SourceCallWitnessMaterializationSelfTest(ReferenceMetadataIndex refs)
    {
        var witness = KotlinRuntimeTypeWitness.KnownValue(new TypeNode.Fqn("kotlin.String"), null, refs);
        var construction = new BirNew { Type = new TypeNode.Fqn("Generated"), Args = Array.Empty<IBirExpression>(),
            ArgTypes = Array.Empty<TypeNode>(), MemberSignature = OptionalField<TypeNode[]>.Null,
            NullablePendingWitnesses = new[] { witness } };
        var call = new BirCallStatic { Method = "consume", Args = new IBirExpression[] { construction },
            Sig = new TypeNode[] { new TypeNode.Fqn("Generated") }, ArgTypes = OptionalField<TypeNode[]>.Null,
            NullablePendingWitnesses = new[] { (IBirExpression)((BirGraphValue)witness).DeepClone() } };
        var instance = new BirCallInstance { Method = "instance", Recv = call, Args = Array.Empty<IBirExpression>(),
            Sig = OptionalField<TypeNode[]>.Null, MemberSignature = Array.Empty<TypeNode>(),
            NullablePendingWitnesses = new[] { (IBirExpression)((BirGraphValue)witness).DeepClone() } };
        var constrained = new BirConstrainedCall { Method = "invoke", Recv = instance,
            Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(), ArgTypes = Array.Empty<TypeNode>(),
            NullablePendingWitnesses = new[] { (IBirExpression)((BirGraphValue)witness).DeepClone() } };
        var method = SourceMethod("nested", "witness:nested", Array.Empty<BirTypeParameter>(), SourceReturn(constrained));
        var file = SourceFile(method);
        MaterializeCallWitnesses(file, refs);
        SourceCheck(ReferenceEquals(file.Methods.Value[0], method)
            && ReferenceEquals(((BirReturn)method.Body.Value[0]).Value.Value, constrained)
            && ReferenceEquals(constrained.Recv.Value, instance) && ReferenceEquals(instance.Recv.Value, call)
            && ReferenceEquals(call.Args.Value[0], construction), "nested call/declaration occurrences remain owned in place");
        SourceCheck(!construction.NullablePendingWitnesses.IsPresent && construction.Args.Value.Length == 1
            && construction.ArgTypes.Value.SequenceEqual(new[] { KotlinRuntimeTypeWitness.StorageType(refs) }) && construction.MemberSignature.IsNull
            && !call.NullablePendingWitnesses.IsPresent && call.Args.Value.Length == 2 && call.Sig.Value.Length == 2
            && call.ArgTypes.IsNull && !call.MemberSignature.IsPresent
            && !instance.NullablePendingWitnesses.IsPresent && instance.Args.Value.Length == 1
            && instance.Sig.IsNull && !instance.ArgTypes.IsPresent && instance.MemberSignature.Value.Length == 1
            && !constrained.NullablePendingWitnesses.IsPresent && constrained.Args.Value.Length == 1
            && constrained.Sig.Value.Length == 1 && constrained.ArgTypes.Value.Length == 1,
            "all four call forms consume pending postorder without manufacturing absent/null descriptors");
        SourceCheck(!ReferenceEquals(construction.Args.Value[0], witness)
            && !ReferenceEquals(construction.Args.Value[0], call.Args.Value[1]), "witness occurrences are independent");
        MaterializeCallWitnesses(file, refs);
        SourceCheck(construction.Args.Value.Length == 1 && call.Args.Value.Length == 2
            && instance.Args.Value.Length == 1 && constrained.Args.Value.Length == 1,
            "materialized calls cannot append their witnesses again");
    }

    static void SourceGeneratedDelegateSelfTest(ReferenceMetadataIndex refs)
    {
        var test = SourceTest(new TypeNode.Tv("method", 0));
        var target = SourceMethod("generated", "witness:generated", new[] { SourceParameter("U") }, SourceReturn(test));
        target.Generated = true;
        target.SemanticOwner = "DeclaredFactory";
        var construction = new BirNewDelegate {
            Method = "renamed", DeclarationId = target.DeclarationId, CalleeOwner = new TypeNode.Fqn("WitnessProbe"),
            TypeArgs = new TypeNode[] { new TypeNode.Tv("method", 1) },
            FuncType = new TypeNode.Fn(false, new TypeNode.Fqn("kotlin.Boolean"), Array.Empty<TypeNode>()),
        };
        var caller = SourceMethod("caller", "witness:generated-caller", new[] { SourceParameter("A"), SourceParameter("B") }, SourceReturn(construction));
        caller.Ret = construction.FuncType;
        var sameName = SourceMethod("generated", "witness:unrelated", new[] { SourceParameter("U") }, SourceReturn(new BirConstant {
            Type = new TypeNode.Fqn("kotlin.Boolean"), Value = new BirLiteral.BooleanLiteral(false),
        }));
        sameName.Generated = true;
        var sibling = construction with { Method = "generated", DeclarationId = sameName.DeclarationId };
        var external = construction with { Method = "generated", CalleeOwner = new TypeNode.Fqn("WitnessProbe") { KotlinAssembly = "Producer" } };
        var foreign = external with { DeclarationId = "witness:foreign" };
        var linked = construction with { Method = "generated", MemberRef = new BirMemberReference {
            Kind = "method", Assembly = "Producer", DeclaringType = new TypeNode.Fqn("WitnessProbe"), Name = "generated",
            GenericArity = 1, ReturnType = new TypeNode.Fqn("kotlin.Boolean"), CallingConvention = "static", ParameterTypes = Array.Empty<TypeNode>(),
        } };
        BirFunctionDeclaration Other(string id, BirNewDelegate reference) => SourceMethod(id, id,
            new[] { SourceParameter("A"), SourceParameter("B") }, SourceReturn(reference)) with { Ret = reference.FuncType };
        var others = new[] { Other("sibling", sibling), Other("foreign-same-id", external), Other("foreign", foreign), Other("linked", linked) };
        var producer = SourceFile(target, sameName);
        var firstUse = SourceFile(new[] { caller }.Concat(others).ToArray()) with { FileClass = "FirstConsumer" };
        var secondCaller = Other("second", (BirNewDelegate)construction.DeepClone());
        var secondUse = SourceFile(secondCaller) with { FileClass = "SecondConsumer" };
        BirFileDeclaration[] files = [firstUse, producer, secondUse];
        var demand = NullableWitnessDemand.Collect(files, null);
        SourceCheck(demand.Indices(caller.DeclarationId.Value).SequenceEqual(new[] { 1 })
            && demand.Indices(secondCaller.DeclarationId.Value).SequenceEqual(new[] { 1 })
            && others.All(method => demand.Indices(method.DeclarationId.Value).Length == 0), "generated delegate demand follows exact local uses only");

        BirCallStatic Direct(string name, string id) => new() {
            Method = name, Target = BirStaticTarget.Kotlin(id, owner: new TypeNode.Fqn("WitnessProbe")),
            TypeArgs = new TypeNode[] { new TypeNode.Fqn("kotlin.String") }, Args = Array.Empty<IBirExpression>(),
            Ret = new TypeNode.Fqn("kotlin.Boolean"),
        };
        var unrelatedDirect = Direct("generated", sameName.DeclarationId.Value);
        var directCaller = SourceMethod("direct", "witness:direct", Array.Empty<BirTypeParameter>(), SourceReturn(unrelatedDirect));
        secondUse.Methods = new[] { secondCaller, directCaller };
        var surviving = files.Select(file => (BirFileDeclaration)file.DeepClone()).ToArray();
        surviving[^1].Methods.Value[^1].Body = new[] { SourceReturn(Direct("renamed-direct", target.DeclarationId.Value)) };
        var rejected = false;
        try { Apply(surviving, NullableWitnessDemand.Collect(surviving, null), refs, null, null, ProbeKType); }
        catch (InvalidOperationException error) when (error.Message.Contains("'witness:generated' survives outside its delegate construction", StringComparison.Ordinal)) { rejected = true; }
        SourceCheck(rejected, "a renamed direct call cannot survive retirement of its selected declaration");

        var retiredTargets = 0;
        Apply(files, demand, refs, null, retired => {
            SourceCheck(ReferenceEquals(retired, target)
                && ((BirReturn)caller.Body.Value[0]).Value.Value is BirNewClosure
                && ((BirReturn)secondCaller.Body.Value[0]).Value.Value is BirNewClosure,
                "retirement is exact and follows all sibling conversions");
            retiredTargets++;
        }, ProbeKType);
        SourceCheck(retiredTargets == 1 && producer.Methods.Value is [var survivor] && ReferenceEquals(survivor, sameName)
            && ReferenceEquals(((BirReturn)directCaller.Body.Value[0]).Value.Value, unrelatedDirect),
            "only the selected generated declaration was retired; same-spelling direct calls remain bound");
        SourceCheck(others.Zip(new[] { sibling, external, foreign, linked }).All(pair =>
            pair.First.Params.Value.Length == 0 && ReferenceEquals(((BirReturn)pair.First.Body.Value[0]).Value.Value, pair.Second)),
            "unrelated and already selected foreign delegates are not replaced");
        var closure = ((BirReturn)caller.Body.Value[0]).Value.Value as BirNewClosure;
        var secondClosure = (BirNewClosure)((BirReturn)secondCaller.Body.Value[0]).Value.Value;
        SourceCheck(closure?.ClosureType.Value != secondClosure.ClosureType.Value
            && closure?.SynthClass.Value.SemanticOwner.Value == "DeclaredFactory"
            && secondClosure.SynthClass.Value.SemanticOwner.Value == "DeclaredFactory",
            "each consumer file gets its own physical closure without changing the semantic owner");
        SourceCheck(closure?.SynthClass.HasValue == true && closure.SynthClass.Value._syntheticFrameBound.OrDefault()
            && closure.TypeArgs.Value[0] is TypeNode.Tv { Scope: "method", I: 1 }
            && closure.SynthClass.Value.TypeParams.Value.Length == 1 && closure.SynthClass.Value.Fields.Value.Length == 1,
            "generated target's dense frame remains separate from caller method position");
        var operation = (BirIsInstance)((BirReturn)closure.SynthClass.Value.Body.Value[0]).Value.Value;
        SourceCheck(operation.Type.Value is TypeNode.Tv { Scope: "type", I: 0 }
            && ((BirFieldGet)operation.KotlinTypeWitness.Value).Recv.Value is BirFieldGet
            && !ReferenceEquals(operation, test) && !ReferenceEquals(closure.SynthClass.Value.TypeParams.Value[0], target.TypeParams.Value[0]),
            "generated closure owns cloned target body and remapped witness occurrences");

        var reflectedTarget = SourceMethod("generated", target.DeclarationId.Value, new[] { SourceParameter("U") },
            SourceReturn(new BirReflectedType { Operand = new TypeNode.Tv("method", 0) }));
        reflectedTarget.Generated = true;
        reflectedTarget.Ret = new TypeNode.Fqn("kotlin.reflect.KType");
        var reflectType = new TypeNode.Fn(false, reflectedTarget.Ret.Value, Array.Empty<TypeNode>());
        var reflectedUse = Other("reflect", construction with { FuncType = reflectType });
        var reflectedExternalUse = Other("reflect-external", external with { FuncType = reflectType });
        var reflectedDemand = NullableWitnessDemand.Collect([SourceFile(reflectedTarget),
            SourceFile(reflectedUse, reflectedExternalUse) with { FileClass = "ReflectionConsumer" }], null);
        SourceCheck(reflectedDemand.Reflected?.Indices("reflect").SequenceEqual(new[] { 1 }) == true
            && reflectedDemand.Reflected.Indices("reflect-external").Length == 0,
            "reflected witness demand follows the same local declaration edge");

        reflectedTarget.TypeParams = new[] { SourceParameter("U"), SourceParameter("V") };
        reflectedTarget.Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = SourceTest(new TypeNode.Tv("method", 0)) },
            SourceReturn(new BirReflectedType { Operand = new TypeNode.Tv("method", 1) }),
        };
        var concrete = construction with { FuncType = reflectType,
            TypeArgs = new TypeNode[] { new TypeNode.Fqn("kotlin.Int"), new TypeNode.Fqn("kotlin.String") } };
        var concreteUse = Other("reflect-concrete", concrete);
        BirFileDeclaration[] concreteFiles = [SourceFile(reflectedTarget), SourceFile(concreteUse) with { FileClass = "ReflectionConsumer" }];
        TypeNode Kotlin(string name) => new TypeNode.Fqn("kotlin." + name);
        BirFunctionDeclaration Helper(string name, params TypeNode[] parameters) => SourceMethod(name, "witness:" + name, []) with {
            Params = parameters.Select(type => new BirParameter { Type = type }).ToArray(), Ret = reflectedTarget.Ret,
        };
        var helperFile = SourceFile(
            Helper("reflectedWitnessType", Kotlin("Any"), Kotlin("Boolean")),
            Helper("reflectedType", Kotlin("String"), new TypeNode.Nullable(Kotlin("reflect.KClassifier")),
                Kotlin("Boolean"), new TypeNode.Array(Kotlin("reflect.KTypeProjection"))));
        helperFile.FileClass = "DotKt.Runtime.CompilerServices.ReflectedTypeRuntimeKt";
        Apply(concreteFiles, NullableWitnessDemand.Collect(concreteFiles, null), refs, null, null,
            ProbeKType, new SourceHelperBinder([helperFile], null));
        var reflectiveClosure = (BirNewClosure)((BirReturn)concreteUse.Body.Value[0]).Value.Value;
        SourceCheck(reflectiveClosure.Captures.Value is [BirNew { Args.Value: [_, _, _, BirConstant { Value.Value: BirLiteral.NullLiteral }] },
            BirNew { Args.Value: [_, _, _, BirCallStatic { DeclarationId.Value: "witness:reflectedType" }] }],
            "only the reflected selected slot captures a concrete type shape");
    }

    static void SourceCaptureWitnessSelfTest(ReferenceMetadataIndex refs)
    {
        var variable = new TypeNode.Tv("method", 0);
        var closureTest = SourceTest(variable);
        var closureSource = new BirClosureDefinition {
            Name = "WitnessClosure", TypeParams = new[] { SourceParameter("T") }, Fields = Array.Empty<BirCaptureDescriptor>(),
            Params = Array.Empty<BirLambdaParameter>(), Ret = new TypeNode.Fqn("kotlin.Boolean"), Body = new[] { SourceReturn(closureTest) },
        };
        var closure = new BirNewClosure {
            ClosureType = new TypeNode.Fqn("WitnessClosure"), TypeArgs = new TypeNode[] { variable },
            Captures = Array.Empty<IBirExpression>(), SynthClass = closureSource,
        };
        var samTest = SourceTest(new TypeNode.Tv("type", 0));
        var delegated = new BirConstructor { Params = Array.Empty<BirParameter>(), ThisArgs = Array.Empty<IBirExpression>() };
        var initialized = new BirConstructor { Params = Array.Empty<BirParameter>(), Body = Array.Empty<IBirStatement>() };
        var invoke = SourceMethod("invoke", "witness:sam-invoke", Array.Empty<BirTypeParameter>(), SourceReturn(samTest));
        var samSource = new BirClassDefinition {
            Name = "WitnessSam", TypeParams = new[] { SourceParameter("T") }, Fields = Array.Empty<BirFieldDeclaration>(),
            Ctors = new[] { delegated, initialized }, Methods = new[] { invoke }, _syntheticFrameBound = true,
        };
        var sam = new BirNewSam { SamType = new TypeNode.Fqn("WitnessSam"), TypeArgs = new TypeNode[] { variable }, Captures = Array.Empty<IBirExpression>(), SynthClass = samSource };
        var caller = SourceMethod("caller", "witness:captures", new[] { SourceParameter("T") },
            new BirExpressionStatement { Expr = closure }, SourceReturn(sam));
        var file = SourceFile(caller);
        SourceRun(file, refs);
        SourceCheck(ReferenceEquals(closure.SynthClass.Value, closureSource) && ReferenceEquals(sam.SynthClass.Value, samSource)
            && ReferenceEquals(samSource.Methods.Value[0], invoke) && ReferenceEquals(samSource.Ctors.Value[0], delegated), "actual synthetic owner/member identity");
        SourceCheck(closureSource.Fields.Value.Length == 1 && closure.Captures.Value.Length == 1 && closureTest.KotlinTypeWitness.HasValue
            && samSource.Fields.Value.Length == 1 && sam.Captures.Value.Length == 1 && samTest.KotlinTypeWitness.HasValue,
            "source closure and dense SAM capture correspondence");
        SourceCheck(delegated.ThisArgs.Value.Length == 1 && delegated.DelegationSig.Value.Length == 1
            && initialized.PreStmts.Value is [BirSetField] && initialized.Params.Value.Length == 1, "constructor delegation and direct field initialization");

        var generatedTest = SourceTest(new TypeNode.Tv("type", 0));
        var generated = new BirClassDefinition {
            Name = "WitnessGenerated", Generated = true, TypeParams = new[] { SourceParameter("T") },
            Methods = new[] { SourceMethod("test", "witness:generated-type-test", Array.Empty<BirTypeParameter>(), SourceReturn(generatedTest)) },
            Fields = Array.Empty<BirFieldDeclaration>(), Ctors = new[] { new BirConstructor { Params = Array.Empty<BirParameter>(), Body = Array.Empty<IBirStatement>() } },
        };
        var application = new TypeNode.Fqn("WitnessGenerated", [variable]);
        var allocation = new BirNew { Type = application, Args = Array.Empty<IBirExpression>() };
        var externalAllocation = allocation with { Type = application with { KotlinAssembly = "OtherProducer" } };
        var factory = SourceMethod("factory", "witness:factory", [SourceParameter("T")], SourceReturn(allocation)) with { Ret = allocation.Type };
        var externalFactory = SourceMethod("external", "witness:external-factory", [SourceParameter("T")], SourceReturn(externalAllocation)) with { Ret = externalAllocation.Type };
        var generatedFile = SourceFile();
        generatedFile.Types = new IBirTypeDeclaration[] { generated };
        BirFileDeclaration[] files = [SourceFile(factory, externalFactory) with { FileClass = "AllocationConsumer" }, generatedFile];
        var demand = NullableWitnessDemand.Collect(files, null);
        SourceCheck(demand.Indices(factory.DeclarationId.Value).SequenceEqual([0])
            && demand.Indices(externalFactory.DeclarationId.Value).Length == 0, "sibling allocation inherits only the module's generated type demand");
        Apply(files, demand, refs, null, null, ProbeKType);
        SourceCheck(ReferenceEquals(generatedFile.Types.Value[0], generated) && generated.Fields.Value.Length == 1
            && generated.Ctors.Value[0].Params.Value.Length == 1 && allocation.NullablePendingWitnesses.Value.Length == 1
            && !externalAllocation.NullablePendingWitnesses.IsPresent
            && generatedTest.KotlinRuntimeTypeWitness.HasValue, "generated type field/constructor/allocation connected mutation");
    }

    static void SourceSuspendWitnessSelfTest(ReferenceMetadataIndex refs)
    {
        var test = SourceTest(new TypeNode.Tv("type", 0));
        var existing = new BirCaptureDescriptor { Name = Prefix + "0", Binding = new BirLocalBinding(), Type = new TypeNode.Fqn("kotlin.String") };
        var existingValue = new BirLocal { Binding = new BirLocalBinding() };
        var lambda = new BirNewSuspendLambda {
            TypeFrame = "dense", TypeParams = new[] { SourceParameter("U") }, TypeArgs = new TypeNode[] { new TypeNode.Tv("method", 1) },
            _suspendDeclarationTypeArgs = new TypeNode[] { new TypeNode.Tv("type", 0) },
            Captures = new[] { existing }, CapValues = new IBirExpression[] { existingValue }, Body = new[] { SourceReturn(test) },
        };
        var caller = SourceMethod("caller", "witness:suspend", new[] { SourceParameter("A"), SourceParameter("B") }, SourceReturn(lambda));
        var file = SourceFile(caller);
        SourceRun(file, refs);
        SourceCheck(ReferenceEquals(((BirReturn)caller.Body.Value[0]).Value.Value, lambda)
            && ReferenceEquals(lambda.Captures.Value[0], existing) && lambda.Captures.Value.Length == 2
            && lambda.CapValues.Value.Length == 2 && ReferenceEquals(lambda.CapValues.Value[0], existingValue)
            && lambda.Captures.Value[1].Name.Value == Prefix + "0$", "dense suspend positional capture extension and identity");
        SourceCheck(caller.NullableWitnessIndices.Value.SequenceEqual(new[] { 1 })
            && ((BirFieldGet)test.KotlinTypeWitness.Value).Recv.Value is BirLocal denseRead
            && denseRead.Binding.Value == lambda.Captures.Value[1].Binding.Value
            && lambda.CapValues.Value[1] is BirLocal callerRead
            && callerRead.Binding.Value == caller.Params.Value[^1].Binding.Value, "dense suspend source/type and caller/method index spaces");

        var sourceTest = SourceTest(new TypeNode.Tv("method", 4));
        var sourceLambda = new BirNewSuspendLambda {
            TypeArgs = new TypeNode[] { new TypeNode.Tv("method", 0) },
            _suspendDeclarationTypeArgs = new TypeNode[] { new TypeNode.Tv("method", 4) },
            Captures = Array.Empty<BirCaptureDescriptor>(), CapValues = Array.Empty<IBirExpression>(), Body = new[] { SourceReturn(sourceTest) },
        };
        var sourceCaller = SourceMethod("sourceCaller", "witness:source-suspend", new[] { SourceParameter("T") }, SourceReturn(sourceLambda));
        SourceRun(SourceFile(sourceCaller), refs);
        SourceCheck(sourceCaller.NullableWitnessIndices.Value.SequenceEqual(new[] { 0 }) && sourceLambda.Captures.Value.Length == 1
            && ((BirFieldGet)sourceTest.KotlinTypeWitness.Value).Recv.Value is BirLocal sourceRead
            && sourceRead.Binding.Value == sourceLambda.Captures.Value[0].Binding.Value,
            "non-dense suspend uses saved declaration correspondence, not construction index as source identity");
    }

    static void SourceRepresentationWitnessSelfTest(ReferenceMetadataIndex refs)
    {
        var ordinary = SourceTest(new TypeNode.Tv("method", 1));
        var nullable = SourceTest(new TypeNode.Tv("method", 0));
        var method = SourceMethod("represented", "witness:represented", new[] { SourceParameter("T?"), SourceParameter("T") },
            new BirExpressionStatement { Expr = ordinary }, SourceReturn(nullable));
        method.NullableRepresentationFrame = new NullableRepresentationFrame(1, new[] { 0 }, new[] { 1, 0 });
        // Demand was collected in the source frame before physical companion expansion.
        var source = SourceMethod("source", "witness:represented", new[] { SourceParameter("T") }, SourceReturn(SourceTest(new TypeNode.Tv("method", 0))));
        var demand = NullableWitnessDemand.Collect(new[] { SourceFile(source) }, null);
        Apply([SourceFile(method)], demand, refs, null, null, ProbeKType);
        SourceCheck(method.NullableWitnessIndices.Value.SequenceEqual(new[] { 0 }) && method.Params.Value.Length == 1
            && ((BirFieldGet)ordinary.KotlinTypeWitness.Value).Recv.Value is BirLocal
            && nullable.KotlinTypeWitness.Value is BirBinaryOperation { Op.Value: "|",
                Lhs.Value: BirFieldGet { Name.Value: "Item1", Recv.Value: BirLocal },
                Rhs.Value: BirConstant { Value.Value: BirLiteral.IntegerLiteral { Value: 1 } } }
            && nullable.KotlinRuntimeTypeWitness.Value is BirFieldGet { Name.Value: "Item2", Recv.Value: BirLocal }
            && nullable.KotlinClassifierPredicate.Value is BirFieldGet { Name.Value: "Item3", Recv.Value: BirLocal },
            "nullable scalar tests project the corresponding witness fields without constructing a reflected type");
    }
}
