// A suspend lambda returns its own result type, not the return type of the function around it.
package coroutinetests.lambdaresult

import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import dotkt.support.blockOn
import kotlin.reflect.*

private suspend fun <T> within(block: suspend () -> T): T = block()
private suspend fun <T> orNull(block: suspend () -> T): T? = block()
private suspend fun pause(): Int = 1
private class Later<T>(private val block: suspend () -> T) { suspend fun await(): T = block() }
private fun <T> later(block: suspend () -> T): Later<T> = Later(block)
private inline fun <T> around(block: () -> T): T = block()
private inline fun <T> guarded(block: () -> T): T { try { return block() } finally { } }

private class Box<T>(private val value: T?, val sure: T) {
    fun get(): T? = value
    suspend fun load(): T? = value
}
private val text = Box("abc", "abc")
private val number = Box(7, 7)
private val noNumber = Box<Int>(null, 7)
private val nothing = Box<String>(null, "x")

private suspend fun length(): Int = within { text.get() }!!.length
private suspend fun known(names: Map<String, String>, key: String): Boolean = within { names[key] } != null
private suspend fun listed(): List<String?> = listOf(within { text.load() })
private suspend fun labelled(): Boolean = within { if (pause() == 1) return@within text.get(); null } == "abc"
private suspend fun mapped(boxes: List<Box<String>>): List<String?> = boxes.map { within { it.get() } }
private suspend fun wide(): Long = within { number.get() }!! + 1L
private suspend fun unit() { check(within { number.get() } == 7) }
private val Box<String>.size: Int get() = blockOn { get() }!!.length
private class Holder { val length: Int; init { val found = blockOn { text.get() }; length = found!!.length } }

private suspend fun nested(): Int = within { val inner = within { text.get() }; pause(); inner!!.length }
private suspend fun directlyNested(): Int = within { within { text.get() } }!!.length
private suspend fun ordinaryInside(): Int { val read = { text.get() }; return within { val f = { number.get() }; f() }!! + read()!!.length }
private fun suspendInOrdinary(): Int { val f: () -> Boolean = { blockOn { text.get() } == "abc" }; return if (f()) 1 else 0 }
private fun localFunction(): Int {
    fun read(): Boolean = blockOn { text.get() } == "abc"
    return if (read()) 1 else 0
}
private suspend fun localSuspendFunction(): Int {
    suspend fun read(): Boolean = within { number.get() } == 7
    return if (read()) 1 else 0
}

private suspend fun inlined(): String { val a = around { within { number.get() } }; val b = guarded { within { number.get() } }; return "$a $b" }
private suspend fun returnFromTry(): String = "" + within { guarded { pause() } } + within { guarded { number.sure } }

private suspend fun absentNumber(): Boolean = within { noNumber.get() } == null
private suspend fun absentText(): Int = within { nothing.get() }?.length ?: -1
private suspend fun absentUnit(): Int = if (within { Box<Unit>(null, Unit).get() } == null) 1 else 0

private suspend fun <T> inGeneric(box: Box<T>): List<T?> { check(within { text.get() } == "abc"); return listOf(within { box.get() }) }
private class Pairs<A, B>(val a: Box<A>, val b: Box<B>) {
    var seen: A? = null
    suspend fun second(): B { seen = within { within { a.get() } }; return b.sure }
    suspend fun <C> swap(c: Box<C>): Map<B?, C?> { val swapped = within { mapOf(b.get() to c.get()) }; seen = within { a.get() }; return swapped }
    // C has independent native representations; the captured Pairs frame does not.
    suspend fun <C> transfer(to: System.Collections.Generic.Queue<C?>, from: System.Collections.Generic.Queue<C>): C? {
        seen = within { a.get() }
        return within { to.Enqueue(from.Dequeue()); to.Dequeue() }
    }
}

private suspend inline fun <T> relay(crossinline block: suspend () -> T): T = within { block() }
private class Host<A> {
    suspend fun <U, V> read(box: Box<U>, unused: Box<V>): String { val found = relay { box.get() }; return found.toString() + unused.sure }
    suspend fun <U, V> load(unused: Box<U>, box: Box<V>): Boolean { val found = relay { box.load() }; return found == box.sure && unused.sure != null }
}
private suspend fun <X, Y> relayed(x: X?, y: Y?): Int { val all = relay { arrayListOf<Y?>(y) }; val first = relay { all[0] }; return if (first == y && x != null) all.size else -1 }

private suspend fun sameNames(): String {
    val name = "outer"
    val inner = within { val name = number.get(); pause(); name }
    val again: String = name
    val later = within { val value: Int? = noNumber.get(); value }
    val value: String? = text.get()
    return "$inner $again ${name.length} $later $value ${value!!.length}"
}

private class Slot<T>(val data: T)
private val sequence = Slot<CharSequence>("hello")
private suspend fun <T> stored(block: suspend () -> T): Int { val value: T = block(); return if (value == null) 0 else 1 }

