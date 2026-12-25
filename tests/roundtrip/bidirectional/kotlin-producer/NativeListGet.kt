import roundtrip.inheritedabstractcollections.*

open class NativeGetList : AbstractList<String>() {
    private var calls = 0
    override val size: Int get() = 1
    override fun get(index: Int): String {
        calls++
        if (index != 0) throw IllegalArgumentException("source index")
        return "source"
    }
    fun getCalls(): Int = calls
}

open class NativeGetMutableList : AbstractMutableList<String>() {
    private var calls = 0
    override val size: Int get() = 1
    override fun get(index: Int): String { calls++; return "mutable source" }
    fun getCalls(): Int = calls
    override fun set(index: Int, element: String): String = error("not used")
    override fun add(index: Int, element: String) { error("not used") }
    override fun removeAt(index: Int): String = error("not used")
}

fun listGetStar(value: Any, index: Int): Any? = (value as List<*>)[index]
fun mutableListGetStar(value: Any, index: Int): Any? = (value as MutableList<*>)[index]
@Suppress("UNCHECKED_CAST")
fun listGetString(value: Any): String = (value as List<String>)[0]
@Suppress("UNCHECKED_CAST")
fun listGetObject(value: Any): Any? = (value as List<Any?>)[0]
fun listGetSize(value: Any): Int = (value as List<*>).size
fun mutableListSetStar(value: Any, index: Int): Any? = (value as MutableList<Any?>).set(index, null)
fun mutableListRemoveStar(value: Any, index: Int): Any? = (value as MutableList<*>).removeAt(index)

@Suppress("UNCHECKED_CAST")
fun checkListReads(value: Any, expected: Array<Any?>) {
    val list = value as List<Any?>
    val collection = value as Collection<*>
    check(list.size == expected.size && collection.size == expected.size && (value as MutableList<*>).size == expected.size)
    check(list.isEmpty() == expected.isEmpty() && collection.isEmpty() == expected.isEmpty())
    for (index in expected.indices) check(list[index] == expected[index] && (value as MutableList<*>)[index] == expected[index])
    var next = 0
    for (element in list) check(element == expected[next++])
    check(next == expected.size)
}

fun nativeListGetStar(value: Any, index: Int): Any? =
    (value as System.Collections.Generic.List<*>)[index]

@Suppress("UNCHECKED_CAST")
fun checkKotlinArrayListClassDispatch(raw: Any): Int {
    var order = ""
    fun receiver(): ArrayList<Int> { order += "r"; return raw as ArrayList<Int> }
    fun index(value: Int): Int { order += "i"; return value }
    fun element(): Int { order += "e"; return 42 }
    receiver().add(index(0), element())
    check(order == "rie")
    order = ""
    try {
        receiver().add(index(10), element())
        error("expected Kotlin bounds check")
    } catch (e: Throwable) { check(e is IndexOutOfBoundsException && order == "rie") }
    order = ""
    val first = receiver()[index(0)]
    check(order == "ri")
    return first
}

private open class ListGetMiddle : ErasedEntries()
private class ListGetLeaf : ListGetMiddle() {
    override fun get(index: Int): CursorEntry<Any?>? = super.get(index)
}

// Both JIT and AOT must take a positive source path: a checked native
// Entry<object> return cannot carry TextEntry's Entry<string> value.
fun checkErasedListGetFaces() {
    val readonly = ListGetLeaf()
    val list: List<*> = readonly
    check(list[0] === TextEntry && list[1] == null && readonly.reads == 2)
    val closed: List<CursorEntry<Any?>?> = readonly
    check(closed[0] === TextEntry && closed[1] == null && readonly.reads == 4)
    val units: List<Unit> = listOf(Unit)
    val value: Any = units[0]
    check(value === Unit)
    val writable = ErasedMutableEntries()
    val mutable: MutableList<*> = writable
    check(mutable[0] === TextEntry && mutable[1] == null && writable.reads == 2)
}
