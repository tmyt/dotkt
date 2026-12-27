import BidirectionalInterop.NativeCapturedListElement
import BidirectionalInterop.NativeCapturedListSource

class MembershipCallCounter {
    private var count: Int = 0
    fun record() { count++ }
    fun calls(): Int = count
}

private open class NativeMembershipSet<T>(
    private val needle: T,
    private val stored: T,
    private val counter: MembershipCallCounter,
) : AbstractSet<T>() {
    override val size: Int get() = 1
    override fun iterator(): Iterator<T> = listOf(stored).iterator()
    override fun contains(element: T): Boolean {
        counter.record()
        return element == needle
    }
}

private class NativeMembershipList<T>(
    private val needle: T,
    private val stored: T,
    private val counter: MembershipCallCounter,
) : AbstractList<T>() {
    override val size: Int get() = 1
    override fun get(index: Int): T {
        check(index == 0)
        return stored
    }
    override fun contains(element: T): Boolean {
        counter.record()
        return element == needle
    }
}

private class InheritedNativeMembershipSet(counter: MembershipCallCounter) :
    NativeMembershipSet<String>("base", "value", counter) {
    override fun contains(element: String): Boolean = super.contains(element) && element == "base"
}

fun stringMembershipSet(counter: MembershipCallCounter): Any = NativeMembershipSet("needle", "value", counter)
fun intMembershipSet(counter: MembershipCallCounter): Any = NativeMembershipSet(42, 7, counter)
fun nullableMembershipSet(counter: MembershipCallCounter): Any = NativeMembershipSet<Int?>(null, 7, counter)
fun stringMembershipList(counter: MembershipCallCounter): Any = NativeMembershipList("needle", "value", counter)
fun inheritedMembershipSet(counter: MembershipCallCounter): Any = InheritedNativeMembershipSet(counter)

fun throwingMembershipSet(failure: Throwable): Any = object : AbstractSet<String>() {
    override val size: Int get() = 1
    override fun iterator(): Iterator<String> = listOf("value").iterator()
    override fun contains(element: String): Boolean = throw failure
}

@Suppress("UNCHECKED_CAST")
fun kotlinMembership(value: Any, element: Any?): Boolean = (value as Collection<Any?>).contains(element)

fun defaultMembershipSet(): Any = object : AbstractSet<String>() {
    override val size: Int get() = 1
    override fun iterator(): Iterator<String> = listOf("value").iterator()
}

fun explicitDefaultMembershipSet(): Any = object : AbstractSet<String>() {
    private var depth: Int = 0
    override val size: Int get() = 1
    override fun iterator(): Iterator<String> = listOf("value").iterator()
    override fun contains(element: String): Boolean {
        check(depth++ == 0)
        try { return clrCollContains(this, element) } finally { depth-- }
    }
}

fun defaultMembershipSubList(): Any = listOf("prefix", "value", "suffix").subList(1, 2)

private class NativeMembershipMap(
    private val keysCounter: MembershipCallCounter,
    private val valuesCounter: MembershipCallCounter,
) : AbstractMap<String, String>() {
    override val entries: Set<Map.Entry<String, String>> get() = mapOf("Key" to "Value").entries
    override fun containsKey(key: String): Boolean {
        keysCounter.record()
        return key.equals("key", ignoreCase = true)
    }
    override fun containsValue(value: String): Boolean {
        valuesCounter.record()
        return value.equals("value", ignoreCase = true)
    }
}

fun authoredMembershipMap(keysCounter: MembershipCallCounter, valuesCounter: MembershipCallCounter): Any =
    NativeMembershipMap(keysCounter, valuesCounter)

@Suppress("UNCHECKED_CAST")
fun kotlinKeyMembership(value: Any, key: String): Boolean = (value as Map<String, String>).keys.contains(key)

@Suppress("UNCHECKED_CAST")
fun kotlinValueMembership(value: Any, item: String): Boolean = (value as Map<String, String>).values.contains(item)

private open class NativeIndexList<T>(
    private val needle: T,
    private val stored: T,
    private val counter: MembershipCallCounter,
) : AbstractList<T>() {
    override val size: Int get() = 1
    override fun get(index: Int): T { check(index == 0); return stored }
    override fun indexOf(element: T): Int {
        counter.record()
        return if (element == needle) 0 else -1
    }
}

