import ScopedComparison.OrderValue
import ScopedComparison.compareTo
import kotlin.clr.clrEvent
import kotlin.coroutines.Continuation
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.startCoroutine
import scoped.contract.ImportedTag
import scoped.constructor.Base
import scoped.constructor.CovariantSuspendContract
import scoped.constructor.DefaultChoice
import scoped.constructor.EventBase
import scoped.constructor.EventMiddle
import scoped.constructor.Holder
import scoped.constructor.Marked
import scoped.constructor.SelectedLabel
import scoped.constructor.SuspendBase
import scoped.constructor.SuspendChild
import scoped.constructor.SuspendDefaultContract
import scoped.constructor.SuspendDerived
import scoped.constructor.SuspendParent
import scoped.constructor.SuspendResult
import scoped.constructor.Tag

@SelectedLabel("explicit")
private class Relay<A : Base, B> where B : Base, B : Tag, B : ImportedTag<Int> {
    fun create(marker: Int): Any = Holder<A, B>(marker)
}

private class SuspendImplementation : SuspendDerived<String>(), SuspendChild<String> {
    override suspend fun <R : Any> pick(value: String, extra: Iterable<R>): String =
        "iterable:" + value + ":" + extra.first()

    override suspend fun <R : Any> pick(value: String, extra: Sequence<R>): String =
        "sequence:" + value + ":" + extra.first()
}

private interface SuspendDefault : SuspendDefaultContract {
    override suspend fun answer(): Int = 42
}

private class SuspendDefaultImplementation : SuspendDefault

private class RefinedSuspendResult(value: String) : SuspendResult(value)

@SelectedLabel
private class DerivedChoice : DefaultChoice<Int>(3)

private class CovariantSuspendImplementation : CovariantSuspendContract {
    override suspend fun compute(extra: Iterable<Int>): RefinedSuspendResult =
        RefinedSuspendResult("iterable:" + extra.first())

    override suspend fun compute(extra: Sequence<Int>): RefinedSuspendResult =
        RefinedSuspendResult("sequence:" + extra.first())
}

private class EventImplementation : EventMiddle<String>() {
    override val Changed by clrEvent()
}

fun main() {
    val exact: Any = Holder<Marked<*>, Marked<*>>(42)
    val default: Any = Holder<Marked<*>, Marked<*>>()
    val forwarded = Relay<Marked<*>, Marked<*>>().create(17)
    check(exact.toString() == "42" && default.toString() == "default")
    check(forwarded.toString() == "17")
    check(DefaultChoice(1).label == "selected:1")
    check(DefaultChoice(2, "explicit").label == "explicit")
    check(DerivedChoice().label == "selected:3")

    val operand = OrderValue.EmptyOperand()
    check(OrderValue(-1) < operand)
    check(OrderValue(1) > operand)

    val publisher: EventBase<Int, String> = EventImplementation()
    var received = ""
    val subscription = publisher.Changed.subscribe { received += it }
    publisher.fireFromBase("selected")
    check(received == "selected")
    subscription.close()
    publisher.fireFromBase("unexpected")
    check(received == "selected")

    val implementation = SuspendImplementation()
    val fromInterface: SuspendParent<String> = implementation
    val fromBase: SuspendBase<String> = implementation
    val checkSlots: suspend () -> Unit = {
        check(fromInterface.pick("interface", listOf(42)) == "iterable:interface:42")
        check(fromInterface.pick("interface", sequenceOf(73)) == "sequence:interface:73")
        check(fromBase.pick("base", listOf(42)) == "iterable:base:42")
        check(fromBase.pick("base", sequenceOf(73)) == "sequence:base:73")
        val default: SuspendDefaultContract = SuspendDefaultImplementation()
        check(default.answer() == 42)
        val covariant: CovariantSuspendContract = CovariantSuspendImplementation()
        check(covariant.compute(listOf(42)).value == "iterable:42")
        check(covariant.compute(sequenceOf(73)).value == "sequence:73")
    }
    var completed = false
    checkSlots.startCoroutine(object : Continuation<Unit> {
        override val context = EmptyCoroutineContext
        override fun resumeWith(result: Result<Unit>) {
            result.getOrThrow()
            completed = true
        }
    })
    check(completed)
}
