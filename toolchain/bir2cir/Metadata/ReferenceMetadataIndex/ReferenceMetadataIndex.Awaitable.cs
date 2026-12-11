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
// denote a declaration on its named owner fails. The one compiler-authored await (the `suspend fun main` drain of
// Task<T>) makes its own first selection, from the configured core assembly only.
//
// We bind the awaiter's INotifyCompletion.OnCompleted (NOT ICriticalNotifyCompletion.UnsafeOnCompleted): our cold core
// drives resume through `intercepted().resumeWith` (#7) and relies on OnCompleted to flow the ExecutionContext, exactly
// as the pre-#10 Task path did. OnCompleted is the pattern's MANDATORY member; UnsafeOnCompleted is an optional
// optimization (skips EC flow) that the C# builder uses because IT flows EC — a future refinement, not needed here.

sealed class AwaitPlan
{
    // EVERY type this plan names is a TEMPLATE, not a name plus a guess at its type arguments: a `TypeNode` in which
    // the awaitable's own type parameters appear as `Tv("type", i)` and an extension METHOD's as `Tv("method", i)`.
    // The consumer closes them with the call site's arguments (`SubstituteTypeParameters` /
    // `SubstituteMethodTypeParameters`), so a declaration that PERMUTES, drops or fixes a type argument —
    // `Awaitable<A,B>.ConfigureAwait(bool): Configured<B,A>` — lowers to what the metadata says rather than to the
    // receiver's arguments copied positionally, which was `Configured<A,B>` and unverifiable IL.
    internal sealed class Chain
    {
        // The selected GetAwaiter: an instance member of the awaitable, or a static extension.
        public AwaitSlot GetAwaiter;
        public bool Extension;
        public bool ExtensionGeneric;
        // A GENERIC extension on the CONFIGURED awaitable is instantiated here, by unifying its declared receiver
        // against the configured type, so the emitter passes what the metadata determined rather than re-deriving it.
        public TypeNode[] ExtensionTypeArgs;
        public TypeNode ExtensionOpenReceiver;
        public TypeNode AwaiterTemplate;
        public AwaitSlot IsCompleted, OnCompleted, GetResult;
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
    public Chain Configured;
}

partial class ReferenceMetadataIndex
{
    readonly Dictionary<AwaitProtocol, AwaitPlan> _awaitPlanCache = new();

    // Bind a protocol selected by dll2klib (or by CoreAwaitProtocol) to its declarations.
    public AwaitPlan BindAwaitProtocol(AwaitProtocol protocol)
    {
        if (_awaitPlanCache.TryGetValue(protocol, out var cached)) return cached;
        var direct = SelectedAwaitMethod(protocol.Direct.GetAwaiter);
        var awaitable = direct.IsStatic ? ExtensionReceiverDefinition(direct) : direct.DeclaringType;
        var plan = new AwaitPlan { Awaitable = awaitable, Direct = BindAwaitChain(protocol.Direct, direct, direct.ReturnType) };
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
            var configured = configureAwait.ReturnType;
            var configuredDef = configured.IsGenericType ? configured.GetGenericTypeDefinition() : configured;
            var viaConfigured = configured.IsGenericType ? configured.GetGenericArguments() : Type.EmptyTypes;
            var getAwaiter = SelectedAwaitMethod(protocol.Configured.GetAwaiter);
            AwaitPlan.Chain chain;
            if (!getAwaiter.IsStatic)
            {
                var viewed = ConfiguredMemberView(configuredDef, getAwaiter);
                chain = BindAwaitChain(protocol.Configured, getAwaiter, viewed.ReturnType, viaConfigured);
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
                var receiver = getAwaiter.GetParameters()[0].ParameterType;
                var receiverArgs = receiver.IsGenericType ? receiver.GetGenericArguments() : Type.EmptyTypes;
                var methodParams = getAwaiter.IsGenericMethodDefinition ? getAwaiter.GetGenericArguments() : Type.EmptyTypes;
                var typeArgs = new TypeNode[methodParams.Length];
                for (var p = 0; p < methodParams.Length; p++)
                {
                    var at = Array.FindIndex(receiverArgs, a => a.IsGenericParameter
                        && a.DeclaringMethod != null && a.GenericParameterPosition == p);
                    if (at < 0 || at >= viaConfigured.Length)
                        throw new InvalidOperationException(
                            $"await: the selected configured GetAwaiter extension '{getAwaiter.DeclaringType?.FullName}' "
                            + $"does not determine its type parameter '{methodParams[p].Name}' from its receiver");
                    typeArgs[p] = NetTypeTemplate(viaConfigured[at]);
                }
                chain = BindAwaitChain(protocol.Configured, getAwaiter, getAwaiter.ReturnType, viaConfigured, typeArgs);
                chain.ExtensionTypeArgs = typeArgs;
                chain.ExtensionOpenReceiver = NetTypeTemplate(receiver);
            }
            plan.ConfigureAwait = configureSlot;
            plan.ConfiguredAwaitableTemplate = NetTypeTemplate(configured);
            plan.Configured = chain;
        }
        _awaitPlanCache[protocol] = plan;
        return plan;
    }

