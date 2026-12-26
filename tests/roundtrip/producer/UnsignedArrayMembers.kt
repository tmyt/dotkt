@file:OptIn(ExperimentalUnsignedTypes::class)

package roundtrip.unsignedarraymembers

class ArraySlot<T>(val value: T) {
    fun opaque(): Any? = value
}

fun unsignedSlot(values: UIntArray) = ArraySlot(values)

fun <T> exchangeFirst(rows: Array<T>, replace: (T) -> T): T {
    val old = rows[0]
    rows[0] = replace(old)
    return old
}

fun queryBytes(values: UByteArray, queries: Collection<UByte>): Boolean = values.containsAll(queries)
fun queryShorts(values: UShortArray, queries: Collection<UShort>): Boolean = values.containsAll(queries)
fun queryInts(values: UIntArray, queries: Collection<UInt>): Boolean = values.containsAll(queries)
fun queryLongs(values: ULongArray, queries: Collection<ULong>): Boolean = values.containsAll(queries)
fun savedIntQuery(values: UIntArray): (Collection<UInt>) -> Boolean = values::containsAll
inline fun inlineLongQuery(values: ULongArray, queries: Collection<ULong>): Boolean = values.containsAll(queries)
