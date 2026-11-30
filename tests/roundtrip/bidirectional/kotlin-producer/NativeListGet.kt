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