    // The compiler-authored await of `suspend fun main`: its provider is chosen here, for the first time, from the
    // configured core assembly — never by searching the reference set. Each member must be the single declaration
    // that conforms to the pattern; anything else is a malformed core library.
    public AwaitProtocol CoreAwaitProtocol(string coreMetadataName)
    {
        var awaitable = _universe.CoreType(coreMetadataName)
            ?? throw new InvalidOperationException($"await: the core assembly does not define '{coreMetadataName}'");
        var getAwaiter = SingleCoreMember(awaitable, "GetAwaiter", 0, _ => true);
        var awaiter = getAwaiter.ReturnType.IsGenericType ? getAwaiter.ReturnType.GetGenericTypeDefinition() : getAwaiter.ReturnType;
        var isCompleted = awaiter.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(property => property.Name == "IsCompleted" && property.GetIndexParameters().Length == 0)
            .Select(property => property.GetGetMethod()).Where(getter => getter != null).ToArray();
        if (isCompleted.Length != 1)
            throw new InvalidOperationException($"await: the core '{awaiter.FullName}' has {isCompleted.Length} IsCompleted getters, not one");
        var action = _universe.CoreType("System.Action");
        var onCompleted = SingleCoreMember(awaiter, "OnCompleted", 1, m => m.GetParameters()[0].ParameterType == action);
        var getResult = SingleCoreMember(awaiter, "GetResult", 0, _ => true);
        AwaitSlot Slot(MethodInfo method) => new(ClrDefinitionType(method.DeclaringType), NativeMethodKeyOf(method));
        return new AwaitProtocol(new AwaitChain(Slot(getAwaiter), Slot(isCompleted[0]), Slot(onCompleted), Slot(getResult)),
            null, null);
    }

