// #400 cross-module half: the Kotlin-only mutable-collection members across an assembly boundary.
//
// `roundtrip.collslots.TrackedBag` is compiled into the producer library and consumed HERE through its projected
// reference KLIB. Its `removeAll`/`retainAll`/`addAll` overrides have no slot on the BCL `ICollection<E>` face; they
// are reachable only because the producer assembly carries the compiler-authored
// `DotKt.Runtime.CompilerServices.KotlinMutableCollectionSlots` interface with an exact MethodImpl per member, and the
// consumer emits nothing but a call to the stdlib dispatcher that tests for it.
//
// The assertions are on the producer's CALL COUNTERS, not on results: a result can coincide with what the BCL default
// would compute, a counter cannot.
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import NUnit.Framework.Legacy.ClassicAssert.IsTrue as assertTrue
import roundtrip.collslots.Feed
import roundtrip.collslots.ExternalDefaultIterator
import roundtrip.collslots.ExternalDefaultCollection
import roundtrip.collslots.ExternalIteratorProvider
import roundtrip.collslots.TrackedBag
import roundtrip.collslots.makeTrackedBag
import roundtrip.collslots.ReplacingResultList
import roundtrip.collslots.makeReplacingResultList
import roundtrip.collslots.ExternalAddProvider
import roundtrip.collslots.ExternalDefaultAdd
import roundtrip.collslots.NativeFeed

private class CrossModuleInheritedAddResult<T>(values: MutableList<T>) : ReplacingResultList<T>(values)
private class ImportedNativeFeed(source: ClrEnumerable<Int>) : NativeFeed<Int>(source)

// These are source conversions of imported declarations. The two element types
// distinguish a restored hidden parent from the direct CLR face with the same head.
private fun words(feed: roundtrip.collslots.MixedFeed): Iterable<String> = feed
private fun nativeInts(feed: roundtrip.collslots.ThroughPrivate<Int>): ClrEnumerable<Int> = feed
private fun bclInts(feed: roundtrip.collslots.BclFeed<Int>): System.Collections.Generic.IEnumerable<Int> = feed
private abstract class ImportedMap : roundtrip.collslots.DeclaredMap<String, String>

private class CrossModuleAddProvider<T>(private val values: MutableList<T>) :
    ExternalAddProvider<T>(values), MutableCollection<T> {
    override val size: Int get() = values.size
    override fun isEmpty() = values.isEmpty()
    override fun contains(element: T) = values.contains(element)
    override fun containsAll(elements: Collection<T>) = values.containsAll(elements)
    override fun iterator() = values.iterator()
    override fun addAll(elements: Collection<T>) = values.addAll(elements)
    override fun remove(element: T) = values.remove(element)
    override fun removeAll(elements: Collection<T>) = values.removeAll(elements)
    override fun retainAll(elements: Collection<T>) = values.retainAll(elements)
    override fun clear() = values.clear()
}

private class CrossModuleDefaultAdd : ExternalDefaultAdd, MutableCollection<Int> {
    override val defaultAddStorage: MutableList<Int> = mutableListOf(1)
    override val size: Int get() = defaultAddStorage.size
    override fun isEmpty() = defaultAddStorage.isEmpty()
    override fun contains(element: Int) = defaultAddStorage.contains(element)
    override fun containsAll(elements: Collection<Int>) = defaultAddStorage.containsAll(elements)
    override fun iterator() = defaultAddStorage.iterator()
    override fun addAll(elements: Collection<Int>) = defaultAddStorage.addAll(elements)
    override fun remove(element: Int) = defaultAddStorage.remove(element)
    override fun removeAll(elements: Collection<Int>) = defaultAddStorage.removeAll(elements)
    override fun retainAll(elements: Collection<Int>) = defaultAddStorage.retainAll(elements)
    override fun clear() = defaultAddStorage.clear()
}

private fun <T> crossModuleAddResult(receiver: MutableCollection<T>, element: T): Boolean = receiver.add(element)

// The enumerable face of this class arrives entirely through the PRODUCER assembly: `Feed<T> : Iterable<T>` is
// declared there, so nothing in this module states `IEnumerable<Int>` for it. The reverse bridge is owed all the
// same, and must be found by walking the referenced supertype graph.
class CrossModuleFeedNumbers : Feed<Int> {
    override fun iterator(): Iterator<Int> = listOf(1, 2, 3).iterator()
}

