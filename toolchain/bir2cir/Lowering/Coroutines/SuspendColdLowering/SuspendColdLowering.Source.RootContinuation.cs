using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    const string TextRootFqn = "kotlin.coroutines.clr.internal.CharSequenceRootContinuation";
    // Each module synthesizes its own sinks; a producer's same-named internal copy is never this module's sink.
    internal static IEnumerable<string> ModulePrivateTypes => [RootContinuationFqn, TextRootFqn];

    // The Task bridge and drain select the constructor that this synthesis owns.
    // A projected result may carry a richer classifier key at one use site;
    // that key must not turn the same local constructor into an overload search.
    static string RootConstructorIdentity(TypeNode.Fqn root) => root.Name + "|task-root-constructor";

    // A cold success has CLR type object on both completion paths. Materialize the
    // selected destination view only after checking for suspension and failure.
    static IBirExpression ProjectColdResult(IBirExpression value, TypeNode target, ReferenceMetadataIndex refs) =>
        IsAnyTn(target) ? value : StringCharSequenceBridge.RestoreMaterializedValue(value, AnyTn, target, refs)
            ?? new BirCast { Type = target, E = OptionalField<IBirExpression>.Of(value) };

    static BirClassDefinition BuildRootContinuationSource(SuspendModuleContext module, TypeNode projectedResult)
    {
        var variable = projectedResult ?? new TypeNode.Tv("type", 0);
        var root = projectedResult != null ? new TypeNode.Fqn(TextRootFqn) : new TypeNode.Fqn(RootContinuationFqn, new TypeNode[] { variable });
        var tcs = CoreTaskCompletionSourceType(module.References, variable);
        var resultValue = module.References.CompilerRuntimeInstanceSlot("kotlin.Result", "value", 0, getter: true, ownerArity: 1);
        var resultException = module.References.CompilerRuntimeInstanceSlot("kotlin.Result", "exceptionOrNull", 0, ownerArity: 1);
        var result = resultValue.Owner with { Args = [variable] };
        var context = module.References.CompilerRuntimeDeclaration(CoroutineContextFqn);
        var throwable = new TypeNode.Fqn("kotlin.Throwable");
        var nullableThrowable = new TypeNode.Nullable(throwable);
        const string fieldName = "$tcs", exceptionName = "$exception";
        const int failure = 9101, kotlinCancellation = 9102, fault = 9103, done = 9104;
        var sink = new BirFieldDeclaration { Name = fieldName, Type = tcs, Vis = "private", Attrs = Array.Empty<BirAttribute>() };
        BirLocal Local(string name) => new() { Name = name };
        BirFieldGet Sink() => LocalFieldDefinitions.Select(new BirFieldGet {
            OwnerType = root, Recv = new BirThis(), Name = fieldName,
        }, sink);
        BirNativeInstance SinkCall(string method, TypeNode[] parameters, params IBirExpression[] arguments) =>
            ClrMemberResolution.Authored(module.References, new BirNativeInstance {
                Type = tcs, Method = method, Recv = Sink(), ArgTypes = parameters, Args = arguments, Ret = BoolTn });
        BirExpressionStatement Expr(IBirExpression value) => new() { Expr = OptionalField<IBirExpression>.Of(value) };
        BirBranchIf Branch(IBirExpression condition, int label) => new() {
            Id = label, On = false, Cond = OptionalField<IBirExpression>.Of(condition) };
        var cancellation = ClrMemberResolution.CoreOwner(module.References, "System.OperationCanceledException");
        var token = ClrMemberResolution.CoreOwner(module.References, "System.Threading.CancellationToken");
        var kotlinCancellationType = module.References.CompilerRuntimeDeclaration("kotlin.coroutines.cancellation.CancellationException");
        var resumeBody = new IBirStatement[] {
            new BirVariable { Name = exceptionName, Type = nullableThrowable,
                Init = new BirCallInstance { OwnerType = result, Virtual = false, Recv = Local("result"),
                    Method = "exceptionOrNull", DeclarationId = resultException.Identity,
                    Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(), Ret = nullableThrowable } },
            new BirBlock { Body = new IBirStatement[] {
                Branch(new BirBinaryOperation { Op = "===", Lhs = Local(exceptionName),
                    Rhs = new BirConstant { Type = nullableThrowable, Value = new BirLiteral.NullLiteral() } }, failure),
                Expr(SinkCall("TrySetResult", new TypeNode[] { variable }, ProjectColdResult(
                    new BirCallInstance { OwnerType = result, Virtual = false, Recv = Local("result"),
                        Method = "value", Prop = "get", DeclarationId = resultValue.Identity,
                        Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(), Ret = AnyTn }, variable, module.References))),
                new BirGoto { Id = done }, new BirLabel { Id = failure },
                Branch(new BirIsInstance { Type = cancellation, E = Local(exceptionName) }, kotlinCancellation),
                Expr(SinkCall("TrySetCanceled", new TypeNode[] { token }, ClrMemberResolution.Authored(module.References, new BirPropertyGet {
                    Type = cancellation, Name = "CancellationToken", Static = false,
                    Recv = new BirCast { Type = cancellation, E = Local(exceptionName) }, Ret = token }))),
                new BirGoto { Id = done }, new BirLabel { Id = kotlinCancellation },
                Branch(new BirIsInstance { Type = kotlinCancellationType,
                    E = Local(exceptionName) }, fault),
                Expr(SinkCall("TrySetCanceled", Array.Empty<TypeNode>())),
                new BirGoto { Id = done }, new BirLabel { Id = fault },
                Expr(SinkCall("TrySetException", new TypeNode[] { throwable }, new BirCast { Type = throwable, E = Local(exceptionName) })),
                new BirLabel { Id = done },
            } },
        };
        return new BirClassDefinition {
            Name = root.Name, Kind = "class", Abstract = false, Vis = "internal",
            TypeParams = projectedResult != null ? Array.Empty<BirTypeParameter>() : new[] { new BirTypeParameter { Name = "T" } }, Base = OptionalField<TypeNode>.Null,
            Interfaces = new TypeNode[] { module.ContinuationOf(variable) },
            Fields = new[] { sink },
            Ctors = new[] { new BirConstructor { DeclarationId = RootConstructorIdentity(root),
                Params = new[] { new BirParameter { Name = "tcs", Type = tcs } },
                BaseArgs = OptionalField<IBirExpression[]>.Null, ThisArgs = OptionalField<IBirExpression[]>.Null, Vis = "internal",
                Body = new IBirStatement[] { LocalFieldDefinitions.Select(new BirSetField {
                    OwnerType = root, Recv = new BirThis(), Name = fieldName, Value = Local("tcs"),
                }, sink) } } },
            Methods = new[] {
                new BirFunctionDeclaration { Name = "resumeWith", Static = false, Override = false, Virtual = true,
                    Abstract = false, Vis = "public",
                    Params = new[] { new BirParameter { Name = "result", Type = result } },
                    Ret = VoidTn, Body = resumeBody, Attrs = Array.Empty<BirAttribute>() },
                new BirFunctionDeclaration { Name = "context", PropertyName = "context", PropertyAccessor = "get", PropertyAssociation = "continuation-context",
                    Static = false, Override = false, Virtual = true, Abstract = false, Vis = "public",
                    Params = Array.Empty<BirParameter>(), Ret = context,
                    Body = new IBirStatement[] { new BirReturn {
                        Value = ClrMemberResolution.RequestStdlibSingleton("kotlin.coroutines.EmptyCoroutineContext") } },
                    Attrs = Array.Empty<BirAttribute>() },
            },
            Properties = new[] { new BirPropertyDeclaration { Name = "context", Type = context,
                KotlinAccessors = new[] { "get" }, PropertyAssociation = "continuation-context" } },
            Attrs = Array.Empty<BirAttribute>(),
        };
    }
}
