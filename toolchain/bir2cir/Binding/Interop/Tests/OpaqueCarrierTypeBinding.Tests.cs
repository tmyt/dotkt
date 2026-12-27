using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class OpaqueCarrierTypeBinding
{
    internal static void SelfTest()
    {
        var source = new TypeNode.Fqn("Carrier.Outer.Inner", new TypeNode[] {
            new TypeNode.Tv("method", 1), new TypeNode.Tv("method", 0),
        }) { Classifier = new TypeNode.SourceClassifier("Carrier", new[] { "Outer" }, "Inner") };
        var physical = source with { Name = "Carrier.Outer`1+Inner`2" };
        var frozen = physical with { ProducerRelative = true };
        var imported = physical with { KotlinAssembly = "Producer" };
        const string closureName = "Carrier.Outer.Closure";
        const string samName = "Carrier.Outer.Sam";
        var dispatch = new TypeNode.Fqn("Carrier.Outer`1") { ProducerRelative = true };
        var externalOwner = new TypeNode.Fqn(dispatch.Name, [source]);
        var externalDeclaration = new TypeNode.Fqn("Carrier.Outer");
        var localNames = new Dictionary<string, string>(StringComparer.Ordinal) {
            [source.Name] = physical.Name,
            ["Carrier.Outer"] = dispatch.Name,
            [closureName] = "Carrier.Outer`1+Closure",
            [samName] = "Carrier.Outer`1+Sam",
            [externalOwner.Name] = externalOwner.Name,
        };
        var defaultSource = new BirValueBlock {
            Type = source,
            Stmts = new IBirStatement[] { new BirSourcePoint { Span = new BirSourceSpan { F = "producer.kt", L = 12 } } },
            Result = new BirClassReference { Type = source },
        };
        var parameter = new BirParameter {
            Name = "input", Type = source, KotlinType = source,
            Attrs = new[] { DefaultBirCarrier.Create(0, defaultSource) },
        };
        var closure = new BirNewClosure {
            ClosureType = new TypeNode.Fqn(closureName), Method = "invoke", Captures = Array.Empty<IBirExpression>(),
            FuncType = new TypeNode.Fn(false, source, Array.Empty<TypeNode>()),
            SynthClass = new BirClosureDefinition {
                Name = closureName, Fields = new[] { new BirCaptureDescriptor { Name = "captured", Type = source } },
                Params = Array.Empty<BirLambdaParameter>(), Ret = source,
                Body = new IBirStatement[] { new BirReturn { Value = new BirClassReference { Type = new TypeNode.Fqn(closureName) } } },
            },
        };
        var sam = new BirNewSam {
            SamType = new TypeNode.Fqn(samName), Captures = Array.Empty<IBirExpression>(),
            SynthClass = new BirClassDefinition { Name = samName, Kind = "class",
                Fields = new[] { new BirFieldDeclaration { Name = "captured", Type = source } },
                Methods = Array.Empty<BirFunctionDeclaration>(),
            },
        };
        var inline = new BirInlinePayload {
            V = 1, Fqn = "Carrier.Outer.inline", Owner = "Carrier.Outer", Static = false,
            FileClass = OptionalField<string>.Null, Recv = "dispatch",
            TypeParams = new[] { new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { source } } },
            Params = new[] { parameter }, Ret = source, RetSuspendFnTypePre = source,
            Body = new IBirStatement[] {
                new BirVariable { Name = "inner", Type = source },
                new BirExpressionStatement { Expr = closure }, new BirExpressionStatement { Expr = sam },
                new BirLocalFunction { Id = "nested", Decl = new BirFunctionDeclaration {
                    Name = "nested", Params = new[] { parameter }, Body = Array.Empty<IBirStatement>(),
                } },
                new BirExpressionStatement { Expr = new BirCallStatic {
                    Target = BirStaticTarget.Lowered(externalOwner).Bound(
                        new BirMemberReference { Assembly = "Native", Kind = "method",
                        DeclaringType = externalOwner, Name = "read", GenericArity = 0, CallingConvention = "static",
                        ParameterTypes = Array.Empty<TypeNode>(), ReturnType = externalDeclaration }),
                    Method = "read", Args = Array.Empty<IBirExpression>(),
                } },
            },
            Lifted = new[] { new BirFunctionDeclaration {
                Name = "lift", Params = new[] { new BirParameter { Type = source, NullableGeneric = source } },
                Ret = source, NullableGenericRet = source, Body = Array.Empty<IBirStatement>(),
            } },
        };
        var untouched = inline.DeepClone();
        foreach (var codec in new[] { BirCarrier.JsonV1, BirCarrier.MessagePackV1 })
        {
            var occurrence = ExecutableBirCodec.ReadInline(codec, ExecutableBirCodec.EncodeInline(codec, inline));
            var parameters = occurrence.Params.Value;
            var actualParameter = parameters[0];
            BindExecutablePayload(occurrence, localNames);
            Require(ReferenceEquals(parameters, occurrence.Params.Value)
                && ReferenceEquals(actualParameter, occurrence.Params.Value[0])
                && TypeNodeDataEquality.Equal(actualParameter.Type.Value, source)
                && TypeNodeDataEquality.Equal(actualParameter.KotlinType.Value, source)
                && TypeNodeDataEquality.Equal(occurrence.ParameterStorage.Value[0], frozen)
                && TypeNodeDataEquality.Equal(((BirValueBlock)DefaultBirCarrier.OfParameter(actualParameter)).Type.Value, frozen),
                "inline binding conflated the overload signature, storage type or omitted argument");
            var actualClosure = (BirNewClosure)((BirExpressionStatement)occurrence.Body.Value[1]).Expr.Value;
            var actualSam = (BirNewSam)((BirExpressionStatement)occurrence.Body.Value[2]).Expr.Value;
            var nestedParameter = ((BirLocalFunction)occurrence.Body.Value[3]).Decl.Value.Params.Value[0];
            var selectedReference = ((BirCallStatic)((BirExpressionStatement)occurrence.Body.Value[4]).Expr.Value).MemberRef.Value;
            Require(TypeNodeDataEquality.Equal(selectedReference.DeclaringType.Value, externalOwner with { Args = [frozen] })
                && TypeNodeDataEquality.Equal(selectedReference.ReturnType.Value, externalDeclaration),
                "publishing an executable carrier rewrote the selected CLR declaration instead of only its type arguments");
            Require(TypeNodeDataEquality.Equal(occurrence.Ret.Value, frozen)
                && TypeNodeDataEquality.Equal(occurrence.DispatchType.Value, dispatch)
                && TypeNodeDataEquality.Equal(((BirValueBlock)DefaultBirCarrier.OfParameter(nestedParameter)).Type.Value, frozen)
                && TypeNodeDataEquality.Equal(((BirVariable)occurrence.Body.Value[0]).Type.Value, frozen)
                && TypeNodeDataEquality.Equal(occurrence.TypeParams.Value[0].Constraints.Value[0], frozen)
                && TypeNodeDataEquality.Equal(actualClosure.SynthClass.Value.Fields.Value[0].Type.Value, frozen)
                && TypeNodeDataEquality.Equal(actualSam.SynthClass.Value.Fields.Value[0].Type.Value, frozen)
                && actualClosure.ClosureType.Value is TypeNode.Fqn { Name: closureName }
                && actualSam.SamType.Value is TypeNode.Fqn { Name: samName }
                && actualClosure.SynthClass.Value.Name.Value == closureName
                && actualSam.SynthClass.Value.Name.Value == samName
                && TypeNodeDataEquality.Equal(occurrence.RetSuspendFnTypePre.Value, source)
                && occurrence.FileClass.IsNull,
                "typed carrier lost physical nested binding, carried synthetic identity, frozen facts or presence");
            Require(ExecutableLocalBindings.AlphaEquivalent(occurrence,
                ExecutableBirCodec.ReadInline(codec, ExecutableBirCodec.EncodeInline(codec, occurrence))), "bound executable payload did not retain its declared codec content");
            BindImportedExecutablePayload(occurrence, "Producer");
            Require(TypeNodeDataEquality.Equal(selectedReference.DeclaringType.Value, externalOwner with { Args = [imported] })
                && TypeNodeDataEquality.Equal(selectedReference.ReturnType.Value, externalDeclaration),
                "importing an executable carrier lost the selected CLR declaration or its constructed owner arguments");
            Require(TypeNodeDataEquality.Equal(occurrence.Ret.Value, imported)
                && TypeNodeDataEquality.Equal(((BirVariable)occurrence.Body.Value[0]).Type.Value, imported)
                && TypeNodeDataEquality.Equal(occurrence.ParameterStorage.Value[0], imported)
                && TypeNodeDataEquality.Equal(occurrence.Lifted.Value[0].Params.Value[0].NullableGeneric.Value, imported)
                && TypeNodeDataEquality.Equal(occurrence.Lifted.Value[0].NullableGenericRet.Value, imported)
                && TypeNodeDataEquality.Equal(occurrence.DispatchType.Value, dispatch with { ProducerRelative = null, KotlinAssembly = "Producer" })
                && TypeNodeDataEquality.Equal(((BirValueBlock)DefaultBirCarrier.OfParameter(nestedParameter)).Type.Value, imported)
                && TypeNodeDataEquality.Equal(((BirValueBlock)DefaultBirCarrier.OfParameter(actualParameter)).Type.Value, imported),
                "inline types did not retain the defining assembly and their open lexical frame");

            // Both supported codecs use the actual owning attribute adapter.
            var attribute = DefaultBirCarrier.Create(3, defaultSource);
            var arguments = attribute.Args.Value;
            ((BirConstant)arguments[1]).Value = new BirLiteral.TextLiteral(codec);
            ((BirOpaqueBytes)arguments[2]).Bytes = ExecutableBirCodec.EncodeExpression(codec, defaultSource);
            DefaultBirCarrier.Rewrite(attribute, expression => {
                BindExecutablePayload((BirGraphValue)expression, localNames);
                return expression;
            });
            MaterializedBirPayload.HideSourceSpans(attribute);
            var restoredDefault = (BirValueBlock)DefaultBirCarrier.Decode(attribute);
            Require(ReferenceEquals(arguments, attribute.Args.Value)
                && ((BirConstant)arguments[0]).Value.Value is BirLiteral.IntegerLiteral { Value: 3 }
                && ((BirConstant)arguments[1]).Value.Value is BirLiteral.TextLiteral actualCodec && actualCodec.Value == codec
                && TypeNodeDataEquality.Equal(restoredDefault.Type.Value, frozen)
                && restoredDefault.Stmts.Value[0] is BirSourcePoint { Span.IsPresent: false }
                && defaultSource.Stmts.Value[0] is BirSourcePoint { Span.HasValue: true },
                "default bridge changed its index/codec, source ownership or outgoing source-span rule");
            BindImportedExecutablePayload(restoredDefault, "Producer");
            Require(restoredDefault.Result.Value is BirClassReference { Type.Value: var selected }
                && TypeNodeDataEquality.Equal(selected, imported), "default type operand lost its producer after reading");
        }
        Require(inline.StructurallyEquals(untouched), "a materialized carrier mutated its producer-owned source");

        // Exercise the actual outer declaration traversal, not just a typed
        // helper: inline/default bytes and source metadata bind their exact
        // classifier facts while ordinary bodies remain unmodified.
        var alias = new TypeNode.Fqn("Carrier.Alias", [new TypeNode.Tv("method", 0)]);
        var enumAlias = new TypeNode.Fqn("Carrier.EnumAlias");
        IBirStatement[] outgoingBody = [.. inline.Body.Value,
            new BirVariable { Name = "alias", Type = alias },
            new BirVariable { Name = "option", Type = enumAlias,
                Init = new BirEnumValue { Type = enumAlias, Entry = "SECOND" } }];
        var outgoingInline = inline with { Body = outgoingBody };
        var adapterAttribute = ConstructorAdapterCarrier.Create(new BirConstructorAdapterPayload {
            Parameters = new[] { new BirLocalBinding() }, Signature = new TypeNode[] { enumAlias }, Statements = Array.Empty<IBirStatement>(),
            Arguments = new IBirExpression[] { new BirEnumValue { Type = enumAlias, Entry = "SECOND" } },
            TerminalSignature = new TypeNode[] { enumAlias },
        });
        var root = new BirFileDeclaration { FileClass = "Carrier.File", Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = "Carrier.Outer", Kind = "class", TypeParams = new[] { new BirTypeParameter { Name = "O" } },
                Ctors = new[] { new BirConstructor { Attrs = new[] { adapterAttribute } } } },
            new BirClassDefinition { Name = source.Name, Kind = "class", NestedIn = "Carrier.Outer",
                TypeParams = new[] { new BirTypeParameter { Name = "I" }, new BirTypeParameter { Name = "N" } } },
            new BirClassDefinition { Name = alias.Name, Kind = "class", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
                Attrs = new[] { new BirAttribute { Attr = new TypeNode.Fqn("kotlin.clr.ClrTypeAlias"),
                    Args = new IBirAttributeValue[] { new BirConstant { Value = new BirLiteral.TextLiteral("System.Collections.Generic.List`1") } } } } },
            new BirEnumDefinition { Name = enumAlias.Name, Kind = "enum", BasicEnum = new BirBasicEnumCarrier {
                Underlying = "System.Int32", Entries = new[] { new BirBasicEnumCarrierEntry { Name = "FIRST", Ordinal = 0, PhysicalValue = "4" },
                    new BirBasicEnumCarrierEntry { Name = "SECOND", Ordinal = 1, PhysicalValue = "8" } },
            }, Attrs = new[] { new BirAttribute { Attr = new TypeNode.Fqn("kotlin.clr.ClrTypeAlias"),
                Args = new IBirAttributeValue[] { new BirConstant { Value = new BirLiteral.TextLiteral("System.Environment+SpecialFolder") } } } } },
        }, Methods = new[] { new BirFunctionDeclaration { Name = "ordinary", Ret = source,
            InlineBir = ExecutableBirCodec.EncodeInline(ExecutableBirCodec.Codec, outgoingInline), SuspendResult = source,
            Attrs = new[] { DefaultBirCarrier.Create(0, defaultSource) } } } };
        var outerMethod = root.Methods.Value[0];
        var defaultAttribute = outerMethod.Attrs.Value[0];
        using var refs = ReferenceMetadataIndex.Build(Array.Empty<string>());
        var local = new SourceModuleIndex([root], refs.Vocabulary.Aliases);
        ApplyAll([root], refs, sourceAliases: local.CollisionAliases);
        var outgoing = ExecutableBirCodec.ReadInline(ExecutableBirCodec.Codec, outerMethod.InlineBir.Value);
        Require(TypeNodeDataEquality.Equal(outgoing.Ret.Value, frozen)
            && TypeNodeDataEquality.Equal(((BirVariable)outgoing.Body.Value[^2]).Type.Value, alias)
            && ((BirVariable)outgoing.Body.Value[^1]).Init.Value is BirEnumValue { Type.Value: TypeNode.Fqn { ProducerRelative: true } selectedEnum }
            && selectedEnum.Name == enumAlias.Name
            && TypeNodeDataEquality.Equal(outgoing.Params.Value[0].Type.Value, source)
            && TypeNodeDataEquality.Equal(outerMethod.SuspendResult.Value, physical)
            && TypeNodeDataEquality.Equal(((BirValueBlock)DefaultBirCarrier.Decode(defaultAttribute)).Type.Value, frozen)
            && TypeNodeDataEquality.Equal(outerMethod.Ret.Value, source),
            "outer carrier owner did not use typed payload binding or touched the live source declaration");
        var adapter = ConstructorAdapterCarrier.Decode(ConstructorAdapterCarrier.Codec,
            ((BirOpaqueBytes)adapterAttribute.Args.Value[2]).Bytes.Value);
        BindImportedExecutablePayload(adapter, "Producer");
        Require(adapter.Arguments.Value[0] is BirEnumValue { Type.Value: TypeNode.Fqn { KotlinAssembly: "Producer" } adapterEnum }
            && adapterEnum.Name == enumAlias.Name && TypeNodeDataEquality.Equal(adapter.Signature.Value[0], adapterEnum)
            && TypeNodeDataEquality.Equal(adapter.TerminalSignature.Value[0], adapterEnum),
            "constructor adapter did not preserve the same enum declaration in its body and signatures");
        SelfTestMetadataLeaves();
        Console.WriteLine("[typed opaque executable binding] self-test OK (inline/default codecs, parameter vectors, carried identities, spans and scalar boundary)");
    }

    static void SelfTestMetadataLeaves()
    {
        var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var local = new TypeNode.Fqn("Leaf.Outer.Inner", new TypeNode[] { new TypeNode.Tv("type", 1) });
        var physical = local with { Name = "Leaf.Outer+Inner`1" };
        var referenced = new TypeNode.Fqn("System.Environment.SpecialFolder");
        var referencedPhysical = referenced with { Name = typeof(Environment.SpecialFolder).FullName };
        var shape = new TypeNode.Fn(true, local, new TypeNode[] { referenced, new TypeNode.Array(local) },
            new TypeNode.Nullable(local), Ctx: new TypeNode[] { local });
        var sourceBoundShape = SourceDeclarationSignature.RewriteType(shape, type =>
            type.Name == local.Name ? physical : type.Name == referenced.Name ? referencedPhysical : type);
        var suspendBoundShape = SourceDeclarationSignature.RewriteType(shape,
            type => type.Name == local.Name ? physical : type);
        const string frame = """{"sourceArity":2,"nullable":[1],"storage":[0],"nullableStorage":[1],"order":[3,0,2,1,4]}""";
        var sourceText = "{\"interfaces\":[],\"bounds\":{\"3\":[" + TypeNode.ToJson(shape)
            + "],\"0\":[]},\"base\":" + TypeNode.ToJson(local) + ",\"nullableFrame\":" + frame + "}";
        var sourceFacts = SourceTypeFacts.ReadFrozenText(sourceText);
        var methodFacts = new SourceBoundsSnapshot(new Dictionary<int, TypeNode[]> {
            [3] = new TypeNode[] { shape }, [0] = Array.Empty<TypeNode>(),
        });
        var declaration = new BirClassDefinition {
            Name = local.Name, Kind = "class", NestedIn = "Leaf.Outer", KotlinSupertypesPre = sourceFacts,
            TypeParams = new[] { new BirTypeParameter { Name = "T" } },
        };
        var method = new BirFunctionDeclaration {
            Name = "method", Ret = local, NullableGenericRet = shape, SuspendResult = shape,
            MethodTypeParameterBoundsPre = methodFacts,
            Params = new[] {
                new BirParameter { Name = "value", Type = local, NullableGeneric = shape },
                new BirParameter { Name = "explicitNull", Type = local, NullableGeneric = OptionalField<TypeNode>.Null },
                new BirParameter { Name = "absent", Type = local },
            },
        };
        var root = new BirFileDeclaration { FileClass = "Leaf.File", Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = "Leaf.Outer", Kind = "class" }, declaration,
        }, Methods = new[] { method } };
        ApplyAll(new[] { root }, refs);
        // The sole projection here verifies the outgoing frozen leaf shape,
        // not a second execution of a retired DOM transformation.
        var projection = root.ToDom();
        var bound = SourceTypeFacts.ReadFrozenText(projection["types"][1][KotlinSupertypesRecord.PreKey].GetValue<string>());
        var expectedText = "{\"interfaces\":[],\"bounds\":{\"3\":[" + TypeNode.ToJson(sourceBoundShape)
            + "],\"0\":[]},\"base\":" + TypeNode.ToJson(physical) + ",\"nullableFrame\":" + frame + "}";
        var boundMethod = projection["methods"][0];
        var bounds = SourceBoundsSnapshot.ReadFrozenText(boundMethod[NullableGenericErasure.MethodTypeParameterBoundsPre].GetValue<string>());
        Require(bound.FrozenText == expectedText && bound.Bounds.Keys.SequenceEqual(new[] { 3, 0 })
            && bound.Interfaces.Count == 0 && bound.Bounds[0].Length == 0
            && TypeNodeDataEquality.Equal(bounds.Bounds[3][0], sourceBoundShape)
            && bounds.Bounds.Keys.SequenceEqual(new[] { 3, 0 }) && bounds.Bounds[0].Length == 0,
            "source record binding changed field/vector order, emptiness, frame or bounds shape");
        Require(TypeNodeDataEquality.Equal(TypeNode.Parse(boundMethod["nullableGenericRet"].GetValue<string>()), sourceBoundShape)
            && TypeNodeDataEquality.Equal(TypeNode.Parse(boundMethod["params"][0]["nullableGeneric"].GetValue<string>()), sourceBoundShape)
            && TypeNodeDataEquality.Equal(TypeNode.Parse(boundMethod["suspendResult"].GetValue<string>()), suspendBoundShape)
            && boundMethod["params"][1].AsObject().ContainsKey("nullableGeneric")
            && boundMethod["params"][1]["nullableGeneric"] == null
            && !boundMethod["params"][2].AsObject().ContainsKey("nullableGeneric"),
            "source/reference and suspend/local selection rules or leaf presence changed");
        var rewritten = sourceFacts.RewriteTypes(type => SourceDeclarationSignature.RewriteType(type,
            classifier => classifier.Name == local.Name ? physical : classifier));
        Require(ReferenceEquals(sourceFacts.NullableFrame, rewritten.NullableFrame) && sourceFacts.FrozenText == sourceText
            && BindSourceClassifier(referenced, new Dictionary<string, string> { [referenced.Name] = physical.Name }, refs).Name == physical.Name,
            "leaf rewriting mutated source facts, replaced its nullable frame or lost local precedence");
    }

    static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException("Typed opaque carrier binding: " + message);
    }
}
