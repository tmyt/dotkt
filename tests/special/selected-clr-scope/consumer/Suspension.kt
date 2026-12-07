package scope.consumer

import ScopeCase.ForeignSuspendReceiver
import ScopeCase.RestrictedReceiver
import ScopeCase.SuspendReceiver
import kotlin.coroutines.AbstractCoroutineContextElement
import kotlin.coroutines.Continuation
import kotlin.coroutines.CoroutineContext
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.startCoroutine

private object ScopeMarker : AbstractCoroutineContextElement(Key) {
    object Key : CoroutineContext.Key<ScopeMarker>
}

private fun <T> runWithContext(receiver: T, completionContext: CoroutineContext, action: suspend T.() -> Int): Int {
    var answer = 0
    action.startCoroutine(receiver, object : Continuation<Int> {
        override val context: CoroutineContext = completionContext
        override fun resumeWith(result: Result<Int>) { answer = result.getOrThrow() }
    })
    return answer
}

internal fun verifySuspendReceiverScope() {
    check(runWithContext(SuspendReceiver(), ScopeMarker) { 42 } == 42)
    check(runWithContext(ForeignSuspendReceiver(), ScopeMarker) { 44 } == 44)
    check(sequence { yield(43) }.single() == 43)
    check(runWithContext(RestrictedReceiver(), EmptyCoroutineContext) { 45 } == 45)
}
