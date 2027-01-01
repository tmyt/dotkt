# Coroutine cold core + CLR Task bridge

This document describes DotKt's internal coroutine representation. See the
[coroutine ABI](coroutine-abi.md) for the public CLR signatures, exception
mapping, and cancellation contract.

## Cold entry and Task boundary

Kotlin suspend calls enter continuation-based code directly. They do not call
the CLR-facing method and await the Task it returns. A cold entry runs when its
caller invokes it: it returns a value (including `Unit`) or throws
synchronously, or returns the stdlib's `COROUTINE_SUSPENDED` sentinel and
completes through the supplied continuation later.

For a Kotlin implementation, the CLR-facing method starts the selected
cold body immediately with a root continuation backed by
`TaskCompletionSource<T>`. A synchronous return
completes the sink directly; after suspension the root continuation completes
it. A synchronous exception also goes through the root's failure handling.
The bridge resolves the Task family from the target core assembly, not by
matching the names of types in unrelated assemblies.

For virtual and abstract members, the Kotlin continuation and CLR Task views
have corresponding dispatch slots. A
[split owner-dependent family](design-projected-generic-constraints.md#owner-dependent-suspend-families)
can also expose a material CLR core. The continuation entry keeps a
selected Kotlin body on the cold path; for a selected CLR implementation,
it awaits the core's Task using the caller's original completion. Across
DLLs the published continuation link associates the selected Kotlin
suspend method with its cold MethodDef. The consumer uses that exact
metadata link; the generated name is not a lookup rule. For stdlib
references, the paired image map identifies the corresponding runtime
definition.

## Cold-entry shapes and resumption (§11)

The physical cold entry takes an erased `Continuation<object>` completion and
returns `object`. Erasure and boxing let reference and value results use the
same continuation protocol. Cold entries for concrete bodies with suspension
points drive generated state machines. Bodies that do not suspend can use a
direct entry, and abstract declarations have slots without bodies. In a state
machine, catch/finally and nested protected regions are lowered into resumable
routes before segmentation.

Named state machines and suspend lambdas share the stdlib's
[`BaseContinuationImpl` protocol](../libraries/stdlib/clr/kotlin/coroutines/clr/internal/ContinuationImpl.kt).
Generated machines select the declared base members for their overrides;
that selection does not depend on inspecting the base method bodies.
Invoking a stored suspend value creates a fresh frame with the caller's
completion: arities zero and one have dedicated `create` slots, and higher
arities pass the boxed argument vector to the array form of `create`.
Restricted state machines use the restricted bases and an empty coroutine
context.

The resume loop carries `Result<Any?>` through the completion chain. It unwraps
the result only at the generated `invokeSuspend(object)` boundary, where a
failed raw resume is rethrown. A suspended step returns without releasing its
interceptor. A returned value or thrown exception becomes `Result.success` or
`Result.failure` before release and handoff; a successful `null` or a
successful exception object is not a failure. The loop can continue directly
through a completion that is itself a state machine.

Named cold entries and unintercepted suspend-value kickoff use the initial-step
entry on the base. On synchronous return or throw it releases any intercepted
continuation without resuming the completion. If the step suspends, the resumed
path owns release. The intercepted continuation is cached for the lifetime of
the frame, and its cache slot is retired before invoking the release callback.

## Awaiting a CLR computation

`dll2klib` projects metadata-only suspend `await` declarations in reference
KLIBs, not in the Kotlin frontend stdlib. It records the selected awaiter
protocol, including a configured chain where the referenced API provides one.
`kotc` resolves the Kotlin declaration and carries the protocol in BIR.
`bir2cir` consumes the selected CLR operands to obtain and store the awaiter
once. A completed awaiter proceeds directly to `GetResult`; otherwise
`OnCompleted` registers a resume callback and the state machine suspends.
The callback uses the intercepted continuation when one is installed. The
state machine calls `GetResult` at the continuation point, so exceptions are
handled by the Kotlin body rather than by an unrelated Task wrapper. See
[Awaiting .NET awaitables](coroutine-abi.md#awaiting-net-awaitables-from-kotlin)
for the projected surface.

`bir2cir` also owns the cold state machines and Task bridges. `ilemit` emits
the selected CIR declarations and operands without reconstructing suspend or
awaiter semantics.

## Library and test boundary (§13)

Coroutine builders determine when and how to start a continuation. The Kotlin
stdlib's `sequence { }` uses a restricted coroutine driven by the iterator:
requesting the next value resumes the saved continuation. This does not turn
the coroutine into a Task. The stdlib's `suspendCoroutine` protocol buffers
a synchronous resume through `SafeContinuation`, which lets the caller
distinguish immediate completion from suspension.

`runBlocking`, `delay`, and structured-concurrency APIs such as `Job` belong to
the separate [kotlinx.coroutines CLR port](user/supported-features.md#external-kotlinx-libraries),
not to the compiler. The compiler's [test support](../tests/support/coroutines/CoroutineTestSupport.kt)
drives public continuation primitives without depending on that library.
Focused regression coverage includes
[resume result propagation](../tests/coroutines/fixtures/SuspendExceptionAndContextTests.kt) and
[interceptor lifecycle](../tests/coroutines/fixtures/CoroutineContextInterceptionTests.kt).
