package roundtrip.factorypacking

import ProjectedConstructionInterop.ObliviousBox

fun <T> copyForwardedArrayList(values: Array<T>): ArrayList<T> = arrayListOf(*values)

fun copyWithConstructorDefault(values: Collection<Any>, result: ArrayList<Any> = ArrayList(values)): ArrayList<Any> = result

fun <T> setSelected(first: Boolean, left: Array<T>, right: Array<T>, value: T) {
    (if (first) left else right)[0] = value
}

@Suppress("UNCHECKED_CAST")
inline fun <reified T> Collection<T>.packByIteration(): Array<T> {
    val values = arrayOfNulls<T>(size)
    var index = 0
    for (element in this) values[index++] = element
    return values as Array<T>
}

interface Reader<T> { fun label(): String }
object NumberReader : Reader<Int> { override fun label() = "number" }
object TextReader : Reader<String> { override fun label() = "text" }

@Suppress("UNCHECKED_CAST")
fun reader(number: Boolean): Reader<Any?> = (if (number) NumberReader else TextReader) as Reader<Any?>

fun labels(vararg values: Reader<Any?>): String = values.joinToString(",") { it.label() }

fun <T> packElement(value: T): ArrayList<T> = ArrayList<T>().apply { add(value) }
fun <T> literalElement(value: T): ArrayList<T> = arrayListOf(value)
fun <U> forwardArray(value: Array<U>): ArrayList<Array<U>> = packElement(value)

class ComposedArrayRows<E>(var direct: ArrayList<Array<E>>, val forwarded: ArrayList<Array<E>>)
class ComposedArrayPlanes<E>(val values: ArrayList<Array<Array<E>>>)

fun <T> packComposedRow(value: Array<T>): ArrayList<Array<T>> = arrayListOf(value)
fun <T> packComposedPlanes(values: ArrayList<Array<Array<T>>>): ComposedArrayPlanes<T> = ComposedArrayPlanes(values)

interface ListPacker { fun <T> pack(value: T): Any }
object VirtualListPacker : ListPacker {
    override fun <T> pack(value: T): Any = ArrayList<T>().apply { add(value) }
}

private fun <T> packedGenericValue(value: T): T =
    ObliviousBox<MutableList<out T>>(mutableListOf(value)).Value[0]

private class FactoryArrayHolder<E>(val values: ArrayList<E>)
private class NullableElementHolder<E>(val values: ArrayList<E?>)

private fun <T> holdNullableElements(values: ArrayList<Array<T>?>): NullableElementHolder<Array<T>> =
    NullableElementHolder(values)

private fun <T> holdGenericArray(value: Array<T>): FactoryArrayHolder<Array<T>> =
    FactoryArrayHolder(arrayListOf(value))

private fun <T> holdNullableGenericArray(value: Array<T>?): FactoryArrayHolder<Array<T>?> =
    FactoryArrayHolder(arrayListOf(value))

private fun <T> holdProjectedGenericArray(value: Array<out T>): FactoryArrayHolder<Array<out T>> =
    FactoryArrayHolder(arrayListOf(value))

private fun holdStarArray(value: Array<*>): FactoryArrayHolder<Array<*>> =
    FactoryArrayHolder(arrayListOf(value))

fun verifyCollectionFactoryPacking() {
    // An ordinary class application must keep the list's selected array element witness.
    val ints = arrayOf(1, 2)
    val held = holdGenericArray(ints)
    check(held.values.size == 1 && held.values[0] === ints)
    ints[0] = 3
    check(held.values[0][0] == 3)
    val nullableElements = arrayOf<Int?>(null, 7)
    val heldNullableElements = holdGenericArray(nullableElements)
    check(heldNullableElements.values[0] === nullableElements)
    check(heldNullableElements.values[0][0] == null && heldNullableElements.values[0][1] == 7)
    check(holdNullableGenericArray(ints).values[0] === ints)
    check(holdNullableGenericArray<Int>(null).values[0] == null)
    val nullableSlots = arrayListOf<Array<Int>?>(ints, null)
    val heldSlots = holdNullableElements(nullableSlots)
    check(heldSlots.values === nullableSlots && heldSlots.values[0] === ints && heldSlots.values[1] == null)
    check(holdProjectedGenericArray(ints).values[0] === ints)
    check(holdStarArray(ints).values[0] === ints)

    val direct = ObliviousBox<MutableList<out String>>(mutableListOf("direct", "second"))
    check(direct.Value.size == 2)
    check(direct.Value[0] == "direct")
    check(direct.Value[1] == "second")
    val source = arrayOf("forwarded", "tail")
    val forwarded = ObliviousBox<MutableList<out String>>(mutableListOf(*source))
    check(forwarded.Value.size == 2)
    check(forwarded.Value[0] == "forwarded")
    val mixed = ObliviousBox<MutableList<out String>>(mutableListOf("prefix", *source))
    check(mixed.Value.size == 3)
    check(mixed.Value[2] == "tail")
    check(ObliviousBox<MutableList<out String>>(mutableListOf()).Value.isEmpty())

    // The selected single-element overload must not unpack its array argument.
    val single = listOf(source)
    check(single.size == 1)
    check(single[0] === source)
    val literal = listOf(arrayOf("one", "two"))
    check(literal.size == 1)
    check(literal[0][1] == "two")
    val packedArrays = mutableListOf(source, source)
    check(packedArrays.size == 2)
    check(packedArrays[0] === source)
    check(packedArrays[1] === source)

    val set = setOf(*source)
    check(set.size == 2)
    check(set.contains("tail"))
    val singleSet = setOf(source)
    check(singleSet.size == 1)
    check(singleSet.first() === source)
    val empty = emptyArray<String>()
    check(listOf(*empty).isEmpty())
    check(setOf(*empty).isEmpty())
    check(mutableListOf(*empty).isEmpty())
    check(arrayListOf(*source)[1] == "tail")
    check(hashSetOf(*source).contains("forwarded"))
    val pair = "key" to "value"
    check(mapOf(pair)["key"] == "value")
    check(mapOf("a" to "first", "b" to "second")["b"] == "second")
    val pairs = arrayOf("a" to "first", "b" to "second")
    check(mapOf(*pairs)["b"] == "second")
    check(hashMapOf(*pairs)["a"] == "first")
    check(mutableMapOf(*pairs)["b"] == "second")
    check(mapOf(*emptyArray<Pair<String, String>>()).isEmpty())

    val nullable = ObliviousBox<MutableList<out Int?>>(mutableListOf(7, null))
    check(nullable.Value.size == 2)
    check(nullable.Value[0] == 7)
    check(nullable.Value[1] == null)
    check(packedGenericValue("generic") == "generic")
    check(packedGenericValue(9) == 9)
    check(packedGenericValue<Int?>(null) == null)

    var order = ""
    fun mark(value: String): String {
        order += value
        return value
    }
    val ordered = ObliviousBox<MutableList<out String>>(
        mutableListOf(mark("a"), *arrayOf(mark("b")), mark("c")))
    check(order == "abc")
    check(ordered.Value.size == 3)
    check(ordered.Value[0] == "a")
    check(ordered.Value[2] == "c")
}
