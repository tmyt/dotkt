@file:OptIn(ExperimentalUnsignedTypes::class)

import NUnit.Framework.TestAttribute

private inline fun <reified T> unsignedArrayTest(): (Any?) -> Boolean = { it is T }
private inline fun <reified T> unsignedArraySafe(): (Any?) -> T? = { it as? T }
private inline fun <reified T> unsignedArrayChecked(): (Any?) -> T = { it as T }
private inline fun <reified T : Any> unsignedArrayClass() = T::class

private inline fun <reified T : Any> checkUnsignedArrayView(boxed: Any, signed: Any, generic: Any, element: Any) {
    check(boxed is Collection<*> && boxed is Iterable<*> && boxed !is MutableCollection<*>)
    check((boxed as? Collection<*>)?.single() == element)
    check((boxed as Iterable<*>).single() == element)
    check(unsignedArrayTest<Collection<*>>()(boxed))
    check(unsignedArraySafe<Iterable<*>>()(boxed)?.single() == element)
    check(unsignedArrayTest<T>()(boxed))
    check(unsignedArraySafe<T>()(boxed) != null)
    check(unsignedArrayChecked<T>()(boxed)::class == unsignedArrayClass<T>())
    check(boxed::class == unsignedArrayClass<T>())

    val test = unsignedArrayTest<T?>()
    val safe = unsignedArraySafe<T?>()
    val cast = unsignedArrayChecked<T?>()
    check(test(boxed) && test(null) && !unsignedArrayTest<T>()(null) && safe(null) == null && cast(null) == null)
    for (raw in arrayOf(signed, generic)) {
        check(raw !is Collection<*> && raw !is Iterable<*> && (raw as? Collection<*>) == null)
        check(!unsignedArrayTest<Collection<*>>()(raw))
        check(!test(raw) && safe(raw) == null)
        var rejected = false
        try { cast(raw) } catch (_: ClassCastException) { rejected = true }
        check(rejected)
    }
}

private fun directUnsignedTest(value: Any?) = value is UIntArray
private fun nullableUnsignedTest(value: Any?) = value is UIntArray?
private fun directUnsignedSafe(value: Any?) = value as? UIntArray
private fun directUnsignedChecked(value: Any?) = value as UIntArray
private fun nullableUnsignedChecked(value: Any?) = value as UIntArray?

class UnsignedArrayClassifierTests {
    @TestAttribute fun allWidthsKeepTheirOpaqueNominalIdentity() {
        val bytes = byteArrayOf(-1)
        val shorts = ushortArrayOf(UShort.MAX_VALUE)
        val ints = intArrayOf(-1)
        val longs = ulongArrayOf(ULong.MAX_VALUE)
        checkUnsignedArrayView<UByteArray>(bytes.asUByteArray(), bytes, arrayOf(UByte.MAX_VALUE), UByte.MAX_VALUE)
        checkUnsignedArrayView<UShortArray>(shorts, shorts.asShortArray(), arrayOf(UShort.MAX_VALUE), UShort.MAX_VALUE)
        checkUnsignedArrayView<UIntArray>(ints.asUIntArray(), ints, arrayOf(UInt.MAX_VALUE), UInt.MAX_VALUE)
        checkUnsignedArrayView<ULongArray>(longs, longs.asLongArray(), arrayOf(ULong.MAX_VALUE), ULong.MAX_VALUE)
    }

    @TestAttribute fun directAndReifiedCastsRecoverTheLiveBackingView() {
        val signed = intArrayOf(-1)
        val boxed: Any? = signed.asUIntArray()
        check(directUnsignedTest(boxed) && nullableUnsignedTest(boxed))
        check(!directUnsignedTest(null) && nullableUnsignedTest(null))
        check(directUnsignedSafe(null) == null && nullableUnsignedChecked(null) == null)
        check(directUnsignedSafe(boxed)?.get(0) == UInt.MAX_VALUE)
        check(nullableUnsignedChecked(boxed)?.get(0) == UInt.MAX_VALUE)
        val recovered = directUnsignedChecked(boxed)
        val reified = unsignedArraySafe<UIntArray>()(boxed)!!
        check(recovered::class == UIntArray::class)
        recovered[0] = 17u
        check(reified[0] == 17u && signed[0] == 17)
        for (raw in arrayOf<Any>(signed, arrayOf(UInt.MAX_VALUE), ulongArrayOf(17uL))) {
            check(!directUnsignedTest(raw) && !nullableUnsignedTest(raw) && directUnsignedSafe(raw) == null)
            var rejected = false
            try { directUnsignedChecked(raw) } catch (_: ClassCastException) { rejected = true }
            check(rejected)
        }
        var rejectedNull = false
        try { directUnsignedChecked(null) } catch (_: NullPointerException) { rejectedNull = true }
        check(rejectedNull)
    }
}
