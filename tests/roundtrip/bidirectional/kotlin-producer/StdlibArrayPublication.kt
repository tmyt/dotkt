@file:Suppress("UNCHECKED_CAST")

private class StdlibArrayBox<T>(val value: T)

open class KotlinArrayLookup {
    @kotlin.clr.ClrName("ContainsKey")
    open fun containsKey(key: System.Array): Boolean = (key as Array<StdlibArrayBox<Int>>)[0].value == 42
}

fun checkInheritedArrayLookup(receiver: Any) {
    val array = arrayOf(StdlibArrayBox("original"))
    val view = array as Array<StdlibArrayBox<Int>>
    view[0] = StdlibArrayBox(42)
    check((receiver as Map<Any, Any>).containsKey(array))
    view[0] = StdlibArrayBox(43)
}

open class KotlinStdlibArrayEquality {
    override fun equals(other: Any?): Boolean = (other as Array<StdlibArrayBox<Int>>)[0].value == 42
    override fun hashCode(): Int = 0
}

fun runStdlibArrayBoundary(receiver: Any, route: Int, incompatible: Boolean): System.Array {
    val original = StdlibArrayBox("original")
    val array = arrayOf(original)
    val view = array as Array<StdlibArrayBox<Int>>
    if (incompatible) view[0] = StdlibArrayBox(42)
    when (route) {
        0 -> check(receiver == array)
        1 -> {
            val dictionary = receiver as MutableMap<String, Any>
            dictionary["value"] = array
            check(dictionary["value"] === array)
        }
        2 -> (receiver as Set<Any>).contains(array)
        3 -> (receiver as Set<*>).contains(array)
        4 -> check((receiver as MutableSet<Any>).add(array))
        5 -> check(!(receiver as MutableSet<Any>).remove(array))
        6 -> check((receiver as Map<Any, Int>)[array] == 41)
        else -> check((receiver as MutableList<Any>).remove(array))
    }
    try {
        view[0] = StdlibArrayBox(43)
        error("Native observation did not seal the original array")
    } catch (_: ClassCastException) {
        check(array[0] === original)
    }
    return array as System.Array
}

fun keepStdlibKotlinOnlyArray(receiver: Any): Boolean {
    val array = arrayOf(StdlibArrayBox("original"))
    val view = array as Array<StdlibArrayBox<Int>>
    view[0] = StdlibArrayBox(42)
    val alias: Any = array
    check(receiver == array)
    check(alias == array && Any() != alias)
    val map = mutableMapOf<Any, Any>(alias to alias)
    val set = mutableSetOf(alias)
    val local = arrayOf(alias)
    check(map.containsKey(alias) && set.contains(alias) && local[0] === alias)
    val number: Any = 1
    val text: Any = "text"
    val delegate: Any = System.Func1<Int> { 0 }
    check(number != alias && text != alias && delegate != alias)
    val hash = newStdlibKotlinHashSet()
    val typed: MutableSet<Any> = hash
    val erased: Set<*> = hash
    check(!hash.contains(alias) && !typed.contains(alias) && !erased.contains(alias))
    check(typed.add(alias) && erased.contains(alias) && typed.remove(alias))
    val list: MutableList<Any> = arrayListOf(text)
    check(!list.contains(alias) && !list.remove(alias))
    val collection: MutableCollection<Any> = list
    check(collection.add(alias) && collection.remove(alias))
    val widened = (arrayListOf<Array<StdlibArrayBox<String>>>() as Any) as MutableList<Any>
    check(widened.add(alias) && widened.contains(alias) && widened.remove(alias))
    view[0] = StdlibArrayBox(43)
    return view[0].value == 43
}

fun newStdlibKotlinHashSet(): HashSet<Any> = hashSetOf("seed")

fun observeStdlibCyclicRows(receiver: Any, rows: Any): Boolean = receiver == rows

fun failedStdlibMapBatchLeavesKeyWritable(receiver: Any): Boolean {
    val key = arrayOf(StdlibArrayBox("key"))
    val value = arrayOf(StdlibArrayBox("value"))
    val keyView = key as Array<StdlibArrayBox<Int>>
    val valueView = value as Array<StdlibArrayBox<Int>>
    valueView[0] = StdlibArrayBox(42)
    // The selected native setter receives both operands together. A Kotlin
    // source map can retain them without publishing either first.
    val source = mutableMapOf<Any, Any>(key to value)
    try {
        (receiver as MutableMap<Any, Any>).putAll(source)
        return false
    } catch (_: ClassCastException) {
        keyView[0] = StdlibArrayBox(43)
        return keyView[0].value == 43 && valueView[0].value == 42
    }
}
