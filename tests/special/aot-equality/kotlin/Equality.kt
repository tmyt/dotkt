import kotlin.reflect.full.companionObjectInstance

enum class Tone(val hue: Int) { WARM(30), COLD(210) }
class Song { companion object { override fun toString() = "song" } }

private fun enumName(value: Enum<*>) = value.name
private fun <T : Enum<T>> enumIndex(value: T) = value.ordinal

fun checkRuntimeMetadata() {
    check(enumName(Tone.COLD) == "COLD")
    check(enumIndex(Tone.COLD) == 1)
    check(Song::class.companionObjectInstance.toString() == "song")
}

fun opaqueEquals(left: Any?, right: Any?): Boolean = left == right
fun opaqueHash(value: Any?): Int = value.hashCode()
fun emptyKotlinHashMapEquals(): Boolean = HashMap<Int, Int>() == HashMap<Int, Int>()
fun projectedSize(value: Any): Int = (value as List<*>).size
fun projectedFirst(value: Any): Any? = (value as List<*>)[0]
fun projectedMutableSize(value: Any): Int = (value as MutableList<*>).size

fun opaqueDescription(value: Any?): String = value.toString()

private class DescriptionCycle(val values: MutableList<Any?>) : AbstractList<Any?>() {
    override val size: Int get() = values.size
    override fun get(index: Int): Any? = values[index]
}

fun cyclicDefaultDescriptions(): String {
    val left = DescriptionCycle(mutableListOf())
    val right = DescriptionCycle(mutableListOf())
    left.values.add(right)
    right.values.add(left)
    val outer = linkedMapOf<String, Any?>()
    val inner = linkedMapOf<String, Any?>()
    outer["right"] = inner
    inner["left"] = outer
    check(opaqueDescription(linkedSetOf(1, 2, 3)) == "[1, 2, 3]")
    val view = mutableListOf<Any?>(null).subList(0, 1)
    view[0] = view
    check(opaqueDescription(view) == "[(this Collection)]")
    return "$left|$outer"
}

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

abstract class AbstractSizeList : List<Int> by listOf(7, 9) {
    abstract override val size: Int
}

open class IteratorProvider {
    protected val items: List<Int> = listOf(7, 9)
    open operator fun iterator(): Iterator<Int> = items.iterator()
}

open class InheritedSourceList : IteratorProvider(), List<Int> {
    override val size: Int get() = items.size
    override fun get(index: Int): Int = items[index]
    override fun isEmpty(): Boolean = items.isEmpty()
    override fun contains(element: Int): Boolean = items.contains(element)
    override fun containsAll(elements: Collection<Int>): Boolean = items.containsAll(elements)
    override fun indexOf(element: Int): Int = items.indexOf(element)
    override fun lastIndexOf(element: Int): Int = items.lastIndexOf(element)
    override fun listIterator(): ListIterator<Int> = items.listIterator()
    override fun listIterator(index: Int): ListIterator<Int> = items.listIterator(index)
    override fun subList(fromIndex: Int, toIndex: Int): List<Int> = items.subList(fromIndex, toIndex)
}

open class NativeCollectionOnly : System.Collections.Generic.List<Int>(), MutableCollection<Int> by mutableListOf(7, 9) {
    init { Add(7); Add(9) }
    override fun iterator(): MutableIterator<Int> = mutableListOf(7, 9).iterator()
}
