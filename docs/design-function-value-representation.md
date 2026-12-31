# Function-value representation

### Typed callbacks for .NET callers

An ordinary, concrete CLR entry with a boxable wide callback accepts or returns a
typed delegate. A C# caller can pass a lambda, select different arities by its
parameter list, or invoke the returned delegate without building an argument array.
The producer owns the public delegate definition for each used arity and result
kind. Its assembly-qualified identity, generic parameter order, variance and
`Invoke` signature are part of that entry's CLR contract. Two libraries need not
publish interchangeable delegate types; use a lambda or method group between them.

This is a projection at a CLR boundary, not a second Kotlin function family.
Only winning projections publish definitions. Kotlin consumers follow the
linked Kotlin entry, including across DLLs. The conversion code and classes
holding the callback are private implementation details. This projection does
not make a byref-like slot boxable or change a declared CLR delegate's identity.

Ordinary Kotlin function values use identity-preserving
carriers; native CLR delegates are projected as nominal SAM types.

## Ordinary Kotlin function values

Non-suspend functions use a delegate through arity 22 and a shared interface above it. Boxable parameter and result slots
use `object`, including a Unit result, whose value is the Kotlin Unit singleton. Conversion happens
at invocation and typed consumption. Assignments, parameter/result variance, nullable storage,
generic containers, and `Any` views retain the same function object.

For example, these functions return the original object without allocating a new delegate:

```kotlin
fun <T> narrow(f: (Any?) -> Any?): (T) -> Any? = f
fun <T, R> widen(f: (T) -> R): (T) -> Any? = f
```

The common carrier avoids relying on CLR delegate variance between value-type instantiations.
Kotlin function identity, equality, and hash behavior remain consistent across ordinary value flow
and DLL boundaries. Nullable functions preserve null. A delegate can retain exact byref-like
slots; a boxed vector cannot.

Arities 0–16 use BCL `Func` carriers. Arities 17–22 use the stdlib's canonical `KFunc` family;
its accompanying `KAction` definitions remain part of the compiler-owned wide-delegate surface.
An extension or context receiver counts toward the arity. At arity 23 and above, ordinary functions
share the stdlib's `IFunctionN` TypeDef. Its `Arity` and `Invoke(object[])` form the invocation
protocol, not the Kotlin signature. That signature comes from the linked FIR declaration. Use the
selected slot to create the view; neither the CLR interface nor a method name identifies the slot.

An invocation evaluates the receiver and arguments once in order and allocates a fresh vector.
Value arguments and results cross the boundary boxed. The generated entry validates the vector
length before invoking the selected typed target. An unboxable parameter or return is not
representable in this protocol. The compiler does not reinterpret an explicitly selected CLR
delegate as a vector function. See [dotkt-semantics.md §8e-bis](dotkt-semantics.md#8e-bis-ordinary-kotlin-function-values-use-identity-preserving-carriers).

## Suspend function values

Suspend values use the coroutine protocol at every arity. Zero and one argument
have dedicated entries. For two or more, including 23 and above, the caller
evaluates the Kotlin arguments once in order and passes an exact-length object
array to `startSuspendUninterceptedOrReturnN`. The completion is separate and
does not contribute to the arity. The generated `create(args, completion)`
rejects either a short or a long vector before entering the user body. The
call either returns synchronously or suspends and resumes via the continuation.
The array is a compiler protocol, not a public C# delegate or Task signature.

## Native CLR delegate boundary

Every imported CLR delegate, including `System.Func` and `System.Action`, is a nominal Kotlin
callable SAM type. Imported declarations and overrides keep that exact identity. For example,
a native `Func<int,int>` parameter is projected as `System.Func2<Int, Int>`, and a Kotlin override
names that nominal type. Distinct delegate types remain distinct overload parameter types even
when their `Invoke` signatures match.

Lambda literals and stored Kotlin function values can cross this boundary through SAM conversion.
The native delegate uses its declared parameter and result types; a native conversion does not make
it the same source type as an ordinary Kotlin function value. When nominal overloads are ambiguous,
an explicit SAM constructor selects the delegate type.

A literal bound directly to a native callback keeps its exact signature, including Span parameters
and byref-like results. Stored ordinary function operands enter their carrier representation before
SAM adaptation. Erasing native Span slots to `object` would require illegal boxing and is not valid.
See [dotkt-semantics.md §8e](dotkt-semantics.md#8e-a-net-delegate-is-a-nominal-kotlin-fun-interface).

## Metadata and layer ownership

`kotc` preserves source function types. `bir2cir` selects carriers and adapters and records only the slot
roles and differences from linked FIR and native signatures in `KotlinDotKtAbi`.
`ilemit` emits concrete CIR only. `dll2klib` restores the source signatures from the metadata, including
nested/nullable functions, receiver/context functions, and generic containers. Inline and default
payloads retain the same source facts.

Common library sources require no special cases for individual functions or libraries.
`FunctionValueRepresentation` and `BirTypeLowering` own ordinary storage; native delegate projection
and resolution preserve the exact CLR declaration separately.

## Verification coverage

- `tests/basic/fixtures/FunctionVarianceTests.kt` covers ordinary value flow, invocation, identity,
  equality, and hash behavior.
- `tests/roundtrip/producer/FunctionVariance.kt` and `tests/roundtrip/consumer/FunctionVarianceTests.kt`
  cover source signatures, identity, and inline/default behavior across a DLL boundary.
- `tests/roundtrip/producer/FunctionObjectSlots.kt` and `tests/roundtrip/consumer/FunctionObjectSlotTests.kt`
  cover objects of classes that implement function types in slots reached through star projections and
  generic code.
- `tests/interop/consumer/fixtures/NominalFunctionDelegateTests.kt` and
  `tests/interop/consumer/fixtures/StoredDelegateConversionTests.kt` cover native SAMs and conversions.
- `tests/interop/consumer/fixtures/UnitDelegateAdapterTests.kt` covers exact callback signatures,
  generic frames, captured functions, and Span callbacks.

The ILVerify harness classifies the specific Span-return `ReturnPtrToStack` findings reproduced by
C# controls as `SPAN-VERIFIER-LIMIT`, and retains their runtime tests. Other diagnostics and incomplete
verifier runs still fail.
