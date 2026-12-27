package DotKt.Runtime.CompilerServices

// A witness for the selected Kotlin comparison, independent of any native
// IComparable slots the receiver also implements. Follow Comparable's
// contravariance so the witness also applies to narrower argument views.
@PublishedApi
internal interface KotlinComparableSlot<in T> {
    // T selects the slot. Its argument is transported in the ordinary Kotlin
    // form; the producer bridge owns conversion to its implementation slot.
    fun compareKotlinTo(other: Any?): Int
}
