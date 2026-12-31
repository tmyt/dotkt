using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DotKt.Bir;

// GitHub #10 — the .NET AWAITABLE PATTERN, bound from reference metadata (the bir2cir layer owns all CLR-metadata
// reading). The pattern is a `GetAwaiter()` — an instance MEMBER, or an `[Extension] static GetAwaiter(this X)` —
// returning an *awaiter* with `bool IsCompleted { get; }`, `T GetResult()` and `OnCompleted(Action)` (the
// INotifyCompletion member the cold-core resume binds). SuspendColdLowering's EmitAwaitPoint consumes an AwaitPlan and
// emits the SAME awaiter dance for Task / ValueTask / a WinRT IAsyncOperation / any custom awaitable — zero hardcoded
// per-type knowledge.
//
// The members are SELECTED once. For an `await` written in Kotlin, dll2klib selected them beside the `@ClrAwaitBridge`
// declaration the frontend resolved, and the bridge carries them as exact scoped MethodDef keys (AwaitProtocol). This
// file binds those keys to their declarations; it does not look for a GetAwaiter by name, and a key that does not
// denote a declaration on its named owner fails. Compiler-authored Task awaits make their own first selection,
// from the configured core library only.
//
// We bind the awaiter's INotifyCompletion.OnCompleted (NOT ICriticalNotifyCompletion.UnsafeOnCompleted): our cold core
// drives resume through `intercepted().resumeWith` (#7) and relies on OnCompleted to flow the ExecutionContext, exactly
// as the pre-#10 Task path did. OnCompleted is the pattern's MANDATORY member; UnsafeOnCompleted is an optional
// optimization (skips EC flow) that the C# builder uses because IT flows EC — a future refinement, not needed here.

sealed class AwaitPlan
{
    // EVERY type this plan names is a TEMPLATE, not a name plus a guess at its type arguments: a `TypeNode` in which
    // the awaitable's own type parameters appear as `Tv("type", i)` and an extension METHOD's as `Tv("method", i)`.
    // The consumer closes them once with the call site's two argument frames, so a declaration that permutes,
    // drops or fixes a type argument —
    // `Awaitable<A,B>.ConfigureAwait(bool): Configured<B,A>` — lowers to what the metadata says rather than to the
    // receiver's arguments copied positionally, which was `Configured<A,B>` and unverifiable IL.
    internal sealed class Chain
    {
        // The selected GetAwaiter: an instance member of the awaitable, or a static extension.
        public AwaitSlot GetAwaiter;
        public bool Extension;
        public bool ExtensionGeneric;
        // The selected extension's receiver stays open in its declaration frame. A configured extension additionally
        // derives its arguments from the selected configured application; a direct extension has kotc's arguments.
        public TypeNode[] ExtensionTypeArgs;
        public TypeNode ExtensionOpenReceiver;
        public TypeNode AwaiterTemplate;
        public AwaitSlot IsCompleted, OnCompleted, GetResult;
        public bool ReturnsValue;
    }

    // The awaitable definition: the declaring type of a member GetAwaiter, the receiver of an extension.
    public Type Awaitable;
    // Default (SynchronizationContext-capturing) path: GetAwaiter on the awaitable itself.
    public Chain Direct;
    // #3/#64 capture control (`await(captureContext = <bool>)`): the selected `ConfigureAwait(bool)` and the chain of
    // the configured awaitable it returns. Present ONLY on the capture-control bridge. ONE family for either Boolean
    // value — `ConfigureAwait(true)` and `ConfigureAwait(false)` return the same configured awaitable type — so a
    // runtime Boolean picks no type here.
    public AwaitSlot ConfigureAwait;
    public TypeNode ConfiguredAwaitableTemplate;   // ConfigureAwait's return type (the object GetAwaiter is called on)
    public TypeNode.Fqn ConfiguredMemberOwnerTemplate;
    public Chain Configured;
}

