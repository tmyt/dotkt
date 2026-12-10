package scope.consumer

private class ScopedCollection<T>(private val items: List<T>) : Collection<T> {
    override val size: Int get() = items.size
    override fun isEmpty(): Boolean = items.isEmpty()
    override fun contains(element: T): Boolean = items.contains(element)
    override fun containsAll(elements: Collection<T>): Boolean = items.containsAll(elements)
    override fun iterator(): Iterator<T> = items.iterator()
}

fun selectedCollection(): Any = ScopedCollection(listOf("selected", "framework"))
