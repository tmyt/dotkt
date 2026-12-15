package collectionnativeslots

import NUnit.Framework.TestAttribute
import System.Collections.Generic.ICollection
import System.Collections.Generic.IList

private open class Mutable : MutableList<String> by arrayListOf("x", "y") {
    open fun Contains(element: String) = false
    open fun get_IsReadOnly() = true
    open fun IndexOf(element: String) = 99
}
private open class Read : Collection<String> by listOf("x", "y") {
    open fun Contains(element: String) = false
    open fun get_IsReadOnly() = false
}
private open class Inherited : AbstractList<String>() {
    override val size get() = 2
    override fun get(index: Int) = if (index == 0) "x" else "y"
    open fun IndexOf(element: String) = 99
}

class CollectionNativeSlotTests {
    @TestAttribute
    @Suppress("UNCHECKED_CAST")
    fun nativeSlotsIgnoreUnrelatedKotlinVirtuals() {
        val mutable = Mutable()
        check(!mutable.Contains("x") && mutable.get_IsReadOnly() && mutable.IndexOf("y") == 99)
        val collection = mutable as ICollection<String>
        check(collection.Contains("x") && !collection.IsReadOnly)
        check((mutable as IList<String>).IndexOf("y") == 1)

        val read = Read()
        check(!read.Contains("x") && !read.get_IsReadOnly())
        val storage = read as ICollection<String>
        check(storage.Contains("x") && storage.IsReadOnly)

        val inherited = Inherited()
        check(inherited.IndexOf("y") == 99)
        check((inherited as IList<String>).IndexOf("y") == 1)
    }
}