private class InheritedNativeIndexList(counter: MembershipCallCounter) :
    NativeIndexList<String>("needle", "value", counter) {
    override fun indexOf(element: String): Int = super.indexOf(if (element == "derived") "needle" else element)
}

fun stringIndexList(counter: MembershipCallCounter): Any = NativeIndexList("needle", "value", counter)
fun intIndexList(counter: MembershipCallCounter): Any = NativeIndexList(42, 7, counter)
fun nullableIndexList(counter: MembershipCallCounter): Any = NativeIndexList<Int?>(null, 7, counter)
fun inheritedIndexList(counter: MembershipCallCounter): Any = InheritedNativeIndexList(counter)

fun throwingIndexList(failure: Throwable): Any = object : AbstractList<String>() {
    override val size: Int get() = 1
    override fun get(index: Int): String { check(index == 0); return "value" }
    override fun indexOf(element: String): Int = throw failure
}

fun defaultIndexList(): Any = object : AbstractList<String>() {
    override val size: Int get() = 1
    override fun get(index: Int): String { check(index == 0); return "value" }
}

fun explicitDefaultIndexList(): Any = object : AbstractList<String>() {
    private var depth: Int = 0
    override val size: Int get() = 1
    override fun get(index: Int): String { check(index == 0); return "value" }
    override fun indexOf(element: String): Int {
        check(depth++ == 0)
        try { return clrListIndexOf(this, element) } finally { depth-- }
    }
}

class ForeignIndexList : BidirectionalInterop.NativeReadOnlyIndexBase()

@Suppress("UNCHECKED_CAST")
fun kotlinIndexOf(value: Any, element: Any?): Int = (value as List<Any?>).indexOf(element)

private class CapturedListChecks<Context>(private val context: Context) {
    fun <Marker> checkCapturedList(items: MutableList<*>, first: Any, middle: Any, last: Any, marker: Marker) {
        val reversed = items.asReversed()
        check(reversed[0] == last) { "Wrong reversed view for $context/$marker" }
        items.reverse()
        check(items[0] == last && reversed[0] == first)
        var calls = 0
        val failure = IllegalStateException("predicate failure")
        try {
            items.removeAll { calls++; throw failure }
            error("Predicate failed to throw")
        } catch (thrown: IllegalStateException) {
            check(thrown === failure && calls == 1)
        }
        calls = 0
        check(items.removeAll { calls++; it == middle })
        check(calls == 3 && items.removeLast() == first && items.single() == last)
    }
}

// The dictionary's pair view must not recursively grow the captured frame.
private fun <T> MutableList<T>.distinctCount(): Int {
    val seen = HashMap<T, Int>()
    for (item in this) seen[item] = 1
    return seen.size
}

fun checkAotCollectionOperations() {
    val checks = CapturedListChecks(7)
    checks.checkCapturedList(mutableListOf("a", "b", "c"), "a", "b", "c", 11L)
    checks.checkCapturedList(mutableListOf(1, 2, 3), 1, 2, 3, 12L)
    checks.checkCapturedList(
        NativeCapturedListSource.Create() as MutableList<*>,
        NativeCapturedListElement(1), NativeCapturedListElement(2), NativeCapturedListElement(3), 13L,
    )
    val empty: MutableList<*> = mutableListOf<Int>()
    check(empty.asReversed().isEmpty())
    check(empty.distinctCount() == 0)
    val names = listOf("b", "a", "c")
    check(names.sortedBy { it }.first() == "a")
    check(listOf(2, 1).sortedBy { it }.first() == 1)
    check(names.foldRight("") { name, text -> text + name } == "cab")
    val deque: MutableList<Int> = ArrayDeque(listOf(1, 2))
    val cursor = deque.listIterator()
    check(cursor.hasNext() && cursor.next() == 1 && cursor.previousIndex() == 0)
    cursor.set(3)
    cursor.add(4)
    check(cursor.nextIndex() == 2 && deque == listOf(3, 4, 2))
    check("a" in hashSetOf("a", "b"))
    val set: MutableSet<Int> = hashSetOf(1, 2)
    check(set.removeAll { it == 1 } && 2 in set && 1 !in set)
    check(mutableListOf("a", "b").removeAll(listOf("a")))
    val map = mutableMapOf("a" to 1, "b" to 2)
    map.keys.removeAll { it == "a" }
    check(map.size == 1 && map["b"] == 2)
}
