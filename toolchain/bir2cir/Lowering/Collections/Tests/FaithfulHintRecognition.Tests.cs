using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FaithfulHintRecognition
{
    internal static void TypedSelfTest()
    {
        using var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var variable = new TypeNode.Tv("method", 0);
        var text = new TypeNode.Fqn("kotlin.String");
        var any = new TypeNode.Fqn("kotlin.Any");
        var anyN = new TypeNode.Nullable(any);
        var list = new TypeNode.Fqn("kotlin.collections.List", new TypeNode[] { variable });
        var map = new TypeNode.Fqn("kotlin.collections.Map", new TypeNode[] { text, variable });
        var star = new TypeNode.Fqn(map.Name, new TypeNode[] { anyN, anyN });
        static BirLocal Local(OptionalField<BirLocalBinding> binding) => new() { Binding = binding };
        static BirLocal Free() => Local(new BirLocalBinding());
        BirExpressionStatement Statement(IBirExpression value) => new() { Expr = OptionalField<IBirExpression>.Of(value) };
        var input = new BirParameter { Name = "input", Type = list };
        var mapInputParameter = new BirParameter { Name = "map", Type = map };
        var nullable = new BirParameter { Name = "nullable", Type = new TypeNode.Nullable(text) };
        var opaque = new BirParameter { Name = "opaque", Type = any };
        var localValue = new BirVariable { Name = "value", Type = list, Init = Local(input.Binding) };
        var source = new BirFunctionDeclaration {
            Name = "recognition", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Params = new[] { input, mapInputParameter, nullable, opaque },
            Body = new IBirStatement[] {
                localValue,
                Statement(new BirConcat { Parts = new IBirExpression[] {
                    new BirCast { Type = any, E = Local(localValue.Binding) }, Local(nullable.Binding),
                } }),
                Statement(new BirObjectMethod { Method = "ToString", Recv = Local(mapInputParameter.Binding) }),
                Statement(new BirCallStatic { Method = "println", Target = BirStaticTarget.Kotlin("console-print"),
                Args = new IBirExpression[] {
                    new BirCast { Type = star, E = Local(opaque.Binding) },
                } }),
                Statement(new BirPrimitiveOperation { OwnerType = new TypeNode.Fqn("kotlin.Double"), Op = "compareTo", Ret = new TypeNode.Fqn("kotlin.Int"),
                    Sig = new TypeNode[] { new TypeNode.Fqn("kotlin.Double") },
                    Recv = new BirConstant { Type = new TypeNode.Fqn("kotlin.Double"), Value = new BirLiteral.RealLiteral(-0.0) },
                    Args = new IBirExpression[] { new BirConstant { Type = new TypeNode.Fqn("kotlin.Double"), Value = new BirLiteral.RealLiteral(0.0) } } }),
                Statement(new BirCallStatic { Method = "println", Target = BirStaticTarget.Kotlin("console-print"),
                Args = new IBirExpression[] { Local(localValue.Binding) } }),
            },
        };
        var originalVariable = source.Body.Value[0];
        var concatInput = (BirConcat)((BirExpressionStatement)source.Body.Value[1]).Expr.Value;
        var concatCollectionInput = concatInput.Parts.Value[0];
        var nullableInput = concatInput.Parts.Value[1];
        var mapInput = ((BirObjectMethod)((BirExpressionStatement)source.Body.Value[2]).Expr.Value).Recv.Value;
        var printInput = (BirCallStatic)((BirExpressionStatement)source.Body.Value[3]).Expr.Value;
        var starInput = printInput.Args.Value[0];
        var collectionPrint = (BirCallStatic)((BirExpressionStatement)source.Body.Value[5]).Expr.Value;
        var printCollectionInput = collectionPrint.Args.Value[0];
        var compareInput = (BirPrimitiveOperation)((BirExpressionStatement)source.Body.Value[4]).Expr.Value;
        BirCallStatic Bind(SourceHelperCall call) => new SourceHelperBinder.Selected(
            new TypeNode.Fqn(call.Owner), call.Method, "helper:" + call.Method, call.Result)
            .Call(call.Signature, call.Arguments, call.Result, call.TypeArguments);
        var actual = (BirFunctionDeclaration)Apply(source, Bind, refs,
            selectsConsolePrint: call => call.DeclarationId.OrDefault() == "console-print");
        if (!ReferenceEquals(actual, source) || !ReferenceEquals(actual.Body.Value[0], originalVariable))
            throw new InvalidOperationException("Owning recognition replaced a continuing declaration or local");
        BirCallStatic Description(IBirExpression value)
        {
            if (value is not BirCallStatic { Owner.Value: TypeNode.Fqn { Name: "DotKt.Runtime.CompilerServices.ValueDescriptionRuntimeKt" },
                    DeclarationId.Value: "helper:kotlinValueDescription", Method.Value: "kotlinValueDescription" } call
                || call.TypeArgs.IsPresent || !call.Sig.Value.SequenceEqual(new TypeNode[] { anyN, anyN, new TypeNode.Fqn("kotlin.Int") }))
                throw new InvalidOperationException("Owning recognition changed the selected description declaration");
            return call;
        }
        var concat = (BirConcat)((BirExpressionStatement)actual.Body.Value[1]).Expr.Value;
        var collectionHelper = Description(concat.Parts.Value[0]);
        var nullableHelper = Description(concat.Parts.Value[1]);
        var mapHelper = Description(((BirExpressionStatement)actual.Body.Value[2]).Expr.Value);
        var print = (BirCallStatic)((BirExpressionStatement)actual.Body.Value[3]).Expr.Value;
        var starHelper = Description(print.Args.Value[0]);
        var printedCollection = Description(collectionPrint.Args.Value[0]);
        var compareHelper = (BirCallStatic)((BirExpressionStatement)actual.Body.Value[4]).Expr.Value;
        if (compareHelper.RuntimeStaticSlot is not { Owner.Name: "kotlin.NumbersKt", Name: "clrDoubleCompare",
            Parameters: [TypeNode.Fqn { Name: "System.Double" }, TypeNode.Fqn { Name: "System.Double" }],
            Return: TypeNode.Fqn { Name: "System.Int32" } } || compareHelper.DeclarationId.IsPresent)
            throw new InvalidOperationException("Owning recognition did not retain the exact floating helper");
        if (!ReferenceEquals(collectionHelper.Args.Value[0], concatCollectionInput)
            || !ReferenceEquals(nullableHelper.Args.Value[0], nullableInput)
            || !ReferenceEquals(mapHelper.Args.Value[0], mapInput) || mapHelper.Args.Value.Length != 3
            || mapHelper.Args.Value[1] is not BirCallStatic { Method.Value: "clrMapViewPreference" }
            || !ReferenceEquals(print, printInput) || print.DeclarationId.OrDefault() != "console-print"
            || !ReferenceEquals(starHelper.Args.Value[0], starInput)
            || !ReferenceEquals(printedCollection.Args.Value[0], printCollectionInput)
            || printedCollection.Args.Value[1] is not BirClassReference { Type.Value: TypeNode.Fqn {
                Name: "System.Collections.Generic.IReadOnlyCollection`1", Args: [TypeNode.Tv { Scope: "method", I: 0 }] } view }
            || refs.FindSelectedType(view)?.FullName != typeof(IReadOnlyCollection<>).FullName
            || !ReferenceEquals(compareHelper.Args.Value[0], compareInput.Recv.Value)
            || !ReferenceEquals(compareHelper.Args.Value[1], compareInput.Args.Value[0]))
            throw new InvalidOperationException("Owning recognition changed operand ownership or rendering");
        var operand = new BirCallStatic { Method = "sideEffect", Args = Array.Empty<IBirExpression>() };
        var mapRender = FaithfulHints.ValueDescription((IBirExpression)operand, FaithfulHints.CollKind.Map, map, Bind, refs);
        if (!ReferenceEquals(mapRender.Args.Value[0], operand) || mapRender.Args.Value.Length != 3
            || mapRender.Args.Value[1] is not BirCallStatic { Method.Value: "clrMapViewPreference" })
            throw new InvalidOperationException("Owning map rendering duplicated its operand or omitted the selected source view");
        foreach (var (owner, key, keyVariance, value, valueVariance) in new (TypeNode.Fqn, TypeNode, long, TypeNode, long)[] {
            (map, text, 0, variable, 1),
            (new TypeNode.Fqn("kotlin.collections.MutableMap", new TypeNode[] { new TypeNode.Projection("in", text), variable }), text, -1, variable, 0),
            (new TypeNode.Fqn(map.Name, new TypeNode[] { new TypeNode.Array(new TypeNode.Star()), variable }), null, 0, variable, 1),
            (new TypeNode.Fqn(map.Name, new TypeNode[] { new TypeNode.Star(), new TypeNode.Star() }), null, 0, null, 0),
        })
            foreach (var phase in new[] { MemberCallSubstitution.CollectionOperationPhase.Source, MemberCallSubstitution.CollectionOperationPhase.Physical })
            {
                var preference = MemberCallSubstitution.StaticMapPreferenceValue(owner, null, phase);
                bool Token(IBirExpression token, TypeNode type) => type == null
                    ? token is BirConstant { Value.Value: BirLiteral.NullLiteral }
                    : token is BirClassReference reference && reference.Type.OrDefault() == type;
                if (key == null && value == null)
                {
                    if (!Token(preference, null)) throw new InvalidOperationException("Unknown Map view preference acquired a generic token");
                }
                else if (preference is not BirCallStatic { Method.Value: "clrMapViewPreference", TypeArgs.Value.Length: 0, Args.Value.Length: 4 } selected
                    || selected.Owner.OrDefault() is not TypeNode.Fqn { Name: "kotlin.collections.ClrNativeMapAccessKt" }
                    || selected.RuntimeStaticSlot is not { RequireLocal: false }
                    || !Token(selected.Args.Value[0], key) || !Token(selected.Args.Value[2], value)
                    || selected.Args.Value[1] is not BirConstant { Value.Value: BirLiteral.IntegerLiteral keyFlag } || keyFlag.Value != keyVariance
                    || selected.Args.Value[3] is not BirConstant { Value.Value: BirLiteral.IntegerLiteral valueFlag } || valueFlag.Value != valueVariance)
                    throw new InvalidOperationException("Typed Map view preference changed its source/physical tokens or variance");
            }
        var later = new BirVariable { Name = "later", Type = new TypeNode.Nullable(text) };
        var boxedNullable = new BirCast { Type = any, E = Local(later.Binding) };
        var resultRegion = new BirValueBlock {
            Stmts = new IBirStatement[] { later },
            Result = new BirConcat { Parts = new IBirExpression[] { boxedNullable } },
        };
        var renderedRegion = (BirValueBlock)Apply(resultRegion, Bind, refs);
        if (renderedRegion.Result.Value is not BirConcat { Parts.HasValue: true } resultConcat
            || resultConcat.Parts.Value.Single() is not BirCallStatic { Method.Value: "kotlinValueDescription", Args.HasValue: true } renderer
            || !ReferenceEquals(renderer.Args.Value[0], boxedNullable))
            throw new InvalidOperationException("Result rendering lost its local's nullable type or stripped the required Any cast");
        var payloadInput = new BirParameter { Name = "payloadObject", Type = any };
        var payloadOperand = new BirLocal { Binding = payloadInput.Binding, Sty = any };
        var payloadPrint = new BirCallStatic { Method = "println", Target = BirStaticTarget.Kotlin("console-print"),
        Args = new IBirExpression[] { payloadOperand } };
        var payload = new BirInlinePayload { Params = new[] { payloadInput }, Body = new IBirStatement[] { Statement(payloadPrint) } };
        if (!ReferenceEquals(Apply(payload, Bind, refs, selectsConsolePrint: call => call.DeclarationId.OrDefault() == "console-print"), payload)
            || !ReferenceEquals(payloadPrint.Args.Value[0], payloadOperand))
            throw new InvalidOperationException("Source recognition entered an opaque executable carrier");
        var late = (BirCallStatic)Apply(new BirPrimitiveOperation {
            OwnerType = new TypeNode.Fqn("kotlin.Float"), Op = "compareTo", Ret = new TypeNode.Fqn("kotlin.Int"), Sig = new TypeNode[] { new TypeNode.Fqn("kotlin.Float") },
            Recv = Free(), Args = new IBirExpression[] { Free() },
        }, Bind, refs);
        // The selected overload, not the receiver, picks the domain: Float.compareTo(Double) compares as Double
        // with the receiver widened, and Int.compareTo(Float) compares as Float.
        var widened = (BirCallStatic)Apply(new BirPrimitiveOperation {
            OwnerType = new TypeNode.Fqn("kotlin.Float"), Op = "compareTo", Ret = new TypeNode.Fqn("kotlin.Int"), Sig = new TypeNode[] { new TypeNode.Fqn("kotlin.Double") },
            Recv = Free(), Args = new IBirExpression[] { Free() },
        }, Bind, refs);
        var integral = (BirCallStatic)Apply(new BirPrimitiveOperation {
            OwnerType = new TypeNode.Fqn("kotlin.Int"), Op = "compareTo", Ret = new TypeNode.Fqn("kotlin.Int"), Sig = new TypeNode[] { new TypeNode.Fqn("kotlin.Float") },
            Recv = Free(), Args = new IBirExpression[] { Free() },
        }, Bind, refs);
        var exactInteger = new BirPrimitiveOperation {
            OwnerType = new TypeNode.Fqn("kotlin.Int"), Op = "compareTo", Ret = new TypeNode.Fqn("kotlin.Int"), Sig = new TypeNode[] { new TypeNode.Fqn("kotlin.Long") },
            Recv = Free(), Args = new IBirExpression[] { Free() },
        };
        var sameSpelling = new BirCallInstance {
            Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("kotlin.Float") { Assembly = "OtherReference" }, "selected-ordinary-method"),
            Method = "compareTo",
            Sig = new TypeNode[] { new TypeNode.Fqn("kotlin.Double") },
            Recv = Free(), Args = new IBirExpression[] { Free() },
        };
        if (widened.Method.OrDefault() != "clrDoubleCompare"
            || widened.Args.Value[0] is not BirConvert { To.Value: TypeNode.Fqn { Name: "kotlin.Double" } }
            || widened.Args.Value[1] is not BirLocal
            || integral.Method.OrDefault() != "clrFloatCompare"
            || integral.Args.Value[0] is not BirConvert { To.Value: TypeNode.Fqn { Name: "kotlin.Float" } }
            || !ReferenceEquals(Apply(exactInteger, Bind, refs), exactInteger)
            || !ReferenceEquals(Apply(sameSpelling, Bind, refs), sameSpelling))
            throw new InvalidOperationException("A primitive comparison took its domain from the receiver instead of the selected overload");
        if (late.DeclarationId.IsPresent || late.Method.OrDefault() != "clrFloatCompare" || late.TypeArgs.IsPresent)
            throw new InvalidOperationException("Late recognition eagerly bound a helper outside the source binding scope");
        var ctor = new BirConstructor { BaseArgs = new IBirExpression[] { exactInteger } };
        PrimitiveOperatorLowering.Apply(new BirClassDefinition { Name = "Derived", Ctors = new[] { ctor } }, null, refs);
        if (ctor.BaseArgs.Value[0] is not BirNativeInstance { Method.Value: "CompareTo",
                Type.Value: TypeNode.Fqn { Name: "System.Int64" }, NativeMethodKey.HasValue: true })
            throw new InvalidOperationException("Integral comparison survived in retained base arguments");
        var character = new TypeNode.Fqn("kotlin.Char");
        var selectedChar = new BirCallInstance { Target = BirInstanceTarget.Kotlin(character, "selected-char-compare"), Sig = new TypeNode[] { character },
            Method = "allocatedName" };
        bool SelectsChar(string id, string owner, string name, int parameters, bool isStatic) =>
            id == "selected-char-compare" && owner == "kotlin.Char" && name == "compareTo" && parameters == 1 && !isStatic;
        if (PrimitiveOperatorLowering.PrimitiveComparisonDomain(selectedChar, SelectsChar) != character.Name
            || PrimitiveOperatorLowering.PrimitiveComparisonDomain(selectedChar with {
                Target = selectedChar.Target.WithDeclarationId("different-declaration"), Method = "compareTo" }, SelectsChar) != null)
            throw new InvalidOperationException("An identity-bearing primitive comparison was classified by its display name");
        Console.WriteLine("[typed faithful recognition] self-test OK (lexical rendering, exact helper facts, Map views, opaque payloads, late unbound helper)");
    }
}
