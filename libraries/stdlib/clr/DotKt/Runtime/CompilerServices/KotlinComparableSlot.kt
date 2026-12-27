package DotKt.Runtime.CompilerServices

// Deliberately invariant: the CLR's contravariant IComparable<T> can dispatch
// to a more-derived IComparable<Any> instead of the selected Kotlin slot.
// Compiled producer types implement this physical interface across DLLs.
@PublishedApi
internal interface KotlinComparableSlot<T> {
    // T selects the slot. Its argument is transported in the ordinary Kotlin
    // form; the producer bridge owns conversion to its implementation slot.
    fun compareKotlinTo(other: Any?): Int
}
