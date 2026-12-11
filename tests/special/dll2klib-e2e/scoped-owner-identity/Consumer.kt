package scoped.owner

import kotlin.coroutines.Continuation
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.startCoroutine

// A consumer declaration with the FQN of a referenced class: its uses name this declaration.
class Twin {
    fun who(): String = "consumer-twin"
}

class Derived : Base() {
    override fun origin(): String = "derived:" + super.origin()
}

class Wrapper<T>(val item: T)

private fun runSuspended(invoke: suspend () -> String): String {
    var completed: String? = null
    invoke.startCoroutine(object : Continuation<String> {
        override val context = EmptyCoroutineContext
        override fun resumeWith(result: Result<String>) { completed = result.getOrThrow() }
    })
    return checkNotNull(completed)
}

fun main() {
    val item = Item()
    check(item.call() == "selected-call")
    check(item.field == 41)
    check(item.property == "selected-property")
    check(item.origin() == "selected-item")
    check(Derived().origin() == "derived:selected-base")
    val wrapped = Wrapper(item)
    check(wrapped.item.call() == "selected-call")
    val star: Holder<*> = holderOf(item)
    check(star.describe() == "selected-holder")
    check((star.value as Item).call() == "selected-call")
    check(Item.make().call() == "selected-call")
    check(Item.label == "selected-companion")
    check(runSuspended { item.suspended() } == "selected-suspend")
    check(Box().size() == 1)
    check(Twin().who() == "consumer-twin")
    check(selectedTwin() == "selected-twin")
    println("scoped owner identity: OK")
}