partial class ReferenceMetadataIndex
{
    readonly Dictionary<AwaitProtocol, AwaitPlan> _awaitPlanCache = new();
    readonly Dictionary<bool, AwaitProtocol> _coreTaskAwaitProtocols = new();

    // No projected bridge supplied a selection for this compiler-authored await.
    // Publish the same exact keys as a projected bridge, in the open declaration frame.
    internal AwaitProtocol CoreTaskAwaitProtocol(bool hasResult)
    {
        if (_coreTaskAwaitProtocols.TryGetValue(hasResult, out var cached)) return cached;

        Type RequiredCoreType(string name) => CoreType(name)
            ?? throw new InvalidOperationException($"await: the selected CLR core library has no '{name}' type");
        static MethodInfo Declared(Type owner, string name, Func<MethodInfo, bool> signature) =>
            MetadataDeclaredMembers.Methods(owner).SingleOrDefault(method => method.Name == name
                && method.IsPublic && !method.IsStatic && !method.IsGenericMethod && signature(method))
            ?? throw new InvalidOperationException($"await: '{owner.FullName}' has no matching declared '{name}' member");
        AwaitSlot Slot(MethodInfo method) => new(ClrDefinitionType(method.DeclaringType), NativeMethodKeyOf(method));

        var task = RequiredCoreType(hasResult ? "System.Threading.Tasks.Task`1" : "System.Threading.Tasks.Task");
        var getAwaiter = Declared(task, "GetAwaiter", method => method.GetParameters().Length == 0);
        var awaiter = getAwaiter.ReturnType.IsGenericType
            ? getAwaiter.ReturnType.GetGenericTypeDefinition() : getAwaiter.ReturnType;
        var boolean = RequiredCoreType("System.Boolean");
        var voidType = RequiredCoreType("System.Void");
        var action = RequiredCoreType("System.Action");
        var result = hasResult ? awaiter.GetGenericArguments().Single() : voidType;
        var isCompleted = Declared(awaiter, "get_IsCompleted",
            method => method.GetParameters().Length == 0 && method.ReturnType == boolean);
        var onCompleted = Declared(RequiredCoreType("System.Runtime.CompilerServices.INotifyCompletion"), "OnCompleted",
            method => method.GetParameters() is [{ ParameterType: var callback }] && callback == action && method.ReturnType == voidType);
        var getResult = Declared(awaiter, "GetResult",
            method => method.GetParameters().Length == 0 && method.ReturnType == result);

        return _coreTaskAwaitProtocols[hasResult] =
            new AwaitProtocol(new AwaitChain(Slot(getAwaiter), Slot(isCompleted), Slot(onCompleted), Slot(getResult)), null, null);
    }

