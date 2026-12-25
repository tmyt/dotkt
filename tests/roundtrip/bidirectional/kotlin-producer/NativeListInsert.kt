import roundtrip.inheritedabstractcollections.*

open class SourceInsertList : ErasedMutableEntries() {
    var inserted: Any? = null
        private set
    var sourceInserts: Int = 0
        private set

    override fun add(index: Int, element: CursorEntry<Any?>?) {
        check(index == 0)
        sourceInserts++
        inserted = element
    }
}

fun erasedInsertEntry(): Any = TextEntry

fun seedForwardedList(list: KeyEntries): Any = CompatibleEntry().also { list.add(0, it) }

@Suppress("UNCHECKED_CAST")
fun listInsert(value: Any, index: Int, element: Any) {
    (value as MutableList<CursorEntry<Any?>?>).add(index, element as CursorEntry<Any?>)
}
