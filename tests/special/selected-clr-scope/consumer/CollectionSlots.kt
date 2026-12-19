package scope.consumer

private class ScopedCollection<T>(private val items: List<T>) : Collection<T> {
    override val size: Int get() = items.size
    override fun isEmpty(): Boolean = items.isEmpty()
    override fun contains(element: T): Boolean = items.contains(element)
    override fun containsAll(elements: Collection<T>): Boolean = items.containsAll(elements)
    override fun iterator(): Iterator<T> = items.iterator()
}

private class ScopedMutableList : AbstractMutableList<Int>() {
    private val items = mutableListOf(21)
    override val size: Int get() = items.size
    override fun get(index: Int): Int = items[index]
    override fun add(index: Int, element: Int) = items.add(index, element)
    override fun set(index: Int, element: Int): Int = items.set(index, element)
    override fun removeAt(index: Int): Int = items.removeAt(index)
}

fun selectedCollection(): Any {
    val other = ScopeCase.CollectionNamesake.Get() as? System.Collections.Generic.IReadOnlyCollection<String>
    check(other?.Marker() == 42)

    // Its imported base projects MutableCollection to the framework's
    // ICollection<T>, not the unrelated interface declared by ScopePublic.
    val mutable: MutableList<Int> = ScopedMutableList()
    mutable.add(0, 42)
    check(mutable.size == 2 && mutable[0] == 42 && mutable[1] == 21)
    val iterator = mutable.iterator()
    check(iterator.next() == 42)
    iterator.remove()
    check(mutable.single() == 21)

    val map = mutableMapOf("selected" to "framework")
    for (entry in map) {
        check(entry.key == "selected" && entry.setValue("updated") == "framework")
    }
    val source = ScopedCollection(listOf("selected", map.getValue("selected")))
    val values = source.iterator()
    check(values.next() == "selected" && values.next() == "updated" && !values.hasNext())
    return ScopedCollection(listOf("selected", "framework"))
}
