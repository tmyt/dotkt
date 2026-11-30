fun opaqueEquals(left: Any?, right: Any?): Boolean = left == right
fun opaqueHash(value: Any?): Int = value.hashCode()
fun projectedSize(value: Any): Int = (value as List<*>).size
fun projectedFirst(value: Any): Any? = (value as List<*>)[0]
fun projectedMutableSize(value: Any): Int = (value as MutableList<*>).size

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

open class SourceArrayList(private val original: Array<Int>, private val failure: Throwable?, private val mode: Int) :
    List<Array<Int>> by listOf(original) {
    constructor(original: Array<Int>) : this(original, null, 0)
    private var sizes = 0
    private var iterators = 0
    private var nexts = 0
    private var closed = 0
    override val size: Int get() { sizes++; if (mode == 1) throw failure!!; return 1 }
    override fun equals(other: Any?): Boolean = listOf(original) == other
    override fun hashCode(): Int = listOf(original).hashCode()
    fun observations(): IntArray = intArrayOf(sizes, iterators, nexts, closed)
    override fun iterator(): Iterator<Array<Int>> {
        iterators++
        if (mode == 2) throw failure!!
        return object : Iterator<Array<Int>>, AutoCloseable {
            private var seen = false
            override fun hasNext(): Boolean = !seen
            override fun next(): Array<Int> {
                nexts++
                if (mode == 3) throw failure!!
                if (seen) throw NoSuchElementException()
                seen = true
                return original
            }
            override fun close() { closed++ }
        }
    }
}