class CrossModuleInheritedIterator(items: List<String>) : ExternalIteratorProvider<String>(items), Feed<String>
class CrossModuleDefaultIterator : ExternalDefaultIterator, Iterable<Int>
private class CrossModuleBottomIterator : roundtrip.collslots.ExternalBottomIterator(), Iterable<Int>, Sequence<String>
private class ReverseBottomIterator : Sequence<String>, Iterable<Int> {
    override fun iterator(): Iterator<Nothing> = throw UnsupportedOperationException("local iterator")
}
private class SharedIterator : Iterable<Int>, Sequence<Int> {
    override fun iterator() = listOf(17).iterator()
}
private class BoundSlots<I : Iterator<Int>?>(private val cursor: I & Any) : Iterable<Int>, Sequence<Any> {
    override fun iterator(): I & Any = cursor
}
private class InheritedBoundSlots<E, I : Iterator<E>, J : I>(cursor: J) :
    roundtrip.collslots.ExternalBoundIterator<E, J>(cursor), Iterable<E>
private class ReturningSlots : Iterable<Any>, Sequence<String> {
    override fun iterator(): Iterator<String> = listOf("a", "b").iterator()
}
private class NullableSlots : Iterable<Int?> {
    override fun iterator(): Iterator<Int?> = listOf(1, null).iterator()
}
private class GenericNullableSlots<T>(private val item: T) : Iterable<T?> {
    override fun iterator(): Iterator<T?> = listOf(item, null).iterator()
}
private class InheritedMultipleSlots(items: List<String>) : ExternalIteratorProvider<String>(items), Feed<String>, Sequence<Any>
private class NativeAndKotlinSlots : Iterable<String>, System.Collections.Generic.IEnumerable<Int> {
    override fun iterator(): Iterator<Nothing> = throw UnsupportedOperationException("kotlin")
    override fun GetEnumerator(): System.Collections.Generic.IEnumerator<Int> =
        (listOf(73) as System.Collections.Generic.IEnumerable<Int>).GetEnumerator()
}
private class DelegateSlots : Iterable<() -> Any>, Sequence<System.Func1<Any>> {
    override fun iterator(): Iterator<Nothing> = throw UnsupportedOperationException("delegate")
}
class CrossModuleDefaultCollection : ExternalDefaultCollection {
    private val backing = listOf(1)
    override val size: Int get() = backing.size
    override fun contains(element: Int): Boolean = backing.contains(element)
    override fun containsAll(elements: Collection<Int>): Boolean = backing.containsAll(elements)
    override fun iterator(): Iterator<Int> = backing.iterator()
}

class KotlinCollectionSlotTests {
    @TestAttribute
    fun constructedEnumerationSlotsUseTheirOwnPhysicalIdentities() {
        fun <T> collect(value: Any): List<T> {
            val cursor = (value as System.Collections.Generic.IEnumerable<T>).GetEnumerator()
            val result = mutableListOf<T>()
            while ((cursor as System.Collections.IEnumerator).MoveNext()) result.add(cursor.Current)
            return result
        }
        check(collect<Int>(BoundSlots<Iterator<Int>?>(listOf(23).iterator())) == listOf(23))
        check(collect<Any>(BoundSlots<Iterator<Int>?>(listOf(29).iterator())) == listOf(29))
        check(collect<Int>(InheritedBoundSlots<Int, Iterator<Int>, Iterator<Int>>(listOf(42).iterator())) == listOf(42))
        val returning = ReturningSlots()
        check(collect<Any>(returning) == listOf("a", "b"))
        check(collect<String>(returning) == listOf("a", "b"))
        val raw = (returning as System.Collections.IEnumerable).GetEnumerator()
        check(raw.MoveNext() && raw.Current == "a")
        check(collect<Int>(SharedIterator()) == listOf(17))
        check(collect<Int?>(NullableSlots()) == listOf(1, null))
        check(collect<String?>(GenericNullableSlots("x")) == listOf("x", null))
        check(collect<String>(InheritedMultipleSlots(listOf("x"))) == listOf("x"))
        check(collect<Any>(InheritedMultipleSlots(listOf("x"))) == listOf("x"))
        check(collect<Int>(NativeAndKotlinSlots()) == listOf(73))
        val delegates: Any = DelegateSlots()
        try { (delegates as System.Collections.Generic.IEnumerable<System.Func1<Any>>).GetEnumerator(); error("returned") }
        catch (ex: UnsupportedOperationException) { check(ex.message == "delegate") }
    }

    @TestAttribute
    fun crossModuleAddKeepsTheAuthoredBooleanWithoutGrowingTheCollection() {
        val value = ReplacingResultList(mutableListOf(1))
        check(value.add(2))
        val exact: MutableList<Int> = value
        check(exact.add(3))
        val projected: MutableList<in Int> = exact
        check(projected.add(4))
        val collection: MutableCollection<in Int> = exact
        check(collection.add(5))
        check(crossModuleAddResult(exact, 6))
        check(value.size == 1 && value[0] == 6 && value.addCalls == 5)
        val inherited = CrossModuleInheritedAddResult(mutableListOf("before"))
        check(crossModuleAddResult(inherited, "after") && inherited[0] == "after")
        val nullable = makeReplacingResultList<Int?>(1)
        check(nullable.add(null) && nullable[0] == null)
        val provider = CrossModuleAddProvider(mutableListOf<String?>("before"))
        check(crossModuleAddResult(provider, null) && provider.first() == null && provider.providerAddCalls == 1)
        val defaults = CrossModuleDefaultAdd()
        check(crossModuleAddResult(defaults, 7) && defaults.defaultAddStorage[0] == 7 && defaults.size == 1)
    }

