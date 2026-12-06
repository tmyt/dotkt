package scope.consumer

import ScopeCase.SuspendReceiver
import kotlin.coroutines.AbstractCoroutineContextElement
import kotlin.coroutines.Continuation
import kotlin.coroutines.CoroutineContext
import kotlin.coroutines.startCoroutine

private object ScopeMarker : AbstractCoroutineContextElement(Key) {
    object Key : CoroutineContext.Key<ScopeMarker>
}

internal fun verifySuspendReceiverScope() {
    val action: suspend SuspendReceiver.() -> Int = { 42 }
    var answer = 0
    action.startCoroutine(SuspendReceiver(), object : Continuation<Int> {
        override val context: CoroutineContext = ScopeMarker
        override fun resumeWith(result: Result<Int>) { answer = result.getOrThrow() }
    })
    check(answer == 42)
    check(sequence { yield(43) }.single() == 43)
}