    // Bind a protocol selected by dll2klib to its declarations.
    public AwaitPlan BindAwaitProtocol(AwaitProtocol protocol)
    {
        if (_awaitPlanCache.TryGetValue(protocol, out var cached)) return cached;
        var direct = SelectedAwaitMethod(protocol.Direct.GetAwaiter);
        var awaitable = direct.IsStatic ? ExtensionReceiverDefinition(direct) : direct.DeclaringType;
        var plan = new AwaitPlan { Awaitable = awaitable, Direct = BindAwaitChain(protocol.Direct, direct) };
        if (protocol.ConfigureAwait is { } configureSlot)
        {
            var configureAwait = SelectedAwaitMethod(configureSlot);
            if (configureAwait.IsStatic || configureAwait.DeclaringType != awaitable)
                throw new InvalidOperationException(
                    $"await: the selected ConfigureAwait is not declared on the awaitable '{awaitable.FullName}'");
            // `configured` is written in the AWAITABLE's type parameters (`Configured<B,A>`); the members found on its
            // DEFINITION are written in its own (`Configured<X,Y>`), so every type the definition names is
            // re-expressed through `configured`'s arguments — that composition is what makes a permuted declaration
            // come out permuted.
            var configured = SignatureValueTypes.Of(LinkMethodSignature(configureAwait, required: true).Return) as TypeNode.Fqn
                ?? throw new InvalidOperationException("await: the selected ConfigureAwait does not return a nominal awaitable");
            // A projected extension's selected applications are expressed in its
            // method frame. Apply its declared receiver before validating or
            // closing the configured chain, which starts in the awaitable's frame.
            if (plan.Direct.ExtensionOpenReceiver is { } receiverSlot &&
                SignatureValueTypes.Of(receiverSlot) is TypeNode.Fqn { Args: { Length: > 0 } receiverArguments })
                configured = (TypeNode.Fqn)TypedExecutableFrames.SubstituteType(
                    configured, [], 0, receiverArguments, typeScope: true);
            var configuredDef = ResolveSelectedType(configured);
            var viaConfigured = configured.Args ?? [];
            var getAwaiter = SelectedAwaitMethod(protocol.Configured.GetAwaiter);
            AwaitPlan.Chain chain;
            if (!getAwaiter.IsStatic)
            {
                var receiver = MetadataInterfaceRoot(configuredDef, viaConfigured);
                var candidates = configuredDef.IsInterface
                    ? MetadataInterfaceOwners(receiver)
                    : MetadataClassFrames(receiver).Select(frame => frame.Closed);
                // Projection and PE readers may spell the same nested type
                // scope differently. Compare the resolved applications.
                var selected = MetadataInterfaceRoot(getAwaiter.DeclaringType,
                    protocol.Configured.GetAwaiter.Owner.Args ?? []);
                var viewed = candidates.SingleOrDefault(selected.Equals)
                    ?? throw new InvalidOperationException(
                        $"await: the selected configured GetAwaiter on '{getAwaiter.DeclaringType?.FullName}' is not a member of '{configuredDef.FullName}'");
                plan.ConfiguredMemberOwnerTemplate = viewed.Owner;
                chain = BindAwaitChain(protocol.Configured, getAwaiter, viewed.Owner.Args);
            }
            else
            {
                if (ExtensionReceiverDefinition(getAwaiter) != configuredDef)
                    throw new InvalidOperationException(
                        $"await: the selected configured GetAwaiter extension does not receive '{configuredDef.FullName}'");
                // A GENERIC extension is instantiated by unifying its DECLARED receiver against the configured type:
                // the method's parameter #p sits at some position in the receiver's arguments, and the configured
                // type's argument at that position is what closes it. dll2klib selected only an extension whose every
                // type parameter appears there.
                var receiver = (TypeNode.Fqn)SignatureValueTypes.Of(LinkMethodSignature(getAwaiter, required: true).Parameters.Single());
                var receiverArgs = receiver.Args ?? [];
                var methodParams = getAwaiter.IsGenericMethodDefinition ? getAwaiter.GetGenericArguments() : Type.EmptyTypes;
                var typeArgs = new TypeNode[methodParams.Length];
                for (var p = 0; p < methodParams.Length; p++)
                {
                    var at = Array.FindIndex(receiverArgs, a => a is TypeNode.Tv { Scope: "method" } variable && variable.I == p);
                    if (at < 0 || at >= viaConfigured.Length)
                        throw new InvalidOperationException(
                            $"await: the selected configured GetAwaiter extension '{getAwaiter.DeclaringType?.FullName}' "
                            + $"does not determine its type parameter '{methodParams[p].Name}' from its receiver");
                    typeArgs[p] = viaConfigured[at];
                }
                chain = BindAwaitChain(protocol.Configured, getAwaiter, methodArguments: typeArgs);
                chain.ExtensionTypeArgs = typeArgs;
            }
            plan.ConfigureAwait = configureSlot;
            plan.ConfiguredAwaitableTemplate = configured;
            plan.Configured = chain;
        }
        _awaitPlanCache[protocol] = plan;
        return plan;
    }

    // Exact decoding: the slot's scoped owner and MethodDef key.
    MethodInfo SelectedAwaitMethod(AwaitSlot slot) =>
        ClrDeclarationMatching.DeclaredForNativeKey(this, ResolveSelectedType(slot.Owner), slot.MethodKey);

