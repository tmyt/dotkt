package roundtrip.inheritedabstractcollections

interface CollectionTag {
    fun tag(): String
}

open class LibrarySet : AbstractSet<String>(), CollectionTag {
    var emptyCalls = 0
    override val size: Int get() = 1
    override fun iterator(): Iterator<String> = arrayOf("x").iterator()
    override fun isEmpty(): Boolean { emptyCalls++; return size == 0 }
    override fun tag(): String = "set"
}

open class LibraryList<T>(private val elements: List<T>) : AbstractList<T>() {
    override val size: Int get() = elements.size
    override fun get(index: Int): T = elements[index]
}

class KeyedLibraryList<K, T>(elements: List<T>) : LibraryList<T>(elements)

interface IndexedRows<K, T> : MutableList<T> {
    override fun get(index: Int): T
    override fun set(index: Int, element: T): T
}
interface NamedRows : IndexedRows<Int, String>
class LibraryRows : AbstractMutableList<String>(), NamedRows {
    private val backing = mutableListOf("start")
    override val size get() = backing.size
    override fun get(index: Int): String = backing[index]
    override fun add(index: Int, element: String) { backing.add(index, element) }
    override fun set(index: Int, element: String): String = backing.set(index, element)
    override fun removeAt(index: Int): String = backing.removeAt(index)
}

interface CursorEntry<T>
object TextEntry : CursorEntry<String>
class CompatibleEntry : CursorEntry<Any?>

interface IndexedEntries<T> : MutableList<T> { override fun get(index: Int): T }
interface EntryKeys : IndexedEntries<CursorEntry<Any?>>
class KeyEntries : AbstractMutableList<CursorEntry<Any?>>(), EntryKeys {
    private var entry: CursorEntry<Any?>? = null
    override val size get() = if (entry == null) 0 else 1
    override fun get(index: Int): CursorEntry<Any?> {
        check(index == 0)
        return checkNotNull(entry)
    }
    override fun add(index: Int, element: CursorEntry<Any?>) {
        check(index == 0 && entry == null)
        entry = element
    }
    override fun set(index: Int, element: CursorEntry<Any?>): CursorEntry<Any?> {
        val old = get(index)
        entry = element
        return old
    }
    override fun removeAt(index: Int): CursorEntry<Any?> {
        val old = get(index)
        entry = null
        return old
    }
}

open class ErasedEntries : AbstractList<CursorEntry<Any?>?>() {
    var reads = 0
    override val size get() = 2
    @Suppress("UNCHECKED_CAST")
    override fun get(index: Int): CursorEntry<Any?>? {
        reads++
        return if (index == 0) TextEntry as CursorEntry<Any?> else null
    }
}

open class ErasedMutableEntries : AbstractMutableList<CursorEntry<Any?>?>() {
    var reads = 0
    override val size get() = 2
    @Suppress("UNCHECKED_CAST")
    override fun get(index: Int): CursorEntry<Any?>? {
        reads++
        return if (index == 0) TextEntry as CursorEntry<Any?> else null
    }
    override fun set(index: Int, element: CursorEntry<Any?>?): CursorEntry<Any?>? = throw UnsupportedOperationException()
    override fun add(index: Int, element: CursorEntry<Any?>?) { throw UnsupportedOperationException() }
    override fun removeAt(index: Int): CursorEntry<Any?>? = throw UnsupportedOperationException()
}

open class LibraryLazy<T>(override val value: T) : Lazy<T> {
    override fun isInitialized(): Boolean = true
}

abstract class MutableCursorBase<T> : AbstractMutableList<T>() {
    fun indexed(index: Int): T = get(index)
}
open class MutableEntries : MutableCursorBase<CursorEntry<Any?>>() {
    override val size get() = 1
    @Suppress("UNCHECKED_CAST")
    override fun get(index: Int): CursorEntry<Any?> = TextEntry as CursorEntry<Any?>
    override fun add(index: Int, element: CursorEntry<Any?>): Unit = error("unused")
    override fun set(index: Int, element: CursorEntry<Any?>): CursorEntry<Any?> = error("unused")
    override fun removeAt(index: Int): CursorEntry<Any?> = error("unused")
}

open class OrdinaryBase<T>(val value: T)
open class LibraryBase : OrdinaryBase<String?>(null), CollectionTag {
    override fun tag(): String = "base"
}
