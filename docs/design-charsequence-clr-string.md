# CharSequence and Appendable on the CLR

Kotlin owns the source classifier and overload choice. The CLR does not let
DotKt add interfaces to sealed BCL types. Model storage separately from
the ability to perform an operation.

| Kotlin slot | Physical storage | Valid values (apart from null) |
| --- | --- | --- |
| String | System.String | the string |
| StringBuilder | System.Text.StringBuilder | the builder |
| CharSequence | System.Object | string, builder or nominal implementation |
| Appendable | System.Object | builder or nominal implementation |
| concrete implementation | its own type | the original instance |

## Binding and dispatch

The private stdlib records the source operation contracts. The runtime build
and every consuming assembly use the same physical representation; adding
a local implementation does not change anyone else's ABI. Kotlin metadata
and the existing declaration links carry the original types. Erased physical
overloads need distinct slots, not a second overload resolution.

`bir2cir` binds a CharSequence operation to a shared interface slot and
retains the selected key when the source target is consumed. Appendable
overloads use the selected declaration's parameter slots. Evaluate the
receiver and arguments once in source order. For nominal implementations,
invoke the selected interface method and keep its result, even when append
returns another object. For native receivers use statically bound runtime
operations. A store never invokes user code or produces a snapshot.

## Type checks and boundaries

An interface test alone would reject native values; an object test would
accept arbitrary values. Type checks admit the nominal contract and its
native implementations. Kotlin generic bounds remain source facts, not
CLR interface constraints that a native string or builder cannot meet.

A selected native signature still requires its declared CLR types.
String conversions belong at explicit string operations and selected
native string boundaries. For example, storing a builder in a Kotlin
CharSequence field preserves its identity and live length, whereas passing
its contents to a string constructor need not preserve either.
