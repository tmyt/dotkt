import ForeignStar.Factory
import ForeignStar.IRead
import MutableListInterop.DualMutableList
import MutableListInterop.RawMutableList
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import System.Collections.Generic.List as NetList
import kotlin.clr.ClrRef
import kotlin.clr.byref
import kotlin.coroutines.Continuation
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.resume
import kotlin.coroutines.startCoroutine
import kotlin.coroutines.suspendCoroutine

private inline fun <T> genericFirst(items: NetList<T>, crossinline prefix: () -> String): () -> String = {
    val view: NetList<*> = items
    prefix() + view.Count
}

private fun describe(items: List<*>): () -> String = inlinedDescription(items) { "items " }

private open class DelegatedView(val view: IRead<*> = Factory.DualRead().StringView(), val result: Any? = view.ReadView())

private class DerivedView : DelegatedView()

private class SelfDelegatedView(val view: IRead<*> = Factory.DualRead().IntView(), val result: Any? = view.ReadView(), size: Int) {
    constructor() : this(size = 1)
}

private fun itemAtNestedIndex(data: MutableList<*>, input: MutableList<Int>, other: MutableList<*>, change: Boolean): Any? =
    data[run {
        var items: MutableList<*> = input
        if (change) items = other
        (items[0] as Int) - 7
    }]

private fun <T> removeFirst(input: MutableList<T>, removed: Any? = run {
    val star: MutableList<*> = input
    star.removeAt(0)
}): Any? = removed

// `other` is not a generic list. Reading `items` through the view of `first` would throw.
private fun assignedInLambda(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    val change = { items = other }
    change()
    return items[0]
}

private fun assignedInInlinedLambda(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    run { items = other }
    return items[0]
}

private fun assignedInLocalFunction(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    fun change() { items = other }
    change()
    return items[0]
}

private fun removedAfterLocalFunction(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    fun change() { items = other }
    change()
    return items.removeAt(0)
}

private fun removedAfterNestedFunction(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    fun outer() {
        fun inner() { items = other }
        inner()
    }
    outer()
    return items.removeAt(0)
}

private fun removedAfterTwoFunctions(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    fun inner(depth: Int) { if (depth == 0) items = other else inner(depth - 1) }
    fun outer() { inner(1) }
    outer()
    return items.removeAt(0)
}

private fun removedInsideLambda(first: MutableList<Int>, other: MutableList<*>): Any? {
    val body = {
        var items: MutableList<*> = first
        fun change() { items = other }
        change()
        items.removeAt(0)
    }
    return body()
}

// Nothing assigns the `items` that these read, so they keep the view of `first`.
private fun removedAfterOtherParameter(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    fun change(items: MutableList<*>): Boolean { var copy = items; copy = other; return copy === items }
    return if (change(other)) items.removeAt(0) else null
}

private fun removedAfterOtherLocal(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    run {
        var items: MutableList<*> = mutableListOf(1)
        fun change() { items = other }
        change()
    }
    return items.removeAt(0)
}

private fun removedAfterReadingFunction(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    fun isOther() = items === other
    return if (isOther()) null else items.removeAt(0)
}

private fun readAfterReadingFunction(source: IRead<String>): Any? {
    var view: IRead<*> = source
    fun isSource() = view === source
    return if (isSource()) view.ReadView() else null
}

// An omitted argument binds the reference ahead of the call, and a reordered one stores it in a local first.
private fun peek(target: ClrRef<MutableList<*>>, skipped: Int = 0, last: Int): MutableList<*> = target.value
private fun peekThrough(target: ClrRef<MutableList<*>>, skipped: Int = 0, last: Int) = peek(target, last = last)
private fun peekInDefault(target: ClrRef<MutableList<*>>, value: MutableList<*> = peek(target, last = 1)) = value
private fun replace(target: ClrRef<MutableList<*>>, skipped: Int = 0, value: MutableList<*>) { target.value = value }
private fun replaceThrough(target: ClrRef<MutableList<*>>, skipped: Int = 0, value: MutableList<*>) = replace(target, value = value)
private fun replaceInDefault(target: ClrRef<MutableList<*>>, value: MutableList<*>, done: Unit = replace(target, value = value)) = done
private fun <T> read(target: ClrRef<IRead<*>>, skipped: Int = 0, result: T): T { target.value; return result }

