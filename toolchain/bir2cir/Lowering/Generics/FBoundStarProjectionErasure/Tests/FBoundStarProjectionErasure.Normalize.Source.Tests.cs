using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    internal static void ScopedPhysicalProjectionSelfTest(ReferenceMetadataIndex refs, TypeNode.Fqn box,
        TypeNode.Fqn stack, TypeNode.Fqn kotlin, TypeNode.Fqn objectNamesake)
    {
        static TypeNode.Fqn Star(TypeNode.Fqn owner) => owner with { Args = [new TypeNode.Star()] };
        foreach (var localAlias in new[] { false, true })
        {
            var root = new BirFileDeclaration { FileClass = "ScopedProjection" };
            if (localAlias)
                root.Types = new IBirTypeDeclaration[] { new BirClassDefinition { Name = box.Name, Kind = "class",
                    TypeParams = new BirTypeParameter[] { new() { Name = "T" } },
                    Attrs = new BirAttribute[] { new() { Attr = new TypeNode.Fqn("kotlin.clr.ClrTypeAlias"),
                        Args = new IBirAttributeValue[] { new BirConstant {
                            Value = new BirLiteral.TextLiteral("System.Span`1"),
                        } },
                    } },
                } };
            var projection = SourceSynthesisTestContext(root, refs).Projection;
            if (projection.Rewrite(Star(box)) != new TypeNode.Fqn("kotlin.Any"))
                throw new InvalidOperationException("A selected foreign TypeDef lost its opaque representation with a Kotlin namesake");
            try
            {
                _ = projection.Rewrite(Star(stack));
                throw new InvalidOperationException("A selected byref-like TypeDef bypassed the foreign projection restriction");
            }
            catch (NotSupportedException e) when (e.Message.Contains("no boxable CLR existential representation", StringComparison.Ordinal)) { }
            if (kotlin != null && (projection.Rewrite(Star(kotlin)) is not TypeNode.Fqn projected
                || projected.KotlinAssembly != kotlin.KotlinAssembly))
                throw new InvalidOperationException("A selected Kotlin TypeDef acquired a foreign namesake's projection");
            if (kotlin != null)
            {
                TypeNode[] args = [ReferenceMetadataIndex.ClrDefinitionType(typeof(string))];
                var source = kotlin with { Args = args };
                var native = box with { Args = args };
                var definitions = root.Types.OrEmpty().ToDictionary(type => type.Name.Value, StringComparer.Ordinal);
                var coreObject = ReferenceMetadataIndex.ClrDefinitionType(typeof(object));
                if (!IsClrAssignable(source, coreObject, definitions, refs))
                    throw new InvalidOperationException("The selected Kotlin class did not widen to its CLR root");
                if (IsClrAssignable(source, native, definitions, refs))
                    throw new InvalidOperationException("An unrelated same-named CLR TypeDef was assignable");
                if (IsClrAssignable(native, objectNamesake, definitions, refs))
                    throw new InvalidOperationException("A selected namesake acquired CLR root assignability");
            }
        }
        var disposable = ReferenceMetadataIndex.ClrDefinitionType(typeof(IDisposable));
        var unrestricted = ReferenceMetadataIndex.ClrDefinitionType(typeof(object));
        BirClassDefinition Constrained(string name, TypeNode bound) => new() {
            Name = name, Kind = "class", TypeParams = new BirTypeParameter[] {
                new() { Name = "T", Constraints = new TypeNode[] { bound, disposable } },
            },
        };
        var split = Constrained("SplitClassBound", objectNamesake);
        var retained = Constrained("RetainedNativeClassBound", objectNamesake);
        retained.Interfaces = new TypeNode[] {
            new TypeNode.Fqn("VarianceScope.RootContract`1", [new TypeNode.Tv("type", 0)]) { Assembly = objectNamesake.Assembly },
        };
        var coreRoot = Constrained("CoreRootBound", unrestricted);
        var constraintProjection = SourceSynthesisTestContext(
            new BirFileDeclaration { FileClass = "ScopedClassBounds", Types = new IBirTypeDeclaration[] { split, retained, coreRoot } },
            refs).Projection;
        if (constraintProjection.StorageFrame(split.Name.Value)?.Interfaces.Length != 1)
            throw new InvalidOperationException("A scoped CLR class constraint was mistaken for the core root");
        if (constraintProjection.StorageFrame(retained.Name.Value) != null)
            throw new InvalidOperationException("A scoped native class bound did not keep interface proofs on the primary slot");
        if (constraintProjection.StorageFrame(coreRoot.Name.Value) != null)
            throw new InvalidOperationException("The actual core root introduced a class-bound storage facet");

        var ordinary = new TypeNode.Tv("type", 0);
        var witness = new TypeNode.Tv("type", 1);
        var classBound = (TypeNode.Fqn)retained.Interfaces.Value.Single();
        var unbounded = ReferenceMetadataIndex.ClrDefinitionType(typeof(IEnumerable<>)) with { Args = [ordinary] };
        var storage = new BirClassDefinition { Name = "SplitStorage", Kind = "class",
            TypeParams = new BirTypeParameter[] { new() { Name = "T" }, new() { Name = "Witness" } },
            Interfaces = new TypeNode[] { classBound, unbounded } };
        var plan = new ProjectedStorageOwner(null, null, null, null, null,
            [new(0, 1, disposable, NativeArgument: true)], null, null, []);
        ProjectNativeInterfaceStorage(storage, plan, refs, new HashSet<string>(), false, _ => null);
        var material = new TypeNode.Tv("method", 1);
        var interfaceRetainsBound = storage.Interfaces.Value[0] == classBound
            && storage.Interfaces.Value[1] == unbounded with { Args = [witness] };
        var methodRetainsBound = ProjectedMethodPlan.NativeUses(classBound, refs, (_, _, _, _) => material) == classBound
            && ProjectedMethodPlan.NativeUses(unbounded, refs, (_, _, _, _) => material) == unbounded with { Args = [material] };
        if (!interfaceRetainsBound || !methodRetainsBound)
            throw new InvalidOperationException($"Selected nominal class bound was discarded (interface={interfaceRetainsBound}, method={methodRetainsBound})");
    }

    internal static void ScopedCarrierNormalizationSelfTest(ReferenceMetadataIndex refs, TypeNode.Fqn left,
        TypeNode.Fqn right, TypeNode.Fqn stdlib)
    {
        if (!refs.TryReferenceExistentialCarrier(left, out var leftPhysical)
            || !refs.TryReferenceExistentialCarrier(right, out var rightPhysical)
            || leftPhysical.Name != rightPhysical.Name || leftPhysical.Assembly != left.KotlinAssembly
            || rightPhysical.Assembly != right.KotlinAssembly || refs.IsReferenceExistentialCarrierOf(left, rightPhysical)
            || refs.IsReferenceExistentialCarrierOf(left, new TypeNode.Fqn(leftPhysical.Name)))
            throw new InvalidOperationException("The selected carrier relation collapsed two TypeDefs with the same spelling");

        BirCast Cast(TypeNode.Fqn operand) => new() {
            Type = left, Sty = left, E = new BirLocal { Binding = new BirLocalBinding(), Sty = operand },
        };
        var matching = Cast(leftPhysical);
        var namesake = Cast(rightPhysical);
        var method = new BirFunctionDeclaration {
            Name = "check", Ret = new TypeNode.Fqn("kotlin.Unit"), Params = Array.Empty<BirParameter>(),
            Body = new IBirStatement[] { new BirExpressionStatement { Expr = matching }, new BirExpressionStatement { Expr = namesake } },
        };
        var root = new BirFileDeclaration { FileClass = "CarrierUse", Methods = new[] { method } };
        var context = SourceSynthesisTestContext(root, refs);
        var types = CarrierTypeContext.ForSource(context.Demand.Preparation, refs);
        if (ProjectConstructedArguments(left, left, types) is not { Count: 1 }
            || ProjectConstructedArguments(left, right, types) != null)
            throw new InvalidOperationException("Constructed argument projection crossed a same-named declaration boundary");
        NormalizeInnerFactoryLocalsSource(method, new SourceRewriteState(context, (_, _) => null));
        if (matching.Type.Value != leftPhysical || namesake.Type.Value != left)
            throw new InvalidOperationException("Carrier cast normalization lost the selected assembly or used the operand's namesake");

        var constrainedView = left with { Args = [new TypeNode.Star()] };
        var constrainedReceiver = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Tv("method", 0) };
        var constrained = new BirCallInstance { Target = BirInstanceTarget.Lowered(left), Recv = constrainedReceiver };
        BindProjectedConstraintMemberSource(constrained, null, [new BirTypeParameter {
            Constraints = new TypeNode[] { right with { Args = constrainedView.Args }, constrainedView },
        }], new SourceRewriteState(context, (_, _) => null));
        if (constrained.OwnerType.Value != constrainedView)
            throw new InvalidOperationException("Projected constraint dispatch discarded the selected declaration scope");

        var vocabulary = new TypeNode.Fqn("CarrierScope.Box", [new TypeNode.Fqn("kotlin.Any")]);
        var child = new TypeNode.Fqn("Child");
        var declarations = new Dictionary<string, IBirTypeDeclaration> {
            [child.Name] = new BirClassDefinition { Name = child.Name, Kind = "class", Base = stdlib },
        };
        var withStdlib = CarrierTypeContext.ForSource(declarations, refs);
        if (ProjectConstructedArguments(child, vocabulary, withStdlib) is not [TypeNode.Fqn { Name: "kotlin.String" }]
            || ProjectConstructedArguments(left, vocabulary, withStdlib) != null)
            throw new InvalidOperationException("Scope-free stdlib vocabulary did not select the stdlib TypeDef exclusively");
        declarations[vocabulary.Name] = new BirClassDefinition { Name = vocabulary.Name, Kind = "class" };
        if (ProjectConstructedArguments(child, vocabulary, withStdlib) != null)
            throw new InvalidOperationException("A local type with the same spelling was mistaken for the stdlib TypeDef");
    }

    internal static void NormalizationSourceSelfTest()
    {
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Owning carrier normalization: " + message); }

        var ownerVariable = new TypeNode.Tv("type", 0);
        var methodVariable = new TypeNode.Tv("method", 1);
        var carrier = new TypeNode.Fqn("IteratorCarrier") { Assembly = "Producer" };
        var parameter = new TypeNode.Fqn("System.Collections.Generic.IEnumerable", new[] { methodVariable });
        var function = new TypeNode.Fn(false, carrier, [parameter], ownerVariable, "System.Func", [ownerVariable]);
        var closed = SubstituteDeclarationTypeArguments(function, [methodVariable], [new TypeNode.Fqn("System.String"), ownerVariable]);
        Require(closed.Equals(new TypeNode.Fn(false, carrier, [parameter with { Args = [ownerVariable] }],
            methodVariable, function.Clr, [methodVariable])), "nested function result lost its exact carrier or re-substituted caller variables");

        var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var logical = new TypeNode.Fqn("Box", new TypeNode[] { new TypeNode.Fqn("kotlin.String") });
        var physical = new TypeNode.Fqn("Box$star");
        var integer = new TypeNode.Fqn("kotlin.Int");
        BirLocal Read(TypeNode type) => new() { Binding = new BirLocalBinding(), Sty = type };
        BirVariable Variable(string name, TypeNode type, IBirExpression init) => new() {
            Name = name, Type = type, Init = OptionalField<IBirExpression>.Of(init),
        };
        BirFunctionDeclaration Method(string name, TypeNode result, params IBirStatement[] statements) => new() {
            Name = name, DeclarationId = name, Static = true, Params = Array.Empty<BirParameter>(), Ret = result, Body = statements,
        };
        var projected = new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn("External")),
            Method = "factory",
            Ret = physical, Args = Array.Empty<IBirExpression>() };
        var second = Variable("second", logical, projected);
        var firstRead = new BirLocal { Binding = second.Binding, Sty = logical };
        var first = Variable("first", logical, firstRead);
        var widerInit = (BirCallStatic)projected.DeepClone();
        var nullableAny = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"));
        var wider = Variable("wider", nullableAny, widerInit);
        var operand = new BirLocal { Binding = first.Binding, Sty = logical };
        var cast = new BirCast { Type = logical, Sty = logical, E = OptionalField<IBirExpression>.Of(operand) };
        var nested = Method("nested", integer, new BirReturn { Value = OptionalField<IBirExpression>.Of(
            new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(1) }) });
        var provider = Method("provider", logical, first, second, wider,
            new BirLocalFunction { Id = "nested", Decl = nested },
            new BirReturn { Value = OptionalField<IBirExpression>.Of(cast) });
        var call = new BirCallStatic {
            Target = BirStaticTarget.Kotlin("provider", owner: new TypeNode.Fqn("Normalization")),
            Method = "provider",
            Ret = logical, Args = Array.Empty<IBirExpression>() };
        var consumer = Method("consumer", logical, new BirReturn { Value = OptionalField<IBirExpression>.Of(call) });
        var staticProvider = Method("staticProvider", logical,
            new BirReturn { Value = OptionalField<IBirExpression>.Of(Read(physical)) });
        var staticCall = new BirCallStatic {
            Target = BirStaticTarget.Kotlin("staticProvider", owner: new TypeNode.Fqn("Normalization"), calleeOwner: new TypeNode.Fqn("Normalization")),
            Method = "staticProvider",
            Ret = logical, DynRet = logical, Args = Array.Empty<IBirExpression>() };
        var staticConsumer = Method("staticConsumer", logical,
            new BirReturn { Value = OptionalField<IBirExpression>.Of(staticCall) });
        var importedOwner = new TypeNode.Fqn("Normalization") { Assembly = "Imported" };
        var importedCall = new BirCallStatic {
            Target = BirStaticTarget.Kotlin("staticProvider", owner: importedOwner, calleeOwner: importedOwner),
            Method = "staticProvider",
            Ret = logical, DynRet = logical, Args = Array.Empty<IBirExpression>() };
        var importedConsumer = Method("importedConsumer", logical,
            new BirReturn { Value = OptionalField<IBirExpression>.Of(importedCall) });
        var factoryType = new TypeNode.Fqn("Factory");
        var instanceProvider = Method("instanceProvider", logical,
            new BirReturn { Value = OptionalField<IBirExpression>.Of(Read(physical)) });
        instanceProvider.Static = false;
        var factoryParameter = new BirParameter { Name = "factory", Type = factoryType };
        var instanceCall = new BirCallInstance { Target = BirInstanceTarget.Kotlin(factoryType, "instanceProvider"), Method = "instanceProvider",
            Ret = logical, DynRet = OptionalField<TypeNode>.Null, Args = Array.Empty<IBirExpression>(),
            Recv = new BirLocal { Binding = factoryParameter.Binding, Sty = factoryType } };
        var instanceConsumer = Method("instanceConsumer", logical,
            new BirReturn { Value = OptionalField<IBirExpression>.Of(instanceCall) });
        instanceConsumer.Params = new[] { factoryParameter };
        var derivedType = new TypeNode.Fqn("DerivedFactory");
        var derivedParameter = new BirParameter { Name = "factory", Type = derivedType };
        var inheritedCall = new BirCallInstance { Target = BirInstanceTarget.Kotlin(derivedType, "instanceProvider"),
            Method = "instanceProvider", Ret = logical, DynRet = logical, Args = Array.Empty<IBirExpression>(),
            Recv = new BirLocal { Binding = derivedParameter.Binding, Sty = derivedType } };
        var inheritedConsumer = Method("inheritedConsumer", logical,
            new BirReturn { Value = OptionalField<IBirExpression>.Of(inheritedCall) });
        inheritedConsumer.Params = new[] { derivedParameter };
        var constructorLocal = Variable("ctor", logical, Read(physical));
        var constructor = new BirConstructor { Params = Array.Empty<BirParameter>(), Body = new IBirStatement[] { constructorLocal } };
        var owner = new BirClassDefinition { Name = "Box", Kind = "class", Vis = "public",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = Array.Empty<BirFunctionDeclaration>(),
            Ctors = new[] { constructor }, Interfaces = Array.Empty<TypeNode>() };
        var logicalArray = new TypeNode.Array(logical);
        var physicalArray = new TypeNode.Array(physical);
        var arrayFactory = new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn("External")),
            Method = "arrayFactory",
            Ret = physicalArray, Args = Array.Empty<IBirExpression>() };
        var array = Variable("array", logicalArray, arrayFactory);
        var read = new BirArrayGet { Array = new BirLocal { Binding = array.Binding, Sty = logicalArray },
            Index = OptionalField<IBirExpression>.Of(new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(0) }),
            Elem = logical };
        var element = Variable("element", logical, read);
        var arrays = Method("arrays", logicalArray, array, element,
            new BirReturn { Value = new BirLocal { Binding = array.Binding, Sty = logicalArray } });
        var factory = new BirClassDefinition { Name = "Factory", Kind = "class", Vis = "public",
            Methods = new[] { instanceProvider }, Interfaces = Array.Empty<TypeNode>() };
        var derived = new BirClassDefinition { Name = "DerivedFactory", Kind = "class", Vis = "public", Base = factoryType,
            Methods = Array.Empty<BirFunctionDeclaration>(), Interfaces = Array.Empty<TypeNode>() };
        var root = new BirFileDeclaration { FileClass = "Normalization", Types = new IBirTypeDeclaration[] { owner, factory, derived },
            Methods = new[] { consumer, provider, staticConsumer, staticProvider, importedConsumer, instanceConsumer, inheritedConsumer, arrays } };
        var context = SourceSynthesisTestContext(root, refs);
        context.Owners["Box"].Needed = true;
        var state = new SourceRewriteState(context, (_, _) => null);
        state.ProjectionFact(projected, logical);
        state.ProjectionFact(widerInit, logical);
        state.ArrayProjection(arrayFactory, logical);
        var originalMethods = root.Methods.Value;
        var originalBody = provider.Body.Value;
        NormalizeSourceFixedPoint(new[] { root }, state, Array.Empty<SharedSyntheticSynthesis.CellStorage>());
        Require(wider.Type.Value == nullableAny, "initializer projection narrowed a wider declared local");
        Require(first.Type.Value == physical && second.Type.Value == physical && firstRead.Sty.Value == physical
            && cast.Type.Value == physical && cast.Sty.Value == physical && provider.Ret.Value == physical
            && ReferenceEquals(cast.E.Value, operand) && ReferenceEquals(provider.Body.Value, originalBody)
            && ReferenceEquals(root.Methods.Value, originalMethods),
            "reverse local propagation, post-order cast binding or original declaration/operand ownership changed");
        Require(nested.Ret.Value == integer && provider.RetKotlinType.HasValue
            && state.ProjectedType(firstRead)?.Name == "Box" && constructorLocal.Type.Value == physical,
            "local-function return filtering, semantic local projection, first-writer return fact or constructor locals changed");
        Require(call.Sty.Value == physical && call.Ret.Value == physical && consumer.Ret.Value == physical
            && staticCall.Sty.Value == physical && staticCall.Ret.Value == physical && staticCall.DynRet.Value == physical
            && instanceCall.Sty.Value == physical && instanceCall.Ret.Value == physical && instanceCall.DynRet.IsNull
            && instanceConsumer.Ret.Value == physical && staticConsumer.Ret.Value == physical,
            "selected declaration return fixed point, mandatory sty or explicit-null dynRet preservation changed");
        Require(importedCall.Ret.Value == logical && importedCall.DynRet.Value == logical,
            "a static call with a selected external declaration took the return carrier of a local namesake");
        Require(inheritedCall.Sty.OrDefault() == physical && inheritedCall.Ret.Value == physical
            && inheritedCall.DynRet.Value == physical && inheritedConsumer.Ret.Value == physical,
            "a derived receiver lost its selected inherited declaration's normalized return");
        Require(array.Type.Value == physicalArray && element.Type.Value == physical && arrays.Ret.Value == physicalArray
            && element.Init.Value is BirCast { E.Value: BirArrayGet current } && ReferenceEquals(current, read)
            && state.ProjectedRead(read),
            "array projection, live replacement ownership or array-return propagation changed");
        var stable = root.DeepClone();
        NormalizeSourceFixedPoint(new[] { root }, state, Array.Empty<SharedSyntheticSynthesis.CellStorage>());
        Require(root.StructurallyEquals(stable), "repeated normalization did not stabilize");

        // Constructor and suspend bodies participate in local normalization,
        // but do not acquire a function-declaration return inference contract.
        var suspendLocal = Variable("suspend", logical, Read(physical));
        var suspend = new BirNewSuspendLambda { Params = Array.Empty<BirLambdaParameter>(), Body = new IBirStatement[] { suspendLocal } };
        NormalizeInnerFactoryLocalsSource(suspend, state);
        Require(suspendLocal.Type.Value == physical, "suspend callable body lost local normalization");
        var late = Method("late", integer);
        NormalizeInnerFactoryLocalsSource(late, state);
        var lateLocal = Variable("late", logical, Read(physical));
        late.Body = new IBirStatement[] { lateLocal };
        NormalizeInnerFactoryLocalsSource(late, state);
        Require(lateLocal.Type.Value == physical && late.Ret.Value == integer,
            "an earlier empty-body visit cached a normalization decision or changed an unrelated return");
        var exact = new BirCast { Type = logical, _exactBridgeCast = true,
            E = OptionalField<IBirExpression>.Of(Read(physical)) };
        var exactMethod = Method("exact", logical, new BirReturn { Value = OptionalField<IBirExpression>.Of(exact) });
        NormalizeInnerFactoryLocalsSource(exactMethod, state);
        Require(ReferenceEquals(exact.Type.Value, logical) && exactMethod.Ret.Value == logical,
            "normalization erased an explicitly protected exact cast");
        NormalizationSourceWorklistSelfTest(refs);
        OwnerConstrainedMethodLowering.Reset(refs);
        Console.WriteLine("[owning carrier normalization] self-test OK (live post-order/fixed points, ctor/suspend bodies, ID/fallback calls, presence and identities)");
    }

    static void NormalizationSourceWorklistSelfTest(ReferenceMetadataIndex refs)
    {
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Owning normalization worklist: " + message); }
        var integer = new TypeNode.Fqn("kotlin.Int");
        var unit = new TypeNode.Fqn("kotlin.Unit");
        var logical = new TypeNode.Fqn("WorklistBox", new TypeNode[] { new TypeNode.Fqn("kotlin.String") });
        BirLocal Read(TypeNode type) => new() { Binding = new BirLocalBinding(), Sty = type };
        BirVariable Variable(string name, TypeNode type, IBirExpression value) => new() {
            Name = name, Type = type, Init = OptionalField<IBirExpression>.Of(value),
        };
        BirConstant One() => new() { Type = integer, Value = new BirLiteral.IntegerLiteral(1) };
        BirFunctionDeclaration Method(TypeNode result, params IBirStatement[] body) => new() {
            Name = "worklist", Ret = result, Params = Array.Empty<BirParameter>(), Body = body,
        };
        var getter = new BirFunctionDeclaration { Name = "source_get", DeclarationId = "worklist-get", Vis = "private",
            PropertyName = "value", PropertyAccessor = "get", PropertyAssociation = "WorklistBox:field:value",
            Params = Array.Empty<BirParameter>(), Ret = integer,
            Body = new IBirStatement[] { new BirReturn { Value = One() } } };
        var setter = new BirFunctionDeclaration { Name = "source_set", DeclarationId = "worklist-set", Vis = "private",
            PropertyName = "value", PropertyAccessor = "set", PropertyAssociation = "WorklistBox:field:value",
            Params = new[] { new BirParameter { Name = "value", Type = integer } }, Ret = unit, Body = Array.Empty<IBirStatement>() };
        var field = new BirFieldDeclaration { Name = "value", Type = integer };
        var storage = LocalFieldDefinitions.IdentityOf(field);
        storage.ProjectedGetter = RuntimeMethodDefinitions.IdentityOf(getter);
        storage.ProjectedSetter = RuntimeMethodDefinitions.IdentityOf(setter);
        storage.ProjectedGetter.ProjectedField = storage;
        storage.ProjectedSetter.ProjectedField = storage;
        var definition = new BirClassDefinition { Name = "WorklistBox", Kind = "class", Vis = "public",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { getter, setter },
            Fields = new[] { field } };
        var root = new BirFileDeclaration { FileClass = "Worklist", Types = new IBirTypeDeclaration[] { definition } };
        var context = SourceSynthesisTestContext(root, refs);
        var owner = context.Owners["WorklistBox"];
        SynthesizeSource(owner, context);
        var physical = new TypeNode.Fqn(owner.ErasedName);
        var state = new SourceRewriteState(context, (_, _) => null);

        // There are no inferred locals to trigger a second iteration. The
        // enclosing safe cast must observe the child cast after postorder binding.
        var inner = new BirCast { Type = logical, E = OptionalField<IBirExpression>.Of(Read(physical)) };
        var outer = new BirInstanceOrNull { Type = logical, E = OptionalField<IBirExpression>.Of(inner) };
        var nested = Method(logical, new BirReturn { Value = OptionalField<IBirExpression>.Of(outer) });
        NormalizeInnerFactoryLocalsSource(nested, state);
        Require(inner.Type.Value == physical && outer.Type.Value == physical && nested.Ret.Value == physical
            && ReferenceEquals(outer.E.Value, inner), "nested type operation required an extra local-propagation iteration");

        foreach (var (declared, result) in new (TypeNode, TypeNode)[] {
            (new TypeNode.Nullable(logical), physical), (new TypeNode.Oblivious(logical), physical),
            (new TypeNode.Array(new TypeNode.Projection("out", logical)), new TypeNode.Array(physical)),
        })
        {
            var shaped = Method(declared, new BirReturn { Value = OptionalField<IBirExpression>.Of(Read(result)) });
            NormalizeInnerFactoryLocalsSource(shaped, state);
            Require(shaped.Ret.Value == result && shaped.RetKotlinType.Value == declared,
                "return eligibility or the first-writer Kotlin result fact lost a projection/nullability shell");
        }

        var logicalArray = new TypeNode.Array(logical);
        var physicalArray = new TypeNode.Array(physical);
        var arrayProducer = new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Worklist")),
            Method = "array",
            Args = Array.Empty<IBirExpression>(), Ret = physicalArray };
        state.ArrayProjection(arrayProducer, logical);
        var a = Variable("a", logical, Read(physical));
        var b = Variable("b", logical, new BirLocal { Binding = a.Binding, Sty = logical });
        var array = Variable("array", logicalArray, arrayProducer);
        var indexArgument = new BirLocal { Binding = b.Binding, Sty = logical };
        var index = new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Worklist")),
            Method = "index", Ret = integer,
            Args = new IBirExpression[] { indexArgument } };
        var read = new BirArrayGet { Array = new BirLocal { Binding = array.Binding, Sty = logicalArray },
            Index = OptionalField<IBirExpression>.Of(index), Elem = logical };
        var use = new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(read) };
        var reverse = Method(integer, array, use, b, a);
        NormalizeInnerFactoryLocalsSource(reverse, state);
        Require(use.Expr.Value is BirCast replacement && ReferenceEquals(replacement.E.Value, read)
            && ReferenceEquals(read.Index.Value, index) && ReferenceEquals(index.Args.Value.Single(), indexArgument)
            && indexArgument.Sty.Value == physical && state.ProjectedRead(read),
            "next iteration did not recollect the live descendants moved below the array-read replacement");
        var occurrences = 0;
        reverse.Visit(node => { if (ReferenceEquals(node, indexArgument)) occurrences++; });
        Require(occurrences == 1, "recollection duplicated a continuing descendant");

        var slots = context.Declarations.Slots(owner).Values.ToDictionary(row => row.Original, row => row);
        var selectedGet = slots[context.Bindings.GetCapturedSource(getter)].Slot.Name.Value;
        var selectedSet = slots[context.Bindings.GetCapturedSource(setter)].Slot.Name.Value;
        // These current source owners already own value carriers. Do not
        // disable the representation policy to make an artificial late-only
        // selection clock. The normalizer must nevertheless bind every pending
        // access and update its actual receiver local in the same owning walk.
        Require(context.Projection.RequiresKotlinValueCarrier(logical), "source-generic value-slot policy was not active");
        foreach (var kind in new[] { "field", "lateinitGet", "setFieldExpr", "setField", "callInstance", "newBoundDelegate" })
        {
            var receiverSlot = Variable("receiver", logical, Read(physical));
            var receiver = new BirLocal { Binding = receiverSlot.Binding, Sty = logical };
            BirGraphValue access = kind switch {
                "field" => new BirFieldGet { OwnerType = logical, Name = "value", Recv = receiver, Ret = integer },
                "lateinitGet" => new BirLateinitGet { OwnerType = logical, Name = "value", Recv = receiver, Ret = integer },
                "setFieldExpr" => new BirFieldSetExpression { OwnerType = logical, Name = "value", Recv = receiver, Value = One(), Ret = unit },
                "setField" => new BirSetField { OwnerType = logical, Name = "value", Recv = receiver, Value = One() },
                "callInstance" => new BirCallInstance { Target = BirInstanceTarget.Kotlin(logical, "worklist-get"), Method = "source_get",
                    Recv = receiver, Args = Array.Empty<IBirExpression>(), Ret = integer,
                    PropertyName = "value", PropertyAccessor = "get" },
                _ => new BirNewBoundDelegate { OwnerType = logical, Method = "source_get", DeclarationId = "worklist-get",
                    Recv = receiver, Sig = Array.Empty<TypeNode>(), CalleeRet = integer,
                    FuncType = new TypeNode.Fn(false, integer, Array.Empty<TypeNode>()) },
            };
            if (access is BirFieldGet or BirLateinitGet or BirFieldSetExpression or BirSetField)
                LocalFieldDefinitions.Select(access, field);
            Require(receiver.Sty.Value == logical, kind + " did not start with the authored logical receiver");
            var statement = access is IBirStatement direct ? direct
                : new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of((IBirExpression)access) };
            var method = Method(integer, receiverSlot, statement);
            NormalizeInnerFactoryLocalsSource(method, state);
            Require(receiver.Sty.Value == physical, kind + " receiver local was not normalized on its actual occurrence");
            var selected = method.Body.Value[1] is BirExpressionStatement expression ? (BirGraphValue)expression.Expr.Value
                : (BirGraphValue)method.Body.Value[1];
            var expected = kind is "setField" or "setFieldExpr" ? selectedSet : selectedGet;
            if (selected is BirNewBoundDelegate bound)
                Require(bound.OwnerType.Value == physical && bound.CalleeOwner.Value == physical && bound.Method.Value == expected
                    && ReferenceEquals(bound.Recv.Value, receiver), "bound delegate target did not follow its normalized receiver");
            else Require(selected is BirCallInstance call && call.OwnerType.Value == physical && call.Method.Value == expected
                    && ReferenceEquals(call.Recv.Value, receiver), kind + " did not bind after receiver-local normalization");
        }
    }
}
