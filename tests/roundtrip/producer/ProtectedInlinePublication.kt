package roundtrip.protectedinline

import kotlin.clr.ClrField
import kotlin.clr.ClrRef
import kotlin.clr.byref

class InlinePayload<T>(val value: T)

open class InlinePropertyBase<A, B>(val marker: A, protected val selected: B)

open class InlinePropertyAncestor<T>(seed: T) :
    InlinePropertyBase<String, InlinePayload<T>>("base", InlinePayload(seed))

fun assignInlineLocation(location: ClrRef<Int>, value: Int, repeated: Int = value) {
    check(repeated == value)
    location.value = value
}

open class PublishedInlineOperations<T>(seed: T, initialAmount: Int) : InlinePropertyAncestor<T>(seed) {
    @ClrField protected var amount = initialAmount

    protected inline fun readSelected(other: PublishedInlineOperations<Int>, transform: (InlinePayload<Int>) -> Int): Int =
        transform(other.selected)

    protected inline fun updateSelected(other: PublishedInlineOperations<Int>, compute: () -> Int) =
        assignInlineLocation(byref(other.amount), compute())

    protected fun defaultAmount(): Int = amount
    protected fun choose(value: Int = defaultAmount()): Int = value

    protected inline fun readDefault(other: PublishedInlineOperations<Int>, transform: (Int) -> Int): Int =
        transform(other.choose())

    fun observed(): Int = amount
}
