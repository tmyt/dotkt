@file:OptIn(ExperimentalUnsignedTypes::class)

import NUnit.Framework.TestAttribute
import kotlin.clr.ClrField
import kotlin.clr.ClrRef
import kotlin.clr.byref
import kotlin.collections.contains as arrayContains
import kotlin.collections.isEmpty as arrayIsEmpty

class UnsignedArrayMemberTests {
    @TestAttribute
    fun queriesKeepUnsignedDomainsAcrossAllFourWidths() {
        val bytes = ubyteArrayOf(0u, 128u, UByte.MAX_VALUE)
        val shorts = ushortArrayOf(0u, 32768u, UShort.MAX_VALUE)
        val ints = uintArrayOf(0u, 2147483648u, UInt.MAX_VALUE)
        val longs = ulongArrayOf(0uL, 9223372036854775808uL, ULong.MAX_VALUE)
        check(UByte.MAX_VALUE in bytes && UShort.MAX_VALUE in shorts)
        check(UInt.MAX_VALUE in ints && ULong.MAX_VALUE in longs)
        check(bytes.arrayContains(UByte.MAX_VALUE) && !bytes.arrayContains(7u))
        check(shorts.arrayContains(UShort.MAX_VALUE) && !shorts.arrayContains(7u))
        check(ints.arrayContains(UInt.MAX_VALUE) && !ints.arrayContains(7u))
        check(longs.arrayContains(ULong.MAX_VALUE) && !longs.arrayContains(7uL))
        check(bytes.containsAll(listOf<UByte>(0u, 128u, UByte.MAX_VALUE, UByte.MAX_VALUE)))
        check(shorts.containsAll(listOf<UShort>(0u, 32768u, UShort.MAX_VALUE)))
        check(ints.containsAll(listOf(0u, 2147483648u, UInt.MAX_VALUE)))
        check(longs.containsAll(listOf(0uL, 9223372036854775808uL, ULong.MAX_VALUE)))
        check(!bytes.containsAll(listOf<UByte>(7u)) && !shorts.containsAll(listOf<UShort>(7u)))
        check(!ints.containsAll(listOf(7u)) && !longs.containsAll(listOf(7uL)))
        check(bytes.containsAll(emptyList()) && shorts.containsAll(emptyList()))
        check(ints.containsAll(emptyList()) && longs.containsAll(emptyList()))
        check(!bytes.isEmpty() && !shorts.isEmpty() && !ints.isEmpty() && !longs.isEmpty())
        check(ubyteArrayOf().isEmpty() && ushortArrayOf().isEmpty())
        check(uintArrayOf().isEmpty() && ulongArrayOf().isEmpty())
        check(!bytes.arrayIsEmpty() && !shorts.arrayIsEmpty() && !ints.arrayIsEmpty() && !longs.arrayIsEmpty())
        check(ubyteArrayOf().arrayIsEmpty() && ushortArrayOf().arrayIsEmpty())
        check(uintArrayOf().arrayIsEmpty() && ulongArrayOf().arrayIsEmpty())
        check(bytes.isNotEmpty() && ints.isNotEmpty())
    }

    @TestAttribute
    fun guardedBulkQueriesAndMemberReferencesKeepLiveStorage() {
        check(!ubyteArrayOf(UByte.MAX_VALUE).containsAll(listOf<Any?>(UByte.MAX_VALUE, null) as Collection<UByte>))
        check(!ushortArrayOf(UShort.MAX_VALUE).containsAll(listOf<Any?>(UShort.MAX_VALUE, "other") as Collection<UShort>))
        check(!uintArrayOf(UInt.MAX_VALUE).containsAll(listOf<Any?>(UInt.MAX_VALUE, -1) as Collection<UInt>))
        check(!ulongArrayOf(ULong.MAX_VALUE).containsAll(listOf<Any?>(ULong.MAX_VALUE, -1L) as Collection<ULong>))
        check(!ubyteArrayOf(UByte.MAX_VALUE).containsAll(listOf<Any?>((-1).toByte()) as Collection<UByte>))
        check(!ushortArrayOf(UShort.MAX_VALUE).containsAll(listOf<Any?>((-1).toShort()) as Collection<UShort>))
        val signed = intArrayOf(-1, 1)
        val values = signed.asUIntArray()
        val query = values::containsAll
        check(query(listOf(UInt.MAX_VALUE)) && !values.isEmpty())
        signed[0] = 7
        check(query(listOf(7u)) && !query(listOf(UInt.MAX_VALUE)))
        values[1] = 0u
        check(signed[1] == 0)
        val empty = uintArrayOf()
        val emptyQuery = empty::containsAll
        check(emptyQuery(emptyList()) && !emptyQuery(listOf(0u)))
    }