private fun removedAfterReadingByReference(first: MutableList<Int>, way: Int): Any? {
    var items: MutableList<*> = first
    fun read() = when (way) {
        0 -> peek(byref<MutableList<*>>(items), last = 1)
        1 -> peek(last = 1, target = byref<MutableList<*>>(items))
        2 -> peekThrough(byref<MutableList<*>>(items), last = 1)
        3 -> peekInDefault(byref<MutableList<*>>(items))
        4 -> peekAcrossFiles(byref<MutableList<*>>(items), last = 1)
        else -> peekInline(byref<MutableList<*>>(items)) {}
    }
    return if (read() === first) items.removeAt(0) else null
}

// Each write has a local of its own, so that no other write can make up for a missed one.
private fun removedAfterOmittedArgument(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    fun write() = replace(byref<MutableList<*>>(items), value = other)
    write()
    return items.removeAt(0)
}

private fun removedAfterReorderedArgument(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    fun write() = replace(value = other, target = byref<MutableList<*>>(items))
    write()
    return items.removeAt(0)
}

private fun removedAfterPassedOnReference(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    fun write() = replaceThrough(byref<MutableList<*>>(items), value = other)
    write()
    return items.removeAt(0)
}

private fun removedAfterDefaultArgument(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    fun write() = replaceInDefault(byref<MutableList<*>>(items), other)
    write()
    return items.removeAt(0)
}

private fun readDefault(slot: ClrRef<IRead<*>>, seen: IRead<*> = slot.value) = seen
private fun forwardRead(slot: ClrRef<IRead<*>>) = readDefault(slot)

private fun readAfterReadingByReference(source: IRead<String>): Any? {
    var view: IRead<*> = source
    forwardRead(byref<IRead<*>>(view))
    return if (read(byref<IRead<*>>(view), result = true)) view.ReadView() else null
}

private fun assignedInObject(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    val change = object : () -> Unit { override fun invoke() { items = other } }
    change()
    return items[0]
}

private fun assignedInLoop(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    for (step in 0..1) if (step == 1) items = other
    return items[0]
}

private fun assignedInTry(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    try { items = other } finally { }
    return items[0]
}

private fun assignedInCatch(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    try { error("expected") } catch (expected: IllegalStateException) { items = other }
    return items[0]
}

private fun assignedInFinally(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    try { } finally { items = other }
    return items[0]
}

private fun assign(target: ClrRef<MutableList<*>>, value: MutableList<*>) { target.value = value }

private fun assignedByReference(first: MutableList<Int>, other: MutableList<*>): Any? {
    var items: MutableList<*> = first
    assign(byref<MutableList<*>>(items), other)
    return items[0]
}

private suspend fun assignedAroundSuspension(first: MutableList<Int>, other: MutableList<*>, pause: suspend () -> Unit): String {
    var items: MutableList<*> = first
    val before = items[0]
    pause()
    for (step in 0..1) { if (step == 1) items = other; pause() }
    return "" + before + items[0]
}

class StarProjectedLocalTests {
    private fun rawList(): MutableList<*> = (RawMutableList() as Any) as MutableList<*>

    @TestAttribute
    fun localAssignedInNestedCodeHasNoFixedView() {
        assertEquals(7, assignedInLambda(mutableListOf(8), rawList()))
        assertEquals(7, assignedInInlinedLambda(mutableListOf(8), rawList()))
        assertEquals(7, assignedInObject(mutableListOf(8), rawList()))
    }

    @TestAttribute
    fun localAssignedInALoopOrTryHasNoFixedView() {
        assertEquals(7, assignedInLoop(mutableListOf(8), rawList()))
        assertEquals(7, assignedInTry(mutableListOf(8), rawList()))
        assertEquals(7, assignedInCatch(mutableListOf(8), rawList()))
        assertEquals(7, assignedInFinally(mutableListOf(8), rawList()))
    }

