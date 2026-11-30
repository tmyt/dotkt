fun opaqueEquals(left: Any?, right: Any?): Boolean = left == right
fun opaqueHash(value: Any?): Int = value.hashCode()
fun projectedSize(value: Any): Int = (value as List<*>).size
fun projectedFirst(value: Any): Any? = (value as List<*>)[0]
fun projectedMutableSize(value: Any): Int = (value as MutableList<*>).size

private fun <E> publishElement(value: E): List<E> = buildList { add(value) }
fun publishedArrayList(value: Array<Int>): Any = publishElement(value)

open class SkeletalNumbers : AbstractList<Int>() {
    private var closed = 0
    fun closeCount(): Int = closed
    override val size get() = 2
    override fun get(index: Int) = if (index == 0) 7 else 9
    override fun iterator(): Iterator<Int> = object : Iterator<Int>, AutoCloseable {
        private var index = 0
        override fun hasNext() = index < size
        override fun next() = if (index++ == 0) 7 else 9
        override fun close() { closed++ }
    }
}