    internal IEnumerable<MethodInfo> AwaitReferenceMethods(AwaitProtocol selection)
    {
        var plan = BindAwaitProtocol(selection);
        IEnumerable<MethodInfo> Chain(AwaitPlan.Chain chain) =>
            new[] { chain.GetAwaiter, chain.IsCompleted, chain.OnCompleted, chain.GetResult }.Select(SelectedAwaitMethod);
        return plan.ConfigureAwait is { } configure
            ? Chain(plan.Direct).Append(SelectedAwaitMethod(configure)).Concat(Chain(plan.Configured))
            : Chain(plan.Direct);
    }

    static Type ExtensionReceiverDefinition(MethodInfo extension)
    {
        var parameters = extension.GetParameters();
        if (parameters.Length != 1)
            throw new InvalidOperationException(
                $"await: the selected GetAwaiter extension '{extension.DeclaringType?.FullName}' does not take one receiver");
        var receiver = parameters[0].ParameterType;
        return receiver.IsGenericType ? receiver.GetGenericTypeDefinition() : receiver;
    }

    // Move the selected GetAwaiter's exact signature into the bridge's frame. Reflection names do not describe
    // structural types inside that signature (for example, the T[] in TaskAwaiter<T[]>).
    AwaitPlan.Chain BindAwaitChain(AwaitChain selected, MethodInfo getAwaiter,
        TypeNode[] ownerArguments = null, TypeNode[] methodArguments = null)
    {
        var signature = LinkMethodSignature(getAwaiter, required: true);
        methodArguments ??= [];
        var awaiterTemplate = TypedExecutableFrames.SubstituteType(SignatureValueTypes.Of(signature.Return), methodArguments, methodArguments.Length,
            ownerArguments, typeScope: ownerArguments != null) as TypeNode.Fqn
            ?? throw new InvalidOperationException("await: the selected GetAwaiter does not return a nominal awaiter");
        var awaiter = ResolveSelectedType(awaiterTemplate);
        MethodInfo InstanceMember(AwaitSlot member)
        {
            if (!ScopeDenotes(member.Owner, awaiter))
                throw new InvalidOperationException(
                    $"await: the selected awaiter member owner '{member.Owner.Name}' is not the awaiter '{awaiter.FullName}'");
            var method = ClrDeclarationMatching.DeclaredForNativeKey(this, awaiter, member.MethodKey);
            if (method.IsStatic)
                throw new InvalidOperationException($"await: the selected awaiter member on '{awaiter.FullName}' is static");
            return method;
        }
        InstanceMember(selected.IsCompleted);
        var result = InstanceMember(selected.GetResult);
        var notifyCompletion = CoreType("System.Runtime.CompilerServices.INotifyCompletion");
        var completionSlot = SelectedAwaitMethod(selected.OnCompleted);
        if (notifyCompletion == null || completionSlot.DeclaringType != notifyCompletion
            || completionSlot.IsStatic || completionSlot.Name != "OnCompleted"
            || !MetadataClassFrames(MetadataInterfaceRoot(awaiter, awaiterTemplate.Args ?? []))
                .SelectMany(frame => MetadataInterfaceOwners(frame.Closed))
                .Any(frame => frame.Definition == notifyCompletion))
            throw new InvalidOperationException($"await: '{awaiter.FullName}' does not implement its selected INotifyCompletion slot");
        return new AwaitPlan.Chain
        {
            GetAwaiter = selected.GetAwaiter,
            Extension = getAwaiter.IsStatic,
            ExtensionGeneric = getAwaiter.IsStatic && getAwaiter.IsGenericMethodDefinition,
            ExtensionOpenReceiver = getAwaiter.IsStatic ? signature.Parameters.Single() : null,
            AwaiterTemplate = awaiterTemplate,
            IsCompleted = selected.IsCompleted,
            OnCompleted = selected.OnCompleted,
            GetResult = selected.GetResult,
            ReturnsValue = result.ReturnType != CoreType("System.Void"),
        };
    }

}
