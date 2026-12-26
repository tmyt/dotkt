@file:OptIn(ExperimentalUnsignedTypes::class)

package roundtriptests.unsignedarraymembers

import NUnit.Framework.TestAttribute
import roundtrip.unsignedarraymembers.*

class UnsignedArrayMemberTests {
    @TestAttribute
    fun importedBodiesAndSavedMemberReferencesKeepUnsignedFrames() {
        check(queryBytes(ubyteArrayOf(UByte.MAX_VALUE), listOf(UByte.MAX_VALUE)))
        check(queryShorts(ushortArrayOf(UShort.MAX_VALUE), listOf(UShort.MAX_VALUE)))
        check(queryInts(uintArrayOf(UInt.MAX_VALUE), listOf(UInt.MAX_VALUE)))
        check(queryLongs(ulongArrayOf(ULong.MAX_VALUE), listOf(ULong.MAX_VALUE)))
        check(!queryInts(uintArrayOf(UInt.MAX_VALUE), listOf<Any?>(UInt.MAX_VALUE, null) as Collection<UInt>))
        check(inlineLongQuery(ulongArrayOf(ULong.MAX_VALUE), listOf(ULong.MAX_VALUE)))
        val values = uintArrayOf(UInt.MAX_VALUE)
        val slot = unsignedSlot(values)
        val opaque = slot.opaque()
        check(opaque is UIntArray && opaque is Collection<*> && opaque is Iterable<*>)
        check((opaque as Collection<*>).single() == UInt.MAX_VALUE)
        val signed = slot.value.asIntArray()
        val query = savedIntQuery(values)
        check(query(listOf(UInt.MAX_VALUE)))
        values[0] = 7u
        check(signed[0] == 7 && (opaque as UIntArray)[0] == 7u)
        check(ArraySlot(arrayOf(7u)).opaque() !is UIntArray)
        val rows = arrayOf(values)
        val projected: Array<*> = rows
        check(projected[0] is UIntArray && projected[0] is Collection<*>)
        check(projectedRow(rows)[0] == 7u && boundedRow(rows) is UIntArray)
        check(readAfter(rows) {} is UIntArray)
        val genericRows: Array<*> = arrayOf(arrayOf(7u))
        check(genericRows[0] !is UIntArray && genericRows[0] !is Collection<*>)
        val replacement = intArrayOf(-1)
        val previous = exchangeFirst(rows) { row ->
            check(row.single() == 7u)
            replacement.asUIntArray()
        }
        previous[0] = 8u
        check(signed[0] == 8 && rows.single().single() == UInt.MAX_VALUE)
        rows[0][0] = 4u
        check(replacement[0] == 4)
        val views = listOf(previous, rows[0])
        check(views[1][0] == 4u && views.iterator().next()[0] == 8u)
        previous[0] = 7u
        check(query(listOf(7u)) && !query(listOf(UInt.MAX_VALUE)))
        check(savedIntQuery(uintArrayOf())(emptyList()))
    }
}