    static MethodInfo SingleCoreMember(Type owner, string name, int parameters, Func<MethodInfo, bool> conforms)
    {
        var candidates = owner.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.Name == name && !m.IsGenericMethodDefinition && m.GetParameters().Length == parameters && conforms(m))
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : throw new InvalidOperationException(
            $"await: the core '{owner.FullName}' has {candidates.Length} conforming '{name}' declarations, not one");
    }

    // Exact decoding: the slot's scoped owner and MethodDef key.
    MethodInfo SelectedAwaitMethod(AwaitSlot slot) =>
        ClrDeclarationMatching.DeclaredForNativeKey(this, ResolveSelectedType(slot.Owner), slot.MethodKey);

    static Type ExtensionReceiverDefinition(MethodInfo extension)
    {
        var parameters = extension.GetParameters();
        if (parameters.Length != 1)
            throw new InvalidOperationException(
                $"await: the selected GetAwaiter extension '{extension.DeclaringType?.FullName}' does not take one receiver");
        var receiver = parameters[0].ParameterType;
        return receiver.IsGenericType ? receiver.GetGenericTypeDefinition() : receiver;
    }

    // The selected member GetAwaiter as the configured type sees it: a base declaration's return is re-expressed in the
    // configured definition's own parameters by walking its exact base chain to that declaration.
    static MethodInfo ConfiguredMemberView(Type configuredDef, MethodInfo selected)
    {
        for (var level = configuredDef; level != null; level = level.BaseType)
        {
            var definition = level.IsGenericType ? level.GetGenericTypeDefinition() : level;
            if (definition != selected.DeclaringType) continue;
            return level.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Single(method => method.MetadataToken == selected.MetadataToken && method.Module == selected.Module);
        }
        throw new InvalidOperationException(
            $"await: the selected configured GetAwaiter on '{selected.DeclaringType?.FullName}' is not a member of '{configuredDef.FullName}'");
    }

    // `awaiterReturn` is the selected GetAwaiter's return as the awaitable sees it; the awaiter members are declared on
    // that exact definition and nowhere else.
    AwaitPlan.Chain BindAwaitChain(AwaitChain selected, MethodInfo getAwaiter, Type awaiterReturn,
        Type[] viaType = null, TypeNode[] viaMethod = null)
    {
        var awaiter = awaiterReturn.IsGenericType ? awaiterReturn.GetGenericTypeDefinition() : awaiterReturn;
        foreach (var member in new[] { selected.IsCompleted, selected.OnCompleted, selected.GetResult })
        {
            if (!ScopeDenotes(member.Owner, awaiter))
                throw new InvalidOperationException(
                    $"await: the selected awaiter member owner '{member.Owner.Name}' is not the awaiter '{awaiter.FullName}'");
            if (ClrDeclarationMatching.DeclaredForNativeKey(this, awaiter, member.MethodKey).IsStatic)
                throw new InvalidOperationException($"await: the selected awaiter member on '{awaiter.FullName}' is static");
        }
        return new AwaitPlan.Chain
        {
            GetAwaiter = selected.GetAwaiter,
            Extension = getAwaiter.IsStatic,
            ExtensionGeneric = getAwaiter.IsStatic && getAwaiter.IsGenericMethodDefinition,
            AwaiterTemplate = NetTypeTemplate(awaiterReturn, viaType, viaMethod),
            IsCompleted = selected.IsCompleted,
            OnCompleted = selected.OnCompleted,
            GetResult = selected.GetResult,
        };
    }

    /// A .NET type as a CIR type TEMPLATE: its structure kept whole, with each generic parameter left as the
    /// positional variable the consumer closes — `Tv("type", i)` for the awaitable's own, `Tv("method", i)` for an
    /// extension method's. This is why a declaration is lowered as DECLARED: `Configured<B,A>` comes out with its
    /// arguments in the declaration's order, and a fixed argument (`Configured<int>`) comes out fixed, where reusing
    /// the receiver's arguments positionally produced a type the member does not live on. Every nominal head keeps the
    /// scope of the definition it denotes, so no later pass re-finds it by name.
    ///
    /// The two `via` maps RE-EXPRESS a parameter that belongs to an inner declaration: a member found on
    /// `Configured<X,Y>`'s definition speaks in X,Y, and `viaType` says which of the awaitable's arguments each of
    /// those IS; `viaMethod` does the same for an extension method's parameters, already resolved to templates. One
    /// composition here means the plan carries a single vocabulary and its consumer makes a single substitution.
    TypeNode NetTypeTemplate(Type t, Type[] viaType = null, TypeNode[] viaMethod = null)
    {
        if (t.IsGenericParameter)
        {
            var pos = t.GenericParameterPosition;
            if (t.DeclaringMethod != null)
                return viaMethod != null && pos < viaMethod.Length
                    ? viaMethod[pos] : new TypeNode.Tv("method", pos);
            return viaType != null && pos < viaType.Length
                ? NetTypeTemplate(viaType[pos]) : new TypeNode.Tv("type", pos);
        }
        // Preserve every segment's metadata arity. ilemit treats a name containing a backtick as already complete;
        // stripping only the innermost suffix would collapse Outer`1+Awaiter`1 into the different legal type
        // Outer`1+Awaiter`2.
        var definition = t.IsGenericType ? t.GetGenericTypeDefinition() : t;
        return new TypeNode.Fqn(ReferenceMetadataReader.ExactPhysicalMetadataName(definition), t.IsGenericType
            ? t.GetGenericArguments().Select(a => NetTypeTemplate(a, viaType, viaMethod)).ToArray()
            : null)
        {
            Assembly = IsCoreSignaturePrimitive(definition) ? null : LinkAssemblyName(definition.Assembly.GetName().Name),
        };
    }
}
