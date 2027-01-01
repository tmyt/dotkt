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

## Kotlin calling contract

Kotlin-to-Kotlin suspend calls use a cold continuation-based entry point conceptually shaped as:

```text
f$dotkt_suspend(args..., completion: Continuation<T>): Any?
```

It returns the result directly when it completes synchronously or `COROUTINE_SUSPENDED` when it will resume the supplied continuation later. Kotlin calls do not route through the public `Task<T>` wrapper.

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