private class Sized(val size: Int, var count: Int)
private fun <T> asAny(block: suspend () -> T): Any? = blockOn(block)
private fun inferredSelector(): (Sized) -> Int = blockOn { Sized::size }
private suspend fun suspendedSelector(item: Sized): () -> Int = within { pause(); item::size }
private fun callOr(size: KProperty1<Sized, Int>?): Int = blockOn<((Sized) -> Int)?> { size }?.invoke(Sized(4, 0)) ?: -1
private fun callBoundOr(size: KProperty0<Int>?): Int = blockOn<(() -> Int)?> { size }?.invoke() ?: -1
private fun chosenIsNull(on: Boolean): Boolean = blockOn<((Sized) -> Int)?> { if (on) Sized::size else null } == null
private fun isProperty(): Boolean = asAny<(Sized) -> Int> { Sized::size } is KProperty<*>
private fun isMutableProperty(): Boolean = asAny<() -> Int> { Sized(1, 2)::count } is KMutableProperty<*>
private fun isSame(): Boolean { val size = Sized::size; return size === asAny<(Sized) -> Int> { size } }
private fun isEqual(): Boolean { val count = Sized(1, 2)::count; return count == asAny<() -> Int> { count } }

class SuspendLambdaResultTests {
    @TestAttribute
    fun aGenericResultKeepsItsTypeInAFunctionOfAnotherType() {
        assertEquals(3, blockOn { length() })
        assertEquals(true, blockOn { known(mapOf("a" to "x"), "a") })
        assertEquals(false, blockOn { known(mapOf("a" to "x"), "b") })
        assertEquals("abc", blockOn { listed() }[0])
        assertEquals(true, blockOn { labelled() })
        assertEquals("abc", blockOn { mapped(listOf(text)) }[0])
        assertEquals(8L, blockOn { wide() })
        blockOn { unit() }
        assertEquals(3, text.size)
        assertEquals(3, Holder().length)
    }

    @TestAttribute
    fun nestedCallablesReturnTheirOwnResult() {
        assertEquals(3, blockOn { nested() })
        assertEquals(3, blockOn { directlyNested() })
        assertEquals(10, blockOn { ordinaryInside() })
        assertEquals(1, suspendInOrdinary())
        assertEquals(1, localFunction())
        assertEquals(1, blockOn { localSuspendFunction() })
        assertEquals("7 7", blockOn { inlined() })
        assertEquals("17", blockOn { returnFromTry() })
    }

    @TestAttribute
    fun storedAndOptionalResultsAreNotConverted() {
        val length: suspend () -> Int = { later { text.get() }.await()!!.length }
        assertEquals(3, blockOn(length))
        val timeout: suspend () -> Boolean = { orNull { number.get() } == 7 }
        assertEquals(true, blockOn(timeout))
        assertEquals(true, blockOn { absentNumber() })
        assertEquals(-1, blockOn { absentText() })
        assertEquals(1, blockOn { absentUnit() })
    }

    @TestAttribute
    fun genericFunctionsKeepTheirTypeParameters() {
        assertEquals("abc", blockOn { inGeneric(text) }[0])
        assertEquals(7, blockOn { inGeneric(number) }[0])
        assertEquals(null, blockOn { inGeneric(noNumber) }[0])
        val pairs = Pairs(text, number)
        assertEquals(7, blockOn { pairs.second() })
        assertEquals("abc", pairs.seen)
        assertEquals(null, blockOn { pairs.swap(noNumber) }[7])
        assertEquals("abc", blockOn { Pairs(noNumber, number).swap(text) }[7])
        val queue = System.Collections.Generic.Queue<String>()
        queue.Enqueue("moved")
        assertEquals("moved", blockOn { pairs.transfer(System.Collections.Generic.Queue<String?>(), queue) })
    }

    @TestAttribute
    fun aRelayedResultIgnoresTheOtherTypeParameters() {
        assertEquals("abc7", blockOn { Host<Int>().read(text, number) })
        assertEquals("7abc", blockOn { Host<String>().read(number, text) })
        assertEquals(true, blockOn { Host<Int>().load(number, text) })
        assertEquals(1, blockOn { relayed("x", 1) })
        assertEquals(1, blockOn { relayed(1, "x") })
    }

    // A string is a CharSequence here without a wrapper, whatever the function around the lambda returns.
    @TestAttribute
    fun aCharSequenceResultIsStoredAsItIs() {
        assertEquals(1, blockOn { stored<CharSequence> { sequence.data } })
        assertEquals(1, blockOn { stored<Array<CharSequence>> { arrayOf("a") } })
    }

    @TestAttribute
    fun localsOfTheLambdaStayInTheLambda() = assertEquals("7 outer 5 null abc 3", blockOn { sameNames() })

    @TestAttribute
    fun aMissingPropertyReferenceStaysNull() {
        assertEquals(-1, callOr(null))
        assertEquals(4, callOr(Sized::size))
        assertEquals(-1, callBoundOr(null))
        assertEquals(7, callBoundOr(Sized(7, 0)::size))
        assertEquals(true, chosenIsNull(false))
        assertEquals(false, chosenIsNull(true))
    }

    @TestAttribute
    fun aPropertyReferenceStaysTheSameReference() {
        assertEquals(3, inferredSelector()(Sized(3, 0)))
        assertEquals(4, blockOn { suspendedSelector(Sized(4, 0)) }())
        assertEquals(true, isProperty())
        assertEquals(true, isMutableProperty())
        assertEquals(true, isSame())
        assertEquals(true, isEqual())
    }
}
