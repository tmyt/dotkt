import NUnit.Framework.TestAttribute
import kotlin.coroutines.Continuation
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.startCoroutine

private fun interface ErasedCapturedQueryValue { fun read(): Any? }

private open class ErasedCollectionQuerySet<E>(private val values: List<E>) : AbstractSet<E>() {
    override val size: Int get() = values.size
    override fun iterator(): Iterator<E> = values.iterator()
}

private class ErasedCollectionQueryOverride : ErasedCollectionQuerySet<Int>(listOf(1)) {
    var calls = 0
    var result = true
    override fun containsAll(elements: Collection<Int>): Boolean { calls++; return result }
}

private open class ErasedCountingQueries<E>(values: List<E>) : ErasedCollectionQuerySet<E>(values) {
    var calls = 0
    var failure: IllegalStateException? = null
    var capturedResult: Any? = null
    override fun contains(element: E): Boolean {
        calls++
        val captured: () -> Any? = { element }
        check(captured() == (element as Any?))
        val alias = element
        val nested: () -> (() -> Any?) = {
            val secondAlias = alias
            { secondAlias }
        }
        check(nested()() == (element as Any?))
        val sam = ErasedCapturedQueryValue { element as Any? }
        check(sam.read() == (element as Any?))
        val suspended: suspend () -> Any? = {
            val aliasInSuspend = element
            val read: () -> Any? = { aliasInSuspend }
            read()
        }
        suspended.startCoroutine(object : Continuation<Any?> {
            override val context = EmptyCoroutineContext
            override fun resumeWith(result: Result<Any?>) { capturedResult = result.getOrThrow() }
        })
        check(capturedResult == (element as Any?))
        val pending = failure
        if (pending != null) throw pending
        return super.contains(element)
    }
}

private class ErasedTypedQuery : ErasedCollectionQuerySet<Int>(listOf(1)) {
    var calls = 0
    override fun contains(element: Int): Boolean { calls++; return super.contains(element) }
}

private open class ErasedQueryBound
private class ErasedQueryItem : ErasedQueryBound()
private open class ErasedBoundedQueries<E : ErasedQueryBound>(private val values: List<E>) : AbstractSet<E>() {
    var calls = 0
    override val size: Int get() = values.size
    override fun iterator(): Iterator<E> = values.iterator()
    override fun contains(element: E): Boolean {
        calls++
        val captured: () -> Any? = { element }
        check(captured() === element)
        return super.contains(element)
    }
    fun contains(element: String): Boolean = error("unrelated overload was selected")
}

private interface ErasedIntegerQueries : Collection<Int>
private interface ErasedDeclaredQueries : Collection<Int> { override fun contains(element: Int): Boolean }
private interface ErasedNullableQueries : Collection<String?>
private interface ErasedItemQueries : Collection<ErasedQueryItem>
private class ErasedInheritedIntegerQueries : ErasedCountingQueries<Int>(listOf(1)), ErasedIntegerQueries
private class ErasedInheritedDeclaredQueries : ErasedCountingQueries<Int>(listOf(1)), ErasedDeclaredQueries
private class ErasedInheritedNullableQueries : ErasedCountingQueries<String?>(listOf(null, "x")), ErasedNullableQueries
private class ErasedInheritedItemQueries(item: ErasedQueryItem) :
    ErasedBoundedQueries<ErasedQueryItem>(listOf(item)), ErasedItemQueries

private class ErasedNativeBackedQueries<E>(private val values: ArrayList<E>) : AbstractSet<E>() {
    var calls = 0
    override val size: Int get() = values.size
    override fun iterator(): Iterator<E> = values.iterator()
    override fun contains(element: E): Boolean { calls++; return values.contains(element) }
}

private class ErasedMapBackedQueries<E>(private val values: List<E>) : AbstractSet<E>() {
    private val positions = HashMap<E, Int>()
    init { for (index in values.indices) positions[values[index]] = index }
    var calls = 0
    override val size: Int get() = values.size
    override fun iterator(): Iterator<E> = values.iterator()
    override fun contains(element: E): Boolean { calls++; return positions.containsKey(element) }
}

private enum class ErasedQueryEnum { ITEM }

private class ErasedOuterQuery<A> {
    inner class Values<B>(private val values: List<B>) : AbstractSet<B>() {
        override val size: Int get() = values.size
        override fun iterator(): Iterator<B> = values.iterator()
    }
}

private class ErasedQueryCursor<T>(private val value: T) : ListIterator<T> {
    var position = 0
    val exhausted = NoSuchElementException("end")
    override fun hasNext(): Boolean = position == 0
    override fun hasPrevious(): Boolean = position == 1
    override fun next(): T { if (!hasNext()) throw exhausted; position++; return value }
    override fun previous(): T { if (!hasPrevious()) throw exhausted; position--; return value }
    override fun nextIndex(): Int = position
    override fun previousIndex(): Int = position - 1
}

