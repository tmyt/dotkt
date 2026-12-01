import roundtrip.inheritedabstractcollections.*

class ReferencedEntryKeys : AbstractMutableList<CursorEntry<Any?>>(), EntryKeys {
    private val entries = KeyEntries()
    override val size get() = entries.size
    override fun get(index: Int) = entries[index]
    override fun add(index: Int, element: CursorEntry<Any?>) = entries.add(index, element)
    override fun set(index: Int, element: CursorEntry<Any?>) = entries.set(index, element)
    override fun removeAt(index: Int) = entries.removeAt(index)
}

fun declaredEntry(keys: ReferencedEntryKeys): Any {
    val declared: IndexedEntries<CursorEntry<Any?>> = keys
    return declared[0]
}
