import callableScope.fromA
import callableScope.fromB
import callableScope.GenericTwin
import callableScope.StaticTwin
import callableScope.representationA
import callableScope.representationB
import kotlin.coroutines.Continuation
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.startCoroutine

fun main() {
    check(fromA { it + 1 } == 23)
    check(fromB { it + 1 } == 45)
    check(representationA() == 63)
    check(representationB() == 123)
    check(GenericTwin.companionValue() == 31)
    check(StaticTwin.staticValue() == 32)
    val selected: suspend (Int) -> Int = GenericTwin.Companion::companionSuspended
    val invoke: suspend () -> Int = { selected(2) }
    var completed: Int? = null
    invoke.startCoroutine(object : Continuation<Int> {
        override val context = EmptyCoroutineContext
        override fun resumeWith(result: Result<Int>) { completed = result.getOrThrow() }
    })
    check(completed == 33)
}
