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
import scope.library.KotlinRestrictedReceiver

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
private suspend fun InheritedKotlinRestrictedReceiver.restrictedDefault(value: Int = 48): Int = value

private fun <T : KotlinRestrictedReceiver> restrictedBound(): suspend T.() -> Int = { 50 }

private inline fun <T> deferRestricted(
    receiver: T, crossinline action: suspend T.() -> Int,
): suspend () -> Int = { receiver.action() }

private inline fun keepRestricted(noinline action: suspend RestrictedReceiver.() -> Int): suspend RestrictedReceiver.() -> Int =
    action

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
    checkRestricted(InheritedRestrictedReceiver(), 49) { this.await() }
    val receiver = InheritedKotlinRestrictedReceiver()
    checkRestricted(receiver, 47) { restrictedValue() }
    check(runWithContext(receiver, ScopeMarker, restrictedBound()) == 50)

    val bound: suspend () -> Int = receiver::restrictedValue
    val boundAdapter: suspend () -> Int = receiver::restrictedDefault
    val unbound: suspend InheritedKotlinRestrictedReceiver.() -> Int = InheritedKotlinRestrictedReceiver::restrictedValue
    val unboundAdapter: suspend InheritedKotlinRestrictedReceiver.() -> Int = InheritedKotlinRestrictedReceiver::restrictedDefault
    val ordinary: suspend (RestrictedReceiver) -> Int = { readSuspendScope() }
    check(runWithContext(Unit, ScopeMarker) { bound() } == 47)
    check(runWithContext(Unit, ScopeMarker) { boundAdapter() } == 48)
    check(runWithContext(receiver, ScopeMarker, unbound) == 47)
    check(runWithContext(receiver, ScopeMarker, unboundAdapter) == 48)
    check(runWithContext(RestrictedReceiver(), ScopeMarker, ordinary) == 42)
    val deferred = deferRestricted(RestrictedReceiver()) { 51 }
    check(runWithContext(Unit, ScopeMarker) { deferred() } == 51)
    checkRestricted(RestrictedReceiver(), 52, keepRestricted { 52 })
    check(runWithContext(KotlinNamesakeSuspendReceiver(), ScopeMarker) { readSuspendScope() + 6 } == 48)
}