private fun <T> erasedQueryNext(receiver: () -> Iterator<T>): Any? = receiver().next()
private fun <T> erasedQueryPrevious(receiver: ListIterator<T>): Any? = receiver.previous()

private fun <T> erasedCollectionQueryLoop(target: Collection<T>, values: Collection<T>): Boolean {
    for (value in values) {
        val alias = value
        if (!target.contains(alias)) return false
    }
    return true
}

private fun <T> erasedCollectionQueryConsumer(values: Collection<T>, consume: (T) -> String): String {
    val value = values.iterator().next()
    val deferred = { consume(value) }
    return deferred()
}

private class ErasedBoundedRemoval<E : ErasedQueryBound> : MutableCollection<E> by mutableListOf() {
    var calls = 0
    override fun remove(element: E): Boolean { calls++; return element is ErasedQueryItem }
}

private open class ErasedRemovalBase<T> {
    fun remove(element: T): Boolean = element == null
}

private class ErasedNullableRemoval : ErasedRemovalBase<Int?>(), MutableCollection<Int?> {
    override val size get() = 0
    override fun add(element: Int?) = false
    override fun addAll(elements: Collection<Int?>) = false
    override fun clear() {}
    override fun iterator() = mutableListOf<Int?>().iterator()
    override fun contains(element: Int?) = false
    override fun containsAll(elements: Collection<Int?>) = false
    override fun isEmpty() = true
    override fun removeAll(elements: Collection<Int?>) = false
    override fun retainAll(elements: Collection<Int?>) = false
}

private class ErasedCheckedRemoval : MutableCollection<String> by mutableListOf() {
    var calls = 0
    val failure = IllegalArgumentException("authored")
    override fun remove(element: String): Boolean {
        calls++
        if (element == "throw") throw failure
        return element == "accept"
    }
}

class ErasedCollectionQueryTests {
    @TestAttribute
    fun removeRejectsIncompatibleQueriesBeforeInvokingTheSelectedSlot() {
        val values = mutableListOf(0, 1, 2)
        check(!values.remove("x" as Any?) && !values.remove(null as Any?))
        check(!values.remove(1.toByte() as Any?) && values.remove(2 as Any?))
        check(values == listOf(0, 1))
        val nullable = mutableListOf<Int?>(null, 1)
        check(nullable.remove(null as Any?) && nullable.single() == 1)
        val inherited: MutableCollection<Int?> = ErasedNullableRemoval()
        check(inherited.remove(null as Any?))
        val checked = ErasedBoundedRemoval<ErasedQueryBound>()
        val bounded: MutableCollection<ErasedQueryBound> = checked
        check(!bounded.remove(null as Any?) && bounded.remove(ErasedQueryItem()) && checked.calls == 1)
        val map = mutableMapOf(1 to "one")
        check(!map.keys.remove("1" as Any?) && !map.values.remove(1 as Any?))
        check(!map.entries.remove(null as Any?) && !map.entries.remove("x" as Any?))
        check(map.entries.remove(map.entries.first() as Any?) && map.isEmpty())
        val custom = ErasedCheckedRemoval()
        val surface: MutableCollection<String> = custom
        check(!surface.remove(null as Any?) && !surface.remove(1 as Any?) && custom.calls == 0)
        check(surface.remove("accept" as Any?) && custom.calls == 1)
        try {
            surface.remove("throw" as Any?)
            error("expected failure")
        } catch (actual: IllegalArgumentException) {
            check(actual === custom.failure && custom.calls == 2)
        }
    }

