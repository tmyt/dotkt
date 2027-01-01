using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ConstrainedTypeParameterReceiverBinding
{
    internal static void SelfTestSourceCloseOwners()
    {
        var ordinary = new TypeNode.Fqn("Node", new TypeNode[] { new TypeNode.Fqn("kotlin.Int") });
        var projected = new TypeNode.Fqn("Node", new TypeNode[] { new TypeNode.Star() });
        var item = new BirParameter { Name = "item", Type = new TypeNode.Tv("method", 0) };
        var erasedItem = new BirParameter { Name = "erased", Type = new TypeNode.Fqn("object") };
        var projectedItem = new BirParameter { Name = "projected", Type = new TypeNode.Tv("method", 1) };
        var concreteItem = new BirParameter { Name = "item", Type = new TypeNode.Fqn("kotlin.String") };
        BirLocal Receiver(BirParameter parameter = null) => new() { Binding = (parameter ?? item).Binding, Sty = new TypeNode.Fqn("object") };
        BirCallInstance Call(IBirExpression receiver, TypeNode owner = null) => new() {
            Target = BirInstanceTarget.Kotlin(owner ?? new TypeNode.Fqn("Node"), "selected-read"), Method = "read", Recv = OptionalField<IBirExpression>.Of(receiver),
            Args = Array.Empty<IBirExpression>(), TypeArgs = OptionalField<TypeNode[]>.Null,
        };
        var direct = Call(Receiver());
        var closed = Call(Receiver(), new TypeNode.Fqn("Node", new TypeNode[] { new TypeNode.Fqn("kotlin.String") }));
        var native = new BirNativeInstance { Type = new TypeNode.Fqn("Node"), Method = "read", Recv = Receiver() };
        var generic = new BirGenericInstance { Type = new TypeNode.Fqn("Node"), Method = "read", Recv = Receiver() };
        var get = new BirPropertyGet { Type = new TypeNode.Fqn("Node"), Recv = Receiver() };
        var set = new BirPropertySet { Type = new TypeNode.Fqn("Node"), Recv = Receiver(), Value = new BirLocal { Binding = new BirLocalBinding() } };
        var captured = new BirCaptureDescriptor { Name = "item", Binding = new BirLocalBinding(), Type = new TypeNode.Fqn("kotlin.Any") };
        var capture = Call(Receiver()); var suspendedBody = Call(new BirLocal { Binding = captured.Binding });
        var suspend = new BirNewSuspendLambda { Params = Array.Empty<BirLambdaParameter>(),
            Captures = new[] { captured },
            CapValues = new IBirExpression[] { capture },
            Body = new IBirStatement[] { new BirExpressionStatement { Expr = suspendedBody } } };
        var retainedLocal = Receiver(erasedItem); retainedLocal.ErasedValueVariableFact = new TypeNode.Tv("method", 0);
        var retained = Call(retainedLocal);
        var erased = Call(Receiver(projectedItem), ordinary);
        var concrete = Call(new BirLocal { Binding = concreteItem.Binding, Sty = new TypeNode.Tv("method", 0) });
        var expressions = new IBirExpression[] { direct, closed, native, generic, get, set, suspend, retained, erased, concrete };
        var statements = expressions.Select(expression => (IBirStatement)new BirExpressionStatement {
            Expr = OptionalField<IBirExpression>.Of(expression),
        }).ToArray();
        var method = new BirFunctionDeclaration { Name = "use", Ret = new TypeNode.Fqn("kotlin.Unit"),
            TypeParams = new[] { new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { ordinary } },
                new BirTypeParameter { Name = "P" } },
            Params = new[] { item, erasedItem, projectedItem, concreteItem },
            Body = statements, MethodTypeParameterBoundsPre = new SourceBoundsSnapshot(new Dictionary<int, TypeNode[]> {
                [1] = new TypeNode[] { projected },
            }) };
        var ctorInput = new BirParameter { Name = "value", Type = new TypeNode.Tv("type", 2) };
        var typeReceiver = Call(new BirLocal { Binding = ctorInput.Binding }, new TypeNode.Fqn("PairNode"));
        var ownerBound = new TypeNode.Fqn("PairNode", new TypeNode[] { new TypeNode.Tv("type", 0), new TypeNode.Star() });
        var frame = new NullableRepresentationFrame(2, Array.Empty<int>(), new[] { 2, 1, 0 }, storageIndices: new[] { 0 });
        var facts = new SourceTypeFacts(new Dictionary<int, TypeNode[]> { [0] = new TypeNode[] { ownerBound } }).MergeNullableFrame(frame);
        var constructor = new BirConstructor { Params = new[] { ctorInput },
            Body = new IBirStatement[] { new BirExpressionStatement { Expr = typeReceiver } } };
        var owner = new BirClassDefinition { Kind = "class", Name = "PhysicalOwner", KotlinSupertypesPre = facts,
            TypeParams = new[] { new BirTypeParameter { Name = "Storage" }, new BirTypeParameter { Name = "Other" }, new BirTypeParameter { Name = "Source" } },
            Ctors = new[] { constructor } };
        var file = new BirFileDeclaration { FileClass = "Use", Methods = new[] { method }, Types = new IBirTypeDeclaration[] { owner } };
        var parameters = method.Params.Value; var typeParameters = method.TypeParams.Value;
        var argument = set.Value.Value; var capturedValues = suspend.CapValues.Value; var innerBody = suspend.Body.Value;
        CloseOpenOwners(new[] { file });
        if (!ReferenceEquals(method.Body.Value, statements) || !ReferenceEquals(method.Params.Value, parameters)
            || !ReferenceEquals(method.TypeParams.Value, typeParameters) || !ReferenceEquals(file.Methods.Value[0], method)
            || direct.OwnerType.Value != ordinary || direct._erasedConstraintDispatch.Value
            || direct.DeclarationId.Value != "selected-read" || !direct.TypeArgs.IsNull
            || closed.OwnerType.Value is not TypeNode.Fqn { Args: [TypeNode.Fqn { Name: "kotlin.String" }] }
            || native.Type.Value != ordinary || generic.Type.Value != ordinary || get.Type.Value != ordinary || set.Type.Value != ordinary
            || !ReferenceEquals(set.Value.Value, argument) || retained.OwnerType.Value != ordinary
            || erased.OwnerType.Value != projected || !erased._erasedConstraintDispatch.Value
            || concrete.OwnerType.Value is not TypeNode.Fqn { Args: null } || concrete._erasedConstraintDispatch.IsPresent
            || capture.OwnerType.Value != ordinary || suspendedBody.OwnerType.Value is not TypeNode.Fqn { Args: null }
            || !ReferenceEquals(suspend.CapValues.Value, capturedValues)
            || !ReferenceEquals(suspend.Body.Value, innerBody)
            || typeReceiver.OwnerType.Value is not TypeNode.Fqn { Args: [TypeNode.Tv { Scope: "type", I: 2 }, TypeNode.Star] }
            || !typeReceiver._erasedConstraintDispatch.Value || !ReferenceEquals(owner.KotlinSupertypesPre.Value, facts)
            || !method.MethodTypeParameterBoundsPre.HasValue)
            throw new InvalidOperationException("Owning physical owner closing lost bound provenance, actual frames, scope or record identity");
        ScopedCloseOwnersSelfTest();
        ProjectedCloseOwnersSelfTest();
        Console.WriteLine("[source physical owner closing] self-test OK (phase1 owners, retained/projected bounds, physical frame and selected scope)");
    }

    static void ScopedCloseOwnersSelfTest()
    {
        var selected = new TypeNode.Fqn("Twin.Contract") { Assembly = "SelectedProducer" };
        var correct = selected with { Args = [new TypeNode.Fqn("System.String")] };
        var namesake = new TypeNode.Fqn(selected.Name, [new TypeNode.Fqn("System.Int32")]) { Assembly = "NamesakeProducer" };
        BirCallInstance Call(BirParameter receiver) => new() { Target = BirInstanceTarget.Kotlin(selected, "selected-read"), Recv = new BirLocal { Binding = receiver.Binding },
            Method = "read", Args = Array.Empty<IBirExpression>() };
        var wrongInput = new BirParameter { Name = "wrongOnly", Type = new TypeNode.Tv("method", 0) };
        var bothInput = new BirParameter { Name = "twoBounds", Type = new TypeNode.Tv("method", 1) };
        var wrongOnly = Call(wrongInput);
        var twoBounds = Call(bothInput);
        var function = new BirFunctionDeclaration {
            Name = "use", Params = new[] { wrongInput, bothInput }, TypeParams = new[] {
                new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { namesake } },
                new BirTypeParameter { Name = "U", Constraints = new TypeNode[] { namesake, correct } },
            }, Body = new IBirStatement[] {
                new BirExpressionStatement { Expr = wrongOnly }, new BirExpressionStatement { Expr = twoBounds },
            },
        };
        CloseOpenOwners([new BirFileDeclaration { FileClass = "Use", Methods = new[] { function } }]);
        if (!TypeNodeDataEquality.Equal(wrongOnly.OwnerType.Value, selected) || wrongOnly._erasedConstraintDispatch.IsPresent
            || !TypeNodeDataEquality.Equal(twoBounds.OwnerType.Value, correct) || twoBounds._erasedConstraintDispatch.Value
            || twoBounds.DeclarationId.Value != "selected-read")
            throw new InvalidOperationException("Constraint closing used a different same-named TypeDef or lost its selected method");
    }

    static void ProjectedCloseOwnersSelfTest()
    {
        using var refs = ReferenceMetadataIndex.ConstraintAliasTestIndex(out var alias, out var native);
        var first = new TypeNode.Fqn("System.String");
        var second = new TypeNode.Fqn("System.Int64");
        // Materialize both uses from their source positions. The reference
        // declaration's permuted nullable slot is not part of either bound.
        var mapping = new NullableRepresentationTypes(null, null, new Dictionary<string, NullableRepresentationFrame>(),
            policy: new GenericRepresentationPolicy(refs.Vocabulary.Aliases, refs));
        var bound = (TypeNode.Fqn)mapping.Slot(alias with { Args = [first, second] });
        var closed = native with { Args = [first, second] };
        var unrelated = (TypeNode.Fqn)mapping.Slot(alias with { Args = [second, first] });
        var route = ConstrainedReceiverPolicy.SelectOwner([(unrelated, true), (bound, false)], closed, refs);
        if (route.Bound != bound || route.Erased)
            throw new InvalidOperationException("Constraint matching ignored the selected CLR alias argument frame");

        var value = new BirParameter { Name = "value", Type = new TypeNode.Tv("method", 0) };
        var key = new BirParameter { Name = "key", Type = first };
        var read = new BirNativeInstance { Type = native, Recv = new BirLocal { Binding = value.Binding },
            Method = "ContainsKey", Args = new IBirExpression[] { new BirLocal { Binding = key.Binding } } };
        var method = new BirFunctionDeclaration { Name = "probe", TypeParams = new[] {
                new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { bound } },
            }, Params = new[] { value, key },
            Body = new IBirStatement[] { new BirExpressionStatement { Expr = read } } };
        CloseOpenOwners([new BirFileDeclaration { FileClass = "Probe", Methods = new[] { method } }], refs);
        if (!TypeNodeDataEquality.Equal(read.Type.Value, closed) || read._erasedConstraintDispatch.Value)
            throw new InvalidOperationException("Constraint closing copied Kotlin companion arguments into a CLR TypeSpec");
    }
}

sealed partial class ReferenceMetadataIndex
{
    interface ConstraintMetadataAlias<A, NullableA, B> { }

    internal static ReferenceMetadataIndex ConstraintAliasTestIndex(out TypeNode.Fqn alias, out TypeNode.Fqn native)
    {
        var declaration = typeof(ConstraintMetadataAlias<,,>);
        var target = typeof(IDictionary<,>);
        var index = Build(new[] { declaration.Assembly.Location, target.Assembly.Location, typeof(object).Assembly.Location }.Distinct().ToArray());
        var producer = declaration.Assembly.GetName().Name;
        alias = new TypeNode.Fqn("Probe.ConstraintAlias") { KotlinAssembly = producer };
        native = ClrDefinitionType(target);
        var exact = declaration.FullName;
        var metadata = index._snapshot.AssembliesByName[producer].DotKt;
        metadata.AddTypeSpelling(alias.Name, exact, semantic: true);
        metadata.PhysicalTypeKinds[exact] = "interface";
        metadata.AliasesByTypeDef[exact] = new(target.FullName);
        metadata.NullableFrames[exact] = new NullableRepresentationFrame(2, new[] { 0 }, new[] { 0, 2, 1 });
        return index;
    }
}