    @TestAttribute
    fun genericCallbacksKeepTheUnsignedViewAndLiveBacking() {
        val signed = intArrayOf(-1)
        val unsigned = signed.asUIntArray()
        val opaque = erasedCallbackResult { unsigned }
        check(opaque is Collection<*> && opaque is UIntArray)
        consumeCallback(unsigned) { it[0] = 42u }
        check(opaque[0] == 42u && signed[0] == 42)
        check(erasedCallbackResult<UIntArray?> { null } == null)
        check(erasedCallbackResult { signed } !is UIntArray)
    }

    @TestAttribute
    fun nativeArrayBoundKeepsNativeUseAndTheKotlinView() {
        val signed = intArrayOf(-1)
        val holder = UnsignedNativeArrayHolder(signed.asUIntArray())
        val opaque = holder.opaque()
        check(opaque is Collection<*> && opaque is UIntArray)
        check(holder.length() == 1 && holder.cloneLength() == 1)
        opaque[0] = 42u
        check(holder.value[0] == 42u && signed[0] == 42)
        check(UnsignedNativeArrayHolder(signed).opaque() !is UIntArray)
    }

    @TestAttribute
    fun genericNativeArrayAddressReadsTheSelectedKotlinView() {
        val signed = intArrayOf(-1)
        var slot = uintArrayOf(5u)
        val previous = readGenericArrayLocation(byref(slot))
        replaceArrayLocation(byref(slot), signed.asUIntArray())
        val typed = readArrayLocation(byref(slot))
        val opaque = eraseArrayLocation(byref(slot))
        check(previous[0] == 5u && opaque is Collection<*> && opaque is UIntArray)
        typed[0] = 42u
        check(opaque[0] == 42u && slot[0] == 42u && signed[0] == 42)

        val field = UnsignedArrayLocation(uintArrayOf(10u))
        val rows = arrayOf(uintArrayOf(20u))
        val fromField = readGenericArrayLocation(byref(field.value))
        val fromElement = readGenericArrayLocation(byref(rows[0]))
        replaceGenericArrayLocation(byref(field.value), slot)
        replaceFirstArrayLocation(rows, slot)
        val fieldView = eraseGenericArrayLocation(byref(field.value))
        val elementView = eraseGenericArrayLocation(byref(rows[0]))
        check(fromField[0] == 10u && fromElement[0] == 20u)
        check(fieldView is UIntArray && elementView is UIntArray)
        fieldView[0] = 43u
        check(elementView[0] == 43u && field.value[0] == 43u && rows[0][0] == 43u && signed[0] == 43)
    }
}

private fun <T> erasedCallbackResult(callback: () -> T): Any? = callback()
private fun <T> consumeCallback(value: T, callback: (T) -> Unit) = callback(value)
private fun <T : System.Array> replaceArrayLocation(slot: ClrRef<T>, replacement: T) { slot.value = replacement }
private fun <T : System.Array> readArrayLocation(slot: ClrRef<T>): T = slot.value
private fun <T : System.Array> eraseArrayLocation(slot: ClrRef<T>): Any = slot.value
private fun <T> replaceGenericArrayLocation(slot: ClrRef<T>, replacement: T) { slot.value = replacement }
private fun <T> readGenericArrayLocation(slot: ClrRef<T>): T = slot.value
private fun <T> eraseGenericArrayLocation(slot: ClrRef<T>): Any? = slot.value
private inline fun <reified T> replaceFirstArrayLocation(rows: Array<T>, replacement: T) {
    replaceGenericArrayLocation(byref(rows[0]), replacement)
}

private class UnsignedArrayLocation(seed: UIntArray) { @ClrField var value = seed }

private class UnsignedNativeArrayHolder<T : System.Array>(val value: T) {
    fun opaque(): Any = value
    fun length(): Int = value.Length
    fun cloneLength(): Int {
        val cloneable: System.ICloneable = value
        return (cloneable.Clone() as System.Array).Length
    }
}
