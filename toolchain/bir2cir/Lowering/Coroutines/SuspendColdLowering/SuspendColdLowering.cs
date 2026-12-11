// Shared scalar suspend policy and the declaration-binding context-read leaf.
// Owning named and lambda execution is implemented by SourceFunGen and its
// compilation-scoped SuspendModuleContext; no DOM body engine lives here.
using DotKt.Bir;
using DotKt.Bir.Lowering;

static partial class SuspendColdLowering
{
    static readonly TypeNode AnyTn = new TypeNode.Fqn("kotlin.Any");
    static readonly TypeNode IntTn = new TypeNode.Fqn("kotlin.Int");
    static readonly TypeNode BoolTn = new TypeNode.Fqn("kotlin.Boolean");
    static readonly TypeNode VoidTn = new TypeNode.Fqn("void");
    static readonly TypeNode UnitTn = new TypeNode.Fqn("kotlin.Unit");
    static readonly TypeNode ContAnyTn = new TypeNode.Fqn("kotlin.coroutines.Continuation", new TypeNode[] { new TypeNode.Fqn("kotlin.Any") });
    static readonly TypeNode NullableContAnyTn = new TypeNode.Nullable(new TypeNode.Fqn(
        "kotlin.coroutines.Continuation", new TypeNode[] { new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")) }));
    static readonly TypeNode ContUnitTn = new TypeNode.Fqn("kotlin.coroutines.Continuation", new TypeNode[] { new TypeNode.Fqn("kotlin.Unit") });

    static bool IsUnitTn(TypeNode t) => t is TypeNode.Fqn { Args: null, Name: "void" or "kotlin.Unit" };
    static bool IsAnyTn(TypeNode t) => t is TypeNode.Fqn { Args: null, Name: "kotlin.Any" };
    static bool IsNothingTn(TypeNode t) => t is TypeNode.Fqn { Args: null, Name: "kotlin.Nothing" };

    const string ContinuationImplFqn = "kotlin.coroutines.clr.internal.ContinuationImpl";
    const string SuspendLambdaFqn = "kotlin.coroutines.clr.internal.SuspendLambda";
    // The CLR Task ABI is a physical lowering decision owned here. Its runtime types are compiler-authored picks:
    // each is selected from the configured core assembly (CoreRuntimeType) and carried scoped, so a same-named type in
    // another reference is never a candidate. No kotlin.clr alias declaration participates in the bridge.
    const string TaskBclFqn = "System.Threading.Tasks.Task";
    const string TaskCompletionSourceBclFqn = "System.Threading.Tasks.TaskCompletionSource";

    static TypeNode.Fqn CoreRuntimeType(ReferenceMetadataIndex refs, string metadataName, params TypeNode[] args) =>
        ReferenceMetadataIndex.ClrDefinitionType(refs.CoreType(metadataName) ?? throw new InvalidOperationException(
            $"bir2cir: suspend-lowering: the core assembly does not define '{metadataName}'"))
        with { Args = args.Length == 0 ? null : args };

    static TypeNode.Fqn CoreTaskType(ReferenceMetadataIndex refs, TypeNode result = null) => result == null
        ? CoreRuntimeType(refs, TaskBclFqn) : CoreRuntimeType(refs, TaskBclFqn + "`1", result);

    static TypeNode.Fqn CoreTaskCompletionSourceType(ReferenceMetadataIndex refs, TypeNode result) =>
        CoreRuntimeType(refs, TaskCompletionSourceBclFqn + "`1", result);

    // Whether a selected suspend declaration's physical return is the suspend ABI's completion type: the core Task
    // (no result) or Task<T>. The definition the reference denotes decides, never its spelling: a same-named Task in
    // another reference is a different declaration.
    internal static bool DenotesSuspendTask(ReferenceMetadataIndex refs, TypeNode.Fqn type) =>
        refs.DenotesCoreType(type, type.Args is { Length: > 0 } ? TaskBclFqn + "`1" : TaskBclFqn);

    internal static bool IsSuspendTaskDefinition(ReferenceMetadataIndex refs, Type type) => type.IsGenericType
        ? refs.IsCoreTypeDefinition(type.GetGenericTypeDefinition(), TaskBclFqn + "`1")
        : refs.IsCoreTypeDefinition(type, TaskBclFqn);

    // A selected referenced declaration's physical return spelling is a value-signature view that need not carry
    // its scope; its MethodDef states the Task it returns.
    internal static bool ReturnsSuspendTask(ReferenceMetadataIndex refs, ReferencedMethodDeclaration declaration) =>
        declaration.MethodDefinition is { } method && IsSuspendTaskDefinition(refs, method.ReturnType);
    // One module-private sink is synthesized into each app assembly that needs a Task bridge or suspend-main drain.
    // It implements the Kotlin Continuation protocol but completes a CLR TaskCompletionSource<T>.
    const string RootContinuationFqn = "kotlin.coroutines.clr.internal.RootContinuation";
    // A @RestrictsSuspension-scope (e.g. SequenceScope) suspend lambda's SM base. Same 2-arg (arity, completion)
    // ctor + create() protocol as SuspendLambda; RestrictedContinuationImpl pins EmptyCoroutineContext.
    const string RestrictedSuspendLambdaFqn = "kotlin.coroutines.clr.internal.RestrictedSuspendLambda";
    const string BaseContinuationImplFqn = "kotlin.coroutines.clr.internal.BaseContinuationImpl";
    // BaseContinuationImpl.create returns Continuation<Unit> (ContinuationImpl.kt:82/87); a CLR virtual override needs
    // an EXACT return-type match (no covariance), so the SM's create() must return Continuation<Unit>, NOT <Any>.
    const string IntrinsicsKtFqn = "kotlin.coroutines.intrinsics.IntrinsicsKt";
    // Top-level `throwOnFailure(result)` helper (ContinuationImpl.kt, package kotlin.coroutines.clr.internal).
    const string ThrowOnFailureOwner = "kotlin.coroutines.clr.internal.ContinuationImplKt";

    static readonly Dictionary<string, string> SuspendCoroutineIntrinsicOwners = new(StringComparer.Ordinal)
    {
        ["suspendCoroutine"] = "kotlin.coroutines.ContinuationKt",
        ["suspendCoroutineUninterceptedOrReturn"] = "kotlin.coroutines.intrinsics.IntrinsicsKt",
    };

    const string StartSuspendOwner = "kotlin.coroutines.clr.internal.ContinuationImplKt";

    // Null-check blocks and smart-cast locals may retain the declared nullable surface. Nullability does not
    // change the function-value ABI; receiver evaluation still performs the source null check before invocation.
    static bool IsSuspendFunctionType(TypeNode type) => type switch
    {
        TypeNode.Fn { Suspend: true } => true,
        TypeNode.Nullable nullable => IsSuspendFunctionType(nullable.Of),
        TypeNode.Oblivious oblivious => IsSuspendFunctionType(oblivious.Of),
        _ => false,
    };
    internal static bool IsCoroutineContextRead(BirCallStatic call,
        Func<string, SourceModuleIndex.Declaration?> selectedStdlibDeclaration) =>
        IsSelectedCoroutineGetter(call, selectedStdlibDeclaration, "kotlin.coroutines.ContinuationKt", "coroutineContext");

    static bool IsSelectedCoroutineGetter(BirCallStatic call,
        Func<string, SourceModuleIndex.Declaration?> selectedStdlibDeclaration, string owner, string property) =>
        (call.Args.OrDefault()?.Length ?? 0) == 0 && KotlinPropertyAccessors.IsCall(call, property, "get")
        && call.DeclarationId.OrDefault() is { } id
        && selectedStdlibDeclaration(id) is { Static: true, ParameterCount: 0 } declaration
        && declaration.Owner == owner && declaration.Name == property;

    const string CoroutineContextFqn = "kotlin.coroutines.CoroutineContext";
    const string ContinuationFqn = "kotlin.coroutines.Continuation";

}