    @TestAttribute
    fun genericQueryValuesRemainErasedUntilAnActualTypedConsumer() {
        val integers = ErasedCollectionQuerySet(listOf(1))
        check(integers.equals(setOf(1)))
        check(!integers.equals(setOf("x")))
        check(!integers.equals(setOf<Int?>(null)))
        val erased: Collection<*> = integers
        check(!erased.containsAll(listOf("x")) && !erased.containsAll(listOf(null)))
        check(erased.containsAll(listOf(1)) && erased.containsAll(emptyList<Any?>()))

        val strings = ErasedCollectionQuerySet(listOf("x"))
        check(strings.equals(setOf("x")) && !strings.equals(setOf(1)))
        check(!strings.equals(setOf<String?>(null)))
        val nullable = ErasedCollectionQuerySet(listOf<Int?>(null, 1))
        check(nullable.equals(setOf(null, 1)))
        check(!nullable.equals(setOf("x", 1)))
        check(ErasedCollectionQuerySet(emptyList<Int>()).equals(emptySet<String>()))

        val foreign = System.Collections.Generic.HashSet<String>()
        foreign.Add("x")
        check(!integers.equals(foreign as Set<*>))
        check(strings.equals(foreign as Set<*>))
        val reference = Any()
        check(ErasedCollectionQuerySet(listOf(reference)).equals(setOf(reference)))
        check(!ErasedCollectionQuerySet(listOf(reference)).equals(setOf(Any())))
        check(!integers.equals(strings) && !strings.equals(integers))

        val counted = ErasedCountingQueries(listOf(1))
        check(!counted.equals(setOf("x")) && counted.calls == 1)
        check(!counted.equals(setOf<Int?>(null)) && counted.calls == 2)
        val failure = IllegalStateException("authored")
        counted.failure = failure
        try {
            (counted as Collection<*>).containsAll(listOf("x"))
            error("contains override exception was suppressed")
        } catch (actual: IllegalStateException) { check(actual === failure && counted.calls == 3) }
        val typed = ErasedTypedQuery()
        check(!typed.equals(setOf("x")) && typed.calls == 0)
        check(typed.equals(setOf(1)) && typed.calls == 1)
        val boundedValue = ErasedQueryBound()
        val bounded = ErasedBoundedQueries(listOf(boundedValue))
        check(!bounded.equals(setOf("x")) && bounded.calls == 0)
        check(bounded.equals(setOf(boundedValue)) && bounded.calls == 1)
        val inherited = ErasedInheritedIntegerQueries()
        check((inherited as ErasedIntegerQueries).contains(1) && inherited.calls == 1)
        check(!(inherited as ErasedIntegerQueries).contains(2) && inherited.calls == 2)
        val declared = ErasedInheritedDeclaredQueries()
        check((declared as ErasedDeclaredQueries).contains(1) && declared.calls == 1)
        val inheritedNullable = ErasedInheritedNullableQueries()
        check((inheritedNullable as ErasedNullableQueries).contains(null) && inheritedNullable.calls == 1)
        check((inheritedNullable as ErasedNullableQueries).contains("x") && inheritedNullable.calls == 2)
        val item = ErasedQueryItem()
        val inheritedBounded = ErasedInheritedItemQueries(item)
        check((inheritedBounded as ErasedItemQueries).contains(item) && inheritedBounded.calls == 1)
        check(!(inheritedBounded as ErasedItemQueries).contains(ErasedQueryItem()) && inheritedBounded.calls == 2)
        val otherBound = ErasedBoundedQueries(listOf(item))
        check(!otherBound.equals(setOf(ErasedQueryBound())) && otherBound.calls == 1)
        val nativeBacked = ErasedNativeBackedQueries(arrayListOf(1))
        check(!nativeBacked.equals(setOf("x")) && nativeBacked.calls == 1)
        check(!nativeBacked.equals(setOf<Int?>(null)) && nativeBacked.calls == 2)
        check(nativeBacked.equals(setOf(1)) && nativeBacked.calls == 3)
        val mapBacked = ErasedMapBackedQueries(listOf(1))
        check(!mapBacked.equals(setOf("x")) && mapBacked.calls == 1)
        check(!mapBacked.equals(setOf<Int?>(null)) && mapBacked.calls == 2)
        check(mapBacked.equals(setOf(1)) && mapBacked.calls == 3)
        val entries: List<*> = ErasedQueryEnum.entries
        check(!entries.contains("ITEM") && !entries.contains(null))
        check(entries.indexOf("ITEM") == -1 && entries.lastIndexOf(null) == -1)
        check(ErasedOuterQuery<String>().Values(listOf(1)).contains(1))

        val cursor = ErasedQueryCursor(reference)
        var receiverCalls = 0
        check(erasedQueryNext { receiverCalls++; cursor } === reference && receiverCalls == 1)
        check(erasedQueryPrevious(cursor) === reference && cursor.position == 0)
        check(erasedQueryNext { receiverCalls++; cursor } === reference && receiverCalls == 2)
        try {
            erasedQueryNext { receiverCalls++; cursor }
            error("iterator exception was suppressed")
        } catch (actual: NoSuchElementException) { check(actual === cursor.exhausted && receiverCalls == 3) }

        val overridden = ErasedCollectionQueryOverride()
        check(overridden.equals(setOf("x")) && overridden.calls == 1)
        overridden.result = false
        check(!overridden.equals(setOf(1)) && overridden.calls == 2)

        @Suppress("UNCHECKED_CAST")
        val unrelated = listOf("x") as Collection<Int>
        check(!erasedCollectionQueryLoop(integers, unrelated))
        check(erasedCollectionQueryLoop(integers, listOf(1)))
        check(erasedCollectionQueryConsumer(listOf(7)) { "number=$it" } == "number=7")
        try {
            erasedCollectionQueryConsumer(unrelated) { "number=${it + 1}" }
            error("a concrete Int consumer accepted a String")
        } catch (expected: ClassCastException) {
            // The typed consumer, not a generic iterator or alias local, owns this extraction.
        }
    }
}
