import kotlin.coroutines.Continuation
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.startCoroutine
import scoped.contract.ImportedTag
import scoped.constructor.Base
import scoped.constructor.Holder
import scoped.constructor.Marked
import scoped.constructor.SuspendChild
import scoped.constructor.SuspendParent
import scoped.constructor.Tag

private class Relay<A : Base, B> where B : Base, B : Tag, B : ImportedTag<Int> {
    fun create(marker: Int): Any = Holder<A, B>(marker)
}

private class SuspendImplementation : SuspendChild<String> {
    override suspend fun <R : Any> pick(value: String, extra: Iterable<R>): String =
        "iterable:" + value + ":" + extra.first()

    override suspend fun <R : Any> pick(value: String, extra: Sequence<R>): String =
        "sequence:" + value + ":" + extra.first()
}

fun main() {
    val exact: Any = Holder<Marked<*>, Marked<*>>(42)
    val default: Any = Holder<Marked<*>, Marked<*>>()
    val forwarded = Relay<Marked<*>, Marked<*>>().create(17)
    check(exact.toString() == "42" && default.toString() == "default")
    check(forwarded.toString() == "17")

    val receiver: SuspendParent<String> = SuspendImplementation()
    val checkSlots: suspend () -> Unit = {
        check(receiver.pick("selected", listOf(42)) == "iterable:selected:42")
        check(receiver.pick("selected", sequenceOf(73)) == "sequence:selected:73")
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
