# Kotlin `suspend` to CLR ABI

This document fixes the public boundary between Kotlin coroutines and ordinary CLR callers. The internal lowering is described in [design-coroutine-cold-core-task-bridge.md](design-coroutine-cold-core-task-bridge.md).

## Public contract

| Kotlin declaration | CLR-visible method |
|---|---|
| `suspend fun f(...): T` | `Task<T> f(...)` |
| `suspend fun f(...): Unit` | `Task f(...)` |
| `suspend fun f(...): Unit?` | `Task<kotlin.Unit?> f(...)` |

The return type is determined by the declaration of the slot. A generic
`suspend fun read(): T` still returns `Task<T>` when `T` is instantiated with
`Unit`. It does not become the non-generic `Task` of a declaration returning
`Unit` directly. See [the two interface slots in SuspendUnitSlotTests](../tests/roundtrip/bidirectional/consumer/SuspendUnitSlotTests.cs).

The exported Task method has no hidden `Continuation` parameter. C# and F# consume it as an ordinary task-returning method:

```csharp
var value = await ProducerKt.f(...);
```

A call starts the computation immediately. Synchronous success returns an already-completed task.
The exception and cancellation rules below apply to both synchronous and resumed completion.

### Owner-constrained virtual suspend methods

For example, this Kotlin interface has a caller-facing method with one CLR
method type parameter:

```kotlin
interface Completion<T> {
    suspend fun <U : T> complete(value: U, pause: suspend () -> Unit): Any
}
```

The CLR caller sees `Task<object> complete<U>(U value, Func<Task> pause) where U : T`.
An open member of a Kotlin class with the same signature has the same caller
shape.
With a `Completion<Root>` and a `Leaf : Root`, C# calls it normally:

```csharp
Task<object> result = completion.complete<Leaf>(leaf, () => Task.CompletedTask);
```

The caller-facing method is not the override point. For this declaration, a
C# implementation of the interface supplies `completeCore<U>`:

```csharp
sealed class NativeCompletion : Completion<Root>
{
    async Task<object> Completion<Root>.completeCore<U>(
        U value, Func<Task> pause, Func<U, Func<Task>, Task<object>>? implementation)
    {
        if (implementation is not null)
            return await implementation(value, pause);
        await pause();
        return "native";
    }
}
```

The core receives the actual material value, not the caller's proof of
`U : T`; it has no such bound. In a class the core is protected and a C#
subclass overrides it. When there is a Kotlin implementation, the compiler
supplies its callback as the last argument. A concrete class core
invokes it by default, so an override can call
`base.completeCore(value, pause, implementation)` to run the selected Kotlin
body without re-entering its own override. An abstract slot with no Kotlin
body passes null instead. Implement only the core: there is no second
continuation or proof-bearing interface method for a C# class to supply.

If an open Kotlin override narrows the result from `Any` to `String`, use
the narrower `Task<string>` class core and a callback returning
`Task<string>` in a C# subclass. The inherited wider class core is sealed
on that override; it is not an alternate customization point. The base
caller still returns `Task<object>`. An explicit CLR interface
reimplementation is independent of the class core and affects dispatch
through that interface, including from Kotlin.

This projection applies to virtual Kotlin slot families with a single
CLR-expressible owner bound per non-reified method type parameter. A
supported fixed bound after owner substitution stays in that family.
Results must be concrete scalars;
parameters can be material method type variables, unchanged scalar slots,
or direct suspend callbacks with supported closed scalar inputs and
results. It does not project callbacks that depend on a generic binder or
promise the same API for other generic shapes. Compiler-generated projected
entries and the number or order of their proof arguments are not a C#
calling convention. See
[owner-dependent suspend families](design-projected-generic-constraints.md#owner-dependent-suspend-families)
for the representation split.

## Kotlin calling contract

Kotlin-to-Kotlin suspend calls use a cold continuation-based entry point conceptually shaped as:

```text
f$dotkt_suspend(args..., completion: Continuation<T>): Any?
```

It returns the result directly when it completes synchronously or
`COROUTINE_SUSPENDED` when it will resume the supplied continuation later.
Kotlin calls do not route through the public Task-returning caller. A selected
Kotlin body keeps its continuation path; if virtual dispatch selects a CLR
implementation of a suspend core, the continuation entry awaits that
implementation's Task with the original Kotlin completion.

At a CLR export boundary, DotKt creates a root continuation backed by `TaskCompletionSource<T>` and connects the cold entry point to the public task. This preserves Kotlin coroutine composition internally while presenting a conventional .NET API.

When a separately compiled caller uses the cold entry, its callable signature
and completion protocol are part of the [published ABI](design-binary-compatibility.md#the-promise)
from 0.10.0 stable, even though a C# caller normally uses the task entry.

## Awaiting .NET awaitables from Kotlin

DotKt projects a metadata-only `suspend` `await()` into the reference KLIB for the .NET
awaitable pattern. It supports a parameterless instance `GetAwaiter()` and a CLR
extension `GetAwaiter(this X)` from a referenced assembly. The awaiter must expose
`bool IsCompleted` and a parameterless `GetResult()`, and implement `INotifyCompletion`.
The Kotlin result type comes from `GetResult()` (`void` becomes `Unit`).

`Task`, `ValueTask`, and custom awaitables can use their own awaiters. For example,
WinRT `IAsyncOperation<T>` can use `.await()` when the assembly providing its extension
`GetAwaiter()` is referenced and the projected `await` extension is in scope.

The bridge obtains the awaiter once. If `IsCompleted` is true, it calls `GetResult()`
immediately. Otherwise it registers the continuation with `OnCompleted` and calls
`GetResult()` when the coroutine resumes.

## Exceptions and cancellation

- A non-cancellation exception escaping an exported suspend function faults its returned task.
- An exception from `GetResult()` is rethrown into the Kotlin coroutine.
- Kotlin `CancellationException` and CLR `OperationCanceledException` cancel the exported task.
  For `OperationCanceledException`, the bridge also passes through its cancellation token.
- `CancellationToken` is not an implicit parameter of every suspend function. Token-based APIs are explicit interop and library design.

## Non-contractual details

Private state-machine class names, private helper names, `TaskCompletionSource` allocation strategy, and synchronous fast-path optimizations are implementation details. They may change without changing the ABI above.

Known bugs and unsupported shapes belong in [GitHub Issues](https://github.com/tmyt/dotkt/issues), not in this contract.
