// A Kotlin collection class exposes the CLR collection slots it implements explicitly. Those views must name the
// selected CLR slot, not a same-named member found by search.
package inheritedslotviews

class SlotViewBag : Collection<Int> {
    private val items = listOf(4, 5, 6)
    override val size: Int get() = items.size
    override fun isEmpty(): Boolean = items.isEmpty()
    override fun contains(element: Int): Boolean = element in items
    override fun containsAll(elements: Collection<Int>): Boolean = items.containsAll(elements)
    override fun iterator(): Iterator<Int> = items.iterator()
}

class SlotViewList(private val inner: MutableList<String> = mutableListOf("first", "second")) : MutableList<String> by inner
