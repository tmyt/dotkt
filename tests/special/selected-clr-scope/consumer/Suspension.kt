package scope.consumer

import ScopeCase.ForeignSuspendReceiver
import ScopeCase.SuspendReceiver
import kotlin.coroutines.AbstractCoroutineContextElement
import kotlin.coroutines.Continuation
import kotlin.coroutines.CoroutineContext
import kotlin.coroutines.startCoroutine

private object ScopeMarker : AbstractCoroutineContextElement(Key) {
    object Key : CoroutineContext.Key<ScopeMarker>
}

private fun <T> withScopeMarker(receiver: T, action: suspend T.() -> Int): Int {
    var answer = 0
    action.startCoroutine(receiver, object : Continuation<Int> {
        override val context: CoroutineContext = ScopeMarker
        override fun resumeWith(result: Result<Int>) { answer = result.getOrThrow() }
    })
    return answer
}

internal fun verifySuspendReceiverScope() {
    check(withScopeMarker(SuspendReceiver()) { 42 } == 42)
    check(withScopeMarker(ForeignSuspendReceiver()) { 44 } == 44)
    check(sequence { yield(43) }.single() == 43)
}
