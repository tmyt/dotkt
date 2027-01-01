using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    // Each module synthesizes its own sinks; a producer's same-named internal copy is never this module's sink.
    internal static IEnumerable<string> ModulePrivateTypes => [RootContinuationFqn];

    // The Task bridge and drain select the constructor that this synthesis owns.
    // A projected result may carry a richer classifier key at one use site;
    // that key must not turn the same local constructor into an overload search.
    static string RootConstructorIdentity(TypeNode.Fqn root) => root.Name + "|task-root-constructor";

    // A cold success has CLR type object on both completion paths. Materialize the
    // selected destination view only after checking for suspension and failure.
    static IBirExpression ProjectColdResult(IBirExpression value, TypeNode target) =>
        IsAnyTn(target) ? value : new BirCast { Type = target, E = OptionalField<IBirExpression>.Of(value) };

    static BirClassDefinition BuildRootContinuationSource(SuspendModuleContext module)
    {
        var variable = new TypeNode.Tv("type", 0);
        var root = new TypeNode.Fqn(RootContinuationFqn, new TypeNode[] { variable });
        var continuation = module.ContinuationOf(variable);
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
        var resumeResult = new BirParameter { Name = "result", Type = result };
        var sinkParameter = new BirParameter { Name = "tcs", Type = tcs };
        BirLocal Local(BirLocalBinding binding) => new() { Binding = binding };
        BirLocal Result() => Local(resumeResult.Binding.Value);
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
        var exception = new BirVariable { Name = exceptionName, Type = nullableThrowable,
            Init = resultException.Call(Result(), [], [], nullableThrowable, [variable], virtualDispatch: false) };
        BirLocal Exception() => Local(exception.Binding.Value);
        var resumeBody = new IBirStatement[] {
            exception,
            new BirBlock { Body = new IBirStatement[] {
                Branch(new BirBinaryOperation { Op = "===", Lhs = Exception(),
                    Rhs = new BirConstant { Type = nullableThrowable, Value = new BirLiteral.NullLiteral() } }, failure),
                Expr(SinkCall("TrySetResult", new TypeNode[] { variable }, ProjectColdResult(
                    resultValue.Call(Result(), [], [], AnyTn, [variable], virtualDispatch: false), variable))),
                new BirGoto { Id = done }, new BirLabel { Id = failure },
                Branch(new BirIsInstance { Type = cancellation, E = Exception() }, kotlinCancellation),
                Expr(SinkCall("TrySetCanceled", new TypeNode[] { token }, ClrMemberResolution.Authored(module.References, new BirPropertyGet {
                    Type = cancellation, Name = "CancellationToken", Static = false,
                    Recv = new BirCast { Type = cancellation, E = Exception() }, Ret = token }))),
                new BirGoto { Id = done }, new BirLabel { Id = kotlinCancellation },
                Branch(new BirIsInstance { Type = kotlinCancellationType,
                    E = Exception() }, fault),
                Expr(SinkCall("TrySetCanceled", Array.Empty<TypeNode>())),
                new BirGoto { Id = done }, new BirLabel { Id = fault },
                Expr(SinkCall("TrySetException", new TypeNode[] { throwable }, new BirCast { Type = throwable, E = Exception() })),
                new BirLabel { Id = done },
            } },
        };
        // The root is a compiler-generated implementation, so no frontend
        // override edge will carry the selected Continuation MethodDef.
        BirFunctionDeclaration BindContinuationSlot(BirFunctionDeclaration method, string member, bool getter = false)
        {
            var slot = module.References.CompilerRuntimeInstanceSlot(ContinuationFqn, member,
                method.Params.Value.Length, getter: getter, ownerArity: 1);
            method.ClrInterfaceImpls = new[] { (slot with { Owner = (TypeNode.Fqn)BirGraphValue.CopyType(continuation) })
                .Bind(new BirMethodImpl {
                    Member = slot.Reference is { } selected ? module.References.EmittedMethodOf(selected).Name : slot.Member,
                    Arity = 0, Params = method.Params.Value.Select(parameter => BirGraphValue.CopyType(parameter.Type.Value)).ToArray(),
                    Ret = BirGraphValue.CopyType(method.Ret.Value),
                }) };
            return method;
        }
        return new BirClassDefinition {
            Name = root.Name, Kind = "class", Abstract = false, Vis = "internal",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Base = OptionalField<TypeNode>.Null,
            Interfaces = new TypeNode[] { continuation },
            Fields = new[] { sink },
            Ctors = new[] { new BirConstructor { DeclarationId = RootConstructorIdentity(root),
                Params = new[] { sinkParameter },
                BaseArgs = OptionalField<IBirExpression[]>.Null, ThisArgs = OptionalField<IBirExpression[]>.Null, Vis = "internal",
                Body = new IBirStatement[] { LocalFieldDefinitions.Select(new BirSetField {
                    OwnerType = root, Recv = new BirThis(), Name = fieldName, Value = Local(sinkParameter.Binding.Value),
                }, sink) } } },
            Methods = new[] {
                BindContinuationSlot(new BirFunctionDeclaration { Name = "resumeWith", Static = false, Override = false, Virtual = true,
                    Abstract = false, Vis = "public",
                    Params = new[] { resumeResult },
                    Ret = VoidTn, Body = resumeBody, Attrs = Array.Empty<BirAttribute>() }, "resumeWith"),
                BindContinuationSlot(new BirFunctionDeclaration { Name = "context", PropertyName = "context", PropertyAccessor = "get", PropertyAssociation = "continuation-context",
                    Static = false, Override = false, Virtual = true, Abstract = false, Vis = "public",
                    Params = Array.Empty<BirParameter>(), Ret = context,
                    Body = new IBirStatement[] { new BirReturn {
                        Value = ClrMemberResolution.RequestStdlibSingleton("kotlin.coroutines.EmptyCoroutineContext") } },
                    Attrs = Array.Empty<BirAttribute>() }, "context", getter: true),
            },
            Properties = new[] { new BirPropertyDeclaration { Name = "context", Type = context,
                KotlinAccessors = new[] { "get" }, PropertyAssociation = "continuation-context" } },
            Attrs = Array.Empty<BirAttribute>(),
        };
    }
}
