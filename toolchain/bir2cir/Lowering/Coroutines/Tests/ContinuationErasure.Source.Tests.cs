using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ContinuationErasure
{
    static void SourceProtocolSelfTest()
    {
        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Owning coroutine ABI: " + message); }
        var names = new Dictionary<string, string> { [Cont] = "probe.ContinuationPhysical", [ResultFqn] = "probe.ResultPhysical" };
        var integer = new TypeNode.Fqn("kotlin.Int"); var unit = new TypeNode.Fqn("kotlin.Unit");
        var any = new TypeNode.Fqn("kotlin.Any"); var original = new TypeNode.Fqn(Cont, new TypeNode[] { integer });
        var sourceFact = new TypeNode.Fqn(Cont, new TypeNode[] { new TypeNode.Tv("method", 0) });
        var defaultAttribute = DefaultBirCarrier.Create(0, new BirConstant { Type = new TypeNode.Nullable(original), Value = new BirLiteral.NullLiteral() });
        var defaultBytes = ((BirOpaqueBytes)defaultAttribute.Args.Value[2]).Bytes.Value;
        var encoded = ExecutableBirCodec.EncodeInline(ExecutableBirCodec.Codec, new BirInlinePayload {
            V = 1, Fqn = "Probe.inline", Owner = "Probe", Recv = "none", Static = true,
            Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Nullable(original),
            Body = new IBirStatement[] { new BirReturn { Value = new BirConstant {
                Type = new TypeNode.Nullable(original), Value = new BirLiteral.NullLiteral() } } },
        });
        var outcome = new BirParameter { Name = "outcome", Type = new TypeNode.Fqn(ResultFqn, [integer]) };
        var otherResult = new BirParameter { Name = "result", Type = new TypeNode.Fqn(ResultFqn, [integer]) };
        BirCallStatic ResultCall(string method, BirParameter receiver = null, string selected = null) => new() {
            Target = BirStaticTarget.Kotlin(selected ?? method switch {
                "getOrThrow" => "kotlin.ResultKt.getOrThrow/1/True",
                "getOrDefault" => "kotlin.ResultKt.getOrDefault/2/True",
                "getOrNull" => "kotlin.Result.getOrNull/0/False",
                "exceptionOrNull" => "kotlin.Result.exceptionOrNull/0/False",
                _ => "user." + method,
            }, owner: new TypeNode.Fqn("kotlin.ResultKt")), Method = method, TypeArgs = new TypeNode[] { integer },
            Args = new IBirExpression[] { new BirLocal { Binding = (receiver ?? outcome).Binding } }, Ret = unit, Sty = unit,
        };
        var callbackRead = ResultCall("getOrThrow"); var notResult = ResultCall("getOrThrow", otherResult);
        // The receiver representation is not permission to change the method application.
        var homonym = ResultCall("getOrThrow", selected: "user.getOrThrow");
        var renamed = ResultCall("getOrThrow$physical", selected: "kotlin.ResultKt.getOrThrow/1/True");
        var exception = ResultCall("exceptionOrNull"); exception.Ret = new TypeNode.Fqn("kotlin.Throwable");
        var nullStamp = ResultCall("getOrNull"); nullStamp.Sty = OptionalField<TypeNode>.Null;
        var bounded = ResultCall("getOrDefault"); bounded.Sty = default;
        bounded.TypeArgs = new TypeNode[] { integer, integer }; bounded.Ret = integer;
        var lambdaParameter = new BirLambdaParameter { Name = "value", Type = original };
        var lambda = new BirNewSuspendLambda { Arity = 1, Params = new[] { lambdaParameter }, SuspendRet = unit,
            Captures = Array.Empty<BirCaptureDescriptor>(), CapValues = Array.Empty<IBirExpression>(), Body = Array.Empty<IBirStatement>() };
        var ordinary = new BirParameter { Name = "ordinary", Type = original, Attrs = new[] { defaultAttribute } };
        var nullable = new BirParameter { Name = "nullable", Type = original, NullableGeneric = sourceFact };
        var existing = new BirParameter { Name = "recorded", Type = original, KotlinType = sourceFact };
        var unchanged = new BirParameter { Name = "unchanged", Type = integer };
        var selected = original with { KotlinAssembly = "DotKt.Stdlib" };
        var foreign = original with { Assembly = "ForeignProtocol" };
        var imported = new BirParameter { Name = "selected", Type = selected };
        var namesake = new BirParameter { Name = "namesake", Type = foreign };
        var method = new BirFunctionDeclaration { Name = "sourceSurfaces", Params = new[] { ordinary, nullable, existing, unchanged, imported, namesake }, Ret = original,
            TypeParams = new[] { new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { original } } },
            MethodTypeParameterBoundsPre = new SourceBoundsSnapshot(new Dictionary<int, TypeNode[]> { [0] = new TypeNode[] { original } }),
            SuspendResult = sourceFact, InlineBir = encoded };
        var resume = new BirFunctionDeclaration { Name = "allocatedResume", Params = new[] { outcome, otherResult },
            Overrides = new[] { new BirOverride { Owner = original, Kind = "method", DeclarationId = Cont + ".resumeWith/1/False" } },
            Body = new IBirStatement[] {
                new BirExpressionStatement { Expr = callbackRead }, new BirExpressionStatement { Expr = notResult },
                new BirExpressionStatement { Expr = exception }, new BirExpressionStatement { Expr = nullStamp },
                new BirExpressionStatement { Expr = bounded }, new BirExpressionStatement { Expr = lambda },
                new BirExpressionStatement { Expr = homonym }, new BirExpressionStatement { Expr = renamed },
            } };
        var bounds = method.MethodTypeParameterBoundsPre.Value; var boundBytes = bounds.FrozenText;
        var retainedReturn = new BirFunctionDeclaration { Name = "retained", Params = Array.Empty<BirParameter>(), Ret = original, NullableGenericRet = sourceFact };
        var fieldCall = ResultCall("getOrThrow", otherResult); var normalFieldCall = ResultCall("getOrThrow", otherResult);
        var field = new BirFieldDeclaration { Name = "resumeWith", Type = original, Init = fieldCall };
        var normalField = new BirFieldDeclaration { Name = "ordinaryField", Type = original, Init = normalFieldCall };
        var ordinaryParameter = new BirParameter { Name = "result", Type = new TypeNode.Fqn(ResultFqn, [integer]) };
        var ordinaryResumeCall = ResultCall("getOrThrow", ordinaryParameter);
        var ordinaryResume = new BirFunctionDeclaration { Name = "resumeWith", DeclarationId = "user.resumeWith",
            Params = new[] { ordinaryParameter },
            Body = new IBirStatement[] { new BirExpressionStatement { Expr = ordinaryResumeCall } } };
        var property = new BirPropertyDeclaration { Name = "property", Type = original };
        BirCallStatic FactoryHomonym(string name) => new() {
            Target = BirStaticTarget.Kotlin("user." + name, owner: new TypeNode.Fqn(ResultFqn) { Assembly = "ForeignProtocol" }),
            Method = name,
            TypeArgs = new TypeNode[] { integer }, Args = Array.Empty<IBirExpression>(),
        };
        var success = FactoryHomonym("success");
        var failure = FactoryHomonym("failure");
        var staticContainer = new BirCallStatic {
            Target = BirStaticTarget.Lowered(original),
            Method = "identity", TypeArgs = Array.Empty<TypeNode>() };
        var plain = new BirFunctionDeclaration { Name = "ordinary", Params = Array.Empty<BirParameter>(), Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = success }, new BirExpressionStatement { Expr = failure }, new BirExpressionStatement { Expr = staticContainer } } };
        var file = new BirFileDeclaration { Methods = new[] { method, resume, ordinaryResume, retainedReturn, plain },
            Fields = new[] { field, normalField }, Properties = new[] { property } };
        var statements = resume.Body.Value; var parameters = method.Params.Value; var methods = file.Methods.Value;
        Apply(file, names);
        var erased = new TypeNode.Fqn(Cont, new TypeNode[] { any });
        EqualSourceType(success.TypeArgs.Value[0], integer, "foreign success type argument");
        EqualSourceType(failure.TypeArgs.Value[0], integer, "foreign failure type argument");
        EqualSourceType(ordinary.Type.Value, erased, "ordinary parameter ABI");
        EqualSourceType(imported.Type.Value, erased with { KotlinAssembly = "DotKt.Stdlib" }, "selected continuation ABI");
        EqualSourceType(imported.KotlinType.Value, selected, "selected continuation source surface");
        EqualSourceType(namesake.Type.Value, foreign, "unrelated CLR continuation namesake");
        EqualSourceType(lambdaParameter.Type.Value, erased, "lambda parameter ABI");
        EqualSourceType(ordinary.KotlinType.Value, original, "ordinary source surface");
        EqualSourceType(lambdaParameter.KotlinType.Value, original, "lambda source surface");
        EqualSourceType(field.KotlinType.Value, original, "field source surface");
        EqualSourceType(property.KotlinType.Value, original, "property source surface");
        EqualSourceType(method.RetKotlinType.Value, original, "return source surface");
        Require(!nullable.KotlinType.IsPresent && ReferenceEquals(nullable.NullableGeneric.Value, sourceFact)
            && ReferenceEquals(existing.KotlinType.Value, sourceFact) && !unchanged.KotlinType.IsPresent
            && !retainedReturn.RetKotlinType.IsPresent && ReferenceEquals(retainedReturn.NullableGenericRet.Value, sourceFact),
            "earlier source/nullable carrier precedence changed");
        EqualSourceType(callbackRead.TypeArgs.Value[0], integer, "selected resume Result method application");
        EqualSourceType(callbackRead.Ret.Value, unit, "selected resume Result method return");
        EqualSourceType(callbackRead.Sty.Value, unit, "selected resume Result result stamp");
        EqualSourceType(notResult.TypeArgs.Value[0], integer, "ordinary receiver application");
        EqualSourceType(homonym.TypeArgs.Value[0], integer, "homonym's unrelated method type argument");
        EqualSourceType(homonym.Ret.Value, unit, "homonym Result receiver return");
        EqualSourceType(homonym.Sty.Value, unit, "homonym Result receiver stamp");
        EqualSourceType(renamed.Ret.Value, unit, "selected Result accessor return");
        EqualSourceType(renamed.Sty.Value, unit, "selected Result accessor stamp");
        EqualSourceType(exception.TypeArgs.Value[0], integer, "non-T-returning Result receiver application");
        EqualSourceType(exception.Ret.Value, new TypeNode.Fqn("kotlin.Throwable"), "non-T-returning Result receiver return");
        EqualSourceType(bounded.TypeArgs.Value[0], integer, "fallback result argument");
        EqualSourceType(bounded.TypeArgs.Value[1], integer, "fallback argument must still satisfy the selected constraint");
        EqualSourceType(bounded.Ret.Value, integer, "fallback return stays independent of receiver");
        EqualSourceType(fieldCall.TypeArgs.Value[0], integer, "namesake field initializer is not a resume protocol");
        EqualSourceType(ordinaryResumeCall.TypeArgs.Value[0], integer, "namesake method is not a resume protocol");
        EqualSourceType(normalFieldCall.TypeArgs.Value[0], integer, "ordinary initializer application");
        EqualSourceType(staticContainer.Owner.Value, original, "static container is not an application slot");
        Require(nullStamp.Sty.IsNull && !bounded.Sty.IsPresent
            && ReferenceEquals(resume.Body.Value, statements) && ReferenceEquals(method.Params.Value, parameters) && ReferenceEquals(file.Methods.Value, methods)
            && ReferenceEquals(((BirExpressionStatement)resume.Body.Value[0]).Expr.Value, callbackRead), "owning vectors, result presence or expression identity changed");
        Require(ReferenceEquals(method.SuspendResult.Value, sourceFact) && ReferenceEquals(method.MethodTypeParameterBoundsPre.Value, bounds)
            && bounds.FrozenText == boundBytes && ReferenceEquals(method.InlineBir.Value, encoded)
            && ReferenceEquals(((BirOpaqueBytes)ordinary.Attrs.Value[0].Args.Value[2]).Bytes.Value, defaultBytes), "frozen source or opaque executable bytes were rewritten");
        Console.WriteLine("[owning coroutine ABI] self-test OK (source precedence, lexical protocol, frozen facts, exact identities and result stamps)");
    }
}