    @TestAttribute
    fun localAssignedByACalleeHasNoFixedView() {
        assertEquals(7, assignedInLocalFunction(mutableListOf(8), rawList()))
        assertEquals("a", removedAfterLocalFunction(mutableListOf(8), mutableListOf("a", "b")))
        assertEquals(7, assignedByReference(mutableListOf(8), rawList()))
        // Only the list that was assigned has several views, so a call through the view of `first` would succeed.
        assertAmbiguous { it.removeAt(0) }
        assertAmbiguous { removedAfterLocalFunction(mutableListOf(8), it) }
        assertAmbiguous { removedAfterNestedFunction(mutableListOf(8), it) }
        assertAmbiguous { removedAfterTwoFunctions(mutableListOf(8), it) }
        assertAmbiguous { removedInsideLambda(mutableListOf(8), it) }
        assertAmbiguous { removedAfterOmittedArgument(mutableListOf(8), it) }
        assertAmbiguous { removedAfterReorderedArgument(mutableListOf(8), it) }
        assertAmbiguous { removedAfterPassedOnReference(mutableListOf(8), it) }
        assertAmbiguous { removedAfterDefaultArgument(mutableListOf(8), it) }
    }

    private fun assertAmbiguous(remove: (MutableList<*>) -> Any?) {
        val native = DualMutableList()
        var rejected = false
        try { remove((native as Any) as MutableList<*>) } catch (expected: IllegalStateException) { rejected = true }
        assertEquals(true, rejected)
        assertEquals(2, native.Count)
    }

    @TestAttribute
    @Suppress("UNCHECKED_CAST")
    fun localThatNoCalleeAssignsKeepsItsView() {
        fun integers() = (DualMutableList() as Any) as MutableList<Int>
        assertEquals(7, removedAfterOtherParameter(integers(), mutableListOf("a")))
        assertEquals(7, removedAfterOtherLocal(integers(), mutableListOf("a")))
        assertEquals(7, removedAfterReadingFunction(integers(), mutableListOf("a")))
        assertEquals("string-view", readAfterReadingFunction(Factory.DualRead().StringView()))
        for (way in 0..5) assertEquals(7, removedAfterReadingByReference(integers(), way))
        assertEquals("string-view", readAfterReadingByReference(Factory.DualRead().StringView()))
    }

    @TestAttribute
    fun localAssignedInASuspendBodyHasNoFixedView() {
        var paused: Continuation<Unit>? = null
        var result: String? = null
        val body: suspend () -> String = {
            assignedAroundSuspension(mutableListOf(8), rawList()) { suspendCoroutine<Unit> { paused = it } }
        }
        body.startCoroutine(object : Continuation<String> {
            override val context = EmptyCoroutineContext
            override fun resumeWith(outcome: Result<String>) { result = outcome.getOrThrow() }
        })
        repeat(3) { paused!!.resume(Unit) }
        assertEquals("87", result)
    }

    @TestAttribute
    fun eachInlinedCopyReadsItsOwnClosedView() {
        val dual = Factory.DualRead()
        val text = inlinedReader(dual.StringView()) { "text " }
        val number = inlinedReader(dual.IntView()) { "number " }
        assertEquals("text string-view", text())
        assertEquals("number 42", number())
    }

    @TestAttribute
    fun inlinedCopyDoesNotReadTheGenericDeclarationsView() {
        val numbers = NetList<Int>()
        numbers.Add(1)
        assertEquals("count 1", genericFirst(numbers) { "count " }())
        assertEquals("count 1", inlinedCounter(numbers) { "count " }())
        assertEquals("count 0", inlinedCounter(NetList<String>()) { "count " }())
    }

    @TestAttribute
    fun inlinedCopyKeepsTheTypeOfItsOwnLocal() {
        assertEquals("items [1, 2]", describe(listOf(1, 2))())
        assertEquals("Hello Ada", inlinedDescription(InlinedName("Ada")) { "Hello" }())
    }

    @TestAttribute
    fun constructorDelegationReadsTheViewsOfItsDefaultArguments() {
        assertEquals("string-view", DelegatedView().result)
        assertEquals("string-view", DerivedView().result)
        assertEquals(42, SelfDelegatedView().result)
    }

    @TestAttribute
    fun reassignedLocalInsideAnIndexHasNoFixedView() {
        val raw = (RawMutableList() as Any) as MutableList<*>
        assertEquals("second", itemAtNestedIndex(mutableListOf("first", "second"), mutableListOf(8), raw, false))
        assertEquals("first", itemAtNestedIndex(mutableListOf("first", "second"), mutableListOf(8), raw, true))
    }

    @TestAttribute
    @Suppress("UNCHECKED_CAST")
    fun eachUseOfADefaultArgumentHasItsOwnView() {
        assertEquals(7, removeFirst((DualMutableList() as Any) as MutableList<Int>))
        assertEquals("a", removeFirst((DualMutableList() as Any) as MutableList<Any?>))
    }
}
