package scope.consumer

import ScopeCase.ForeignSuspendReceiver
import ScopeCase.InheritedRestrictedReceiver
import ScopeCase.RestrictedReceiver
import ScopeCase.SuspendReceiver
import kotlin.coroutines.AbstractCoroutineContextElement
import kotlin.coroutines.Continuation
import kotlin.coroutines.CoroutineContext
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.KotlinNamesakeSuspendReceiver
import kotlin.coroutines.coroutineContext
import kotlin.coroutines.startCoroutine
import scope.library.InheritedKotlinRestrictedReceiver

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

suspend fun readSuspendScope(): Int = if (coroutineContext[ScopeMarker.Key] === ScopeMarker) 42 else -1

private suspend fun InheritedKotlinRestrictedReceiver.restrictedValue(): Int = 47

private fun <T> checkRestricted(receiver: T, expected: Int, action: suspend T.() -> Int) {
    check(runWithContext(receiver, EmptyCoroutineContext, action) == expected)
    val failure = runCatching { runWithContext(receiver, ScopeMarker, action) }.exceptionOrNull()
    check(failure is IllegalArgumentException)
}

internal fun verifySuspendReceiverScope() {
    check(runWithContext(SuspendReceiver(), ScopeMarker) { readSuspendScope() } == 42)
    check(runWithContext(ForeignSuspendReceiver(), ScopeMarker) { readSuspendScope() + 2 } == 44)
    check(sequence { yield(43) }.single() == 43)
    checkRestricted(RestrictedReceiver(), 45) { 45 }
    checkRestricted(InheritedRestrictedReceiver(), 46) { 46 }
    checkRestricted(InheritedKotlinRestrictedReceiver(), 47, InheritedKotlinRestrictedReceiver::restrictedValue)
    check(runWithContext(KotlinNamesakeSuspendReceiver(), ScopeMarker) { readSuspendScope() + 6 } == 48)
}