    @TestAttribute
    fun crossModuleOverrideIsReachedThroughTheKotlinInterface() {
        val b: TrackedBag<Int> = makeTrackedBag()
        val c: MutableCollection<Int> = b

        assertTrue(c.removeAll(listOf(2, 4)))
        assertEquals(1, b.removeAllCalls)
        assertEquals("[1, 3]", b.render())

        assertTrue(c.retainAll(listOf(3)))
        assertEquals(1, b.retainAllCalls)
        assertEquals("[3]", b.render())

        assertTrue(c.addAll(listOf(8, 9)))
        assertEquals(1, b.addAllCalls)
        assertEquals("[3, 8, 9]", b.render())
    }

    // The reverse enumerator bridge across the boundary (#400): the producer's `GetEnumerator` and its module-private
    // `dotkt$EnumeratorOverKotlinIterator` adapter live in the PRODUCER assembly, and this consumer reaches them
    // through the ordinary CLR enumerable face — a `for`-in here, and a compiled stdlib body reached through the
    // read-only `Collection<E>` slot.
    @TestAttribute
    fun crossModuleEnumerationGoesThroughTheProducersGetEnumerator() {
        val b: TrackedBag<Int> = makeTrackedBag()
        var sum = 0
        for (e in b) sum += e
        assertEquals(10, sum)
        val readOnly: Collection<Int> = b
        assertEquals(4, readOnly.count())
        assertEquals("1,2,3,4", readOnly.joinToString(","))
    }

    // An implementer of a producer-declared `Iterable`-derived interface: the face is reachable only through the
    // referenced assembly's metadata, and the bridge must still be stated on this consumer's own class.
    @TestAttribute
    fun anImplementerOfAReferencedIterableInterfaceGetsItsBridge() {
        val native = ImportedNativeFeed(listOf(7) as ClrEnumerable<Int>).GetEnumerator()
        assertEquals(true, native.MoveNext())
        assertEquals(7, native.current())
        val numbers = CrossModuleFeedNumbers()
        assertEquals(listOf(1, 2, 3), numbers.toList())
        assertEquals(6, numbers.sum())
        var seen = 0
        for (n in numbers) seen += n
        assertEquals(6, seen)
    }

    @TestAttribute
    fun aReferencedNonEnumerableBaseCanProvideTheIteratorBody() {
        val values = CrossModuleInheritedIterator(listOf("x", "yy", "zzz"))
        assertEquals("x|yy|zzz", values.joinToString("|"))
        assertEquals(6, values.sumOf { it.length })
    }

    @TestAttribute
    fun oneIteratorBodyImplementsEveryConstructedEnumerationSlot() {
        fun checkBoth(bottom: Any, message: String) {
            try { (bottom as ClrEnumerable<Int>).GetEnumerator(); error("iterator returned") }
            catch (ex: UnsupportedOperationException) { assertEquals(message, ex.message) }
            try { (bottom as ClrEnumerable<String>).GetEnumerator(); error("iterator returned") }
            catch (ex: UnsupportedOperationException) { assertEquals(message, ex.message) }
        }
        checkBoth(CrossModuleBottomIterator(), "inherited iterator")
        checkBoth(ReverseBottomIterator(), "local iterator")
        assertEquals(17, SharedIterator().iterator().next())
    }

    @TestAttribute
    fun aReferencedInterfaceDefaultCanProvideTheIteratorBody() {
        val values = CrossModuleDefaultIterator()
        assertEquals(listOf(4, 5, 6), values.toList())
        assertEquals(15, values.sum())
    }

    @TestAttribute
    fun aReferencedCollectionInterfaceDefaultOwnsTheProjectedSlot() {
        val value: Any = CrossModuleDefaultCollection()
        assertTrue(value is Collection<*>)
        if (value is Collection<*>) assertTrue(value.isEmpty())
    }

    @TestAttribute
    fun crossModuleConcreteCallStillDispatchesToTheSameBody() {
        val b: TrackedBag<Int> = makeTrackedBag()
        // The concrete static type resolves the member exactly (no dispatcher involved); it must reach the same body.
        assertTrue(b.removeAll(listOf(1)))
        assertEquals(1, b.removeAllCalls)
        assertEquals("[2, 3, 4]", b.render())
    }
}
