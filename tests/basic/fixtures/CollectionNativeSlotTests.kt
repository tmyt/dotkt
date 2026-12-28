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
private class ReadChild : Read()
private open class Inherited : AbstractList<String>() {
    override val size get() = 2
    override fun get(index: Int) = if (index == 0) "x" else "y"
    open fun IndexOf(element: String) = 99
}

private class Padded<T>(private val item: T) : AbstractList<T?>() {
    override val size get() = 2
    override fun get(index: Int): T? = if (index == 0) null else item
}

private open class Parent : MutableList<String> by arrayListOf("x", "y")
private class Restated : Parent(), MutableList<String> {
    open fun IndexOf(element: String) = 99
}
private open class QueryBridgeCollision : MutableList<String> by arrayListOf("storage") {
    override fun contains(element: String) = element == "selected"
    fun contains(element: Int) = element == 42
    @kotlin.clr.ClrName("dotkt\$slot\$contains")
    fun decoy(element: Any?) = element == "decoy"
}
private class InheritedQueryBridgeCollision : QueryBridgeCollision()

private open class NamedBase {
    @kotlin.clr.ClrName("dotkt\$slot\$isEmpty\$1")
    open fun probe() = true
}
private class NamedValues : NamedBase(), Collection<String> by listOf("x") {
    override fun probe() = false
    @kotlin.clr.ClrName("dotkt\$slot\$isEmpty")
    fun decoy(x: Int) = x == 0
}

@Suppress("UNCHECKED_CAST")
private class NativeOverride : MutableCollection<Int> by arrayListOf(1, 2),
    ICollection<Int> by (arrayListOf(1, 2) as Any as ICollection<Int>) {
    override fun iterator() = mutableListOf(1, 2).iterator()
    override fun Contains(element: Int) = false
}

class CollectionNativeSlotTests {
    @TestAttribute
    @Suppress("UNCHECKED_CAST")
    fun inheritedQueryBridgeIgnoresAnAuthoredMethodWithItsPreferredName() {
        val child = InheritedQueryBridgeCollision()
        val erased: Collection<*> = child
        check(erased.contains("selected") && !erased.contains("storage") && !erased.contains(42))
        val native = child as ICollection<String>
        check(native.Contains("selected") && !native.Contains("storage"))
        check(child.contains(42) && child.decoy("decoy"))

        val named = NamedValues()
        val base: NamedBase = named
        val values: Collection<*> = named
        check(!base.probe() && named.decoy(0) && !values.isEmpty())
    }

    @TestAttribute
    fun nullableElementOverridesTheEmittedBaseIndexer() {
        val base: AbstractList<Int?> = Padded(42)
        check(base[0] == null && base[1] == 42)
    }

    @TestAttribute
    @Suppress("UNCHECKED_CAST")
    fun nativeSlotsIgnoreUnrelatedKotlinVirtuals() {
        val mutable = Mutable()
        check(!mutable.Contains("x") && mutable.get_IsReadOnly() && mutable.IndexOf("y") == 99)
        val collection = mutable as ICollection<String>
        check(collection.Contains("x") && !collection.IsReadOnly)
        check((mutable as IList<String>).IndexOf("y") == 1)

        val restated = Restated()
        check(restated.IndexOf("y") == 99 && (restated as IList<String>).IndexOf("y") == 1)
        val both = NativeOverride()
        check(both.contains(1) && !(both as ICollection<Int>).Contains(1))

        val read = ReadChild()
        check(!read.Contains("x") && !read.get_IsReadOnly())
        val storage = read as ICollection<String>
        check(storage.Contains("x") && storage.IsReadOnly)

        val inherited = Inherited()
        check(inherited.IndexOf("y") == 99)
        check((inherited as IList<String>).IndexOf("y") == 1)
    }
}
