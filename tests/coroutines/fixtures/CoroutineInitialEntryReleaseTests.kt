import NUnit.Framework.TestAttribute
import CallbackAwaitable.Callback
import kotlin.coroutines.Continuation
import kotlin.coroutines.intrinsics.COROUTINE_SUSPENDED
import kotlin.coroutines.intrinsics.startCoroutineUninterceptedOrReturn
import kotlin.coroutines.resume
import kotlin.coroutines.suspendCoroutine

private class InitialEntryCompletion(
    override val context: ContextInterceptionAwaitCountingInterceptor
) : Continuation<Any?> {
    var calls = 0
    var releasesAtCompletion = 0
    var value: Any? = null

    override fun resumeWith(result: Result<Any?>) {
        releasesAtCompletion = context.releases
        calls++
        value = result.getOrThrow()
    }
}

private suspend fun synchronousNamedInitialEntry(value: Any?, failure: Throwable?): Any? {
    val resumed = suspendCoroutine<Any?> { it.resume(value) }
    if (failure != null) throw failure
    return resumed
}

class CoroutineInitialEntryReleaseTests {
    private fun checkDirectEntry(value: Any?, failure: Throwable?, start: (Continuation<Any?>) -> Any?) {
        val interceptor = ContextInterceptionAwaitCountingInterceptor()
        val completion = InitialEntryCompletion(interceptor)
        val result = runCatching { start(completion) }
        check(result.isSuccess == (failure == null))
        check(result.getOrNull() === value)
        check(result.exceptionOrNull() === failure)
        check(completion.calls == 0)
        check(interceptor.interceptions == 1)
        check(interceptor.releases == 1)
    }

    @TestAttribute
    fun namedEntryReleasesOnDirectReturnAndThrow() {
        val exception = IllegalStateException("named entry")
        val returningNull: suspend () -> Any? = { synchronousNamedInitialEntry(null, null) }
        val returningThrowable: suspend () -> Any? = { synchronousNamedInitialEntry(exception, null) }
        val throwing: suspend () -> Any? = { synchronousNamedInitialEntry(null, exception) }
        checkDirectEntry(null, null) { returningNull.startCoroutineUninterceptedOrReturn(it) }
        checkDirectEntry(exception, null) { returningThrowable.startCoroutineUninterceptedOrReturn(it) }
        checkDirectEntry(null, exception) { throwing.startCoroutineUninterceptedOrReturn(it) }
    }

    @TestAttribute
    fun suspendValueEntriesReleaseForEveryKickoffArity() {
        val exception = IllegalStateException("lambda entry")
        val zero: suspend () -> Any? = { suspendCoroutine { it.resume(null) } }
        val one: suspend String.() -> Any? = {
            check(this == "receiver")
            suspendCoroutine { throw exception }
        }
        val two: suspend (Int, Any?) -> Any? = { number, value ->
            check(number == 42)
            suspendCoroutine { it.resume(value) }
        }
        val callTwo: suspend () -> Any? = { two(42, exception) }
        checkDirectEntry(null, null) { zero.startCoroutineUninterceptedOrReturn(it) }
        checkDirectEntry(null, exception) { one.startCoroutineUninterceptedOrReturn("receiver", it) }
        checkDirectEntry(exception, null) { callTwo.startCoroutineUninterceptedOrReturn(it) }
    }

    @TestAttribute
    fun suspendedInitialEntryReleasesOnlyAfterResumption() {
        val interceptor = ContextInterceptionAwaitCountingInterceptor()
        val completion = InitialEntryCompletion(interceptor)
        var pending: Continuation<Any?>? = null
        val block: suspend () -> Any? = { suspendCoroutine { pending = it } }
        check(block.startCoroutineUninterceptedOrReturn(completion) === COROUTINE_SUSPENDED)
        check(interceptor.interceptions == 1)
        check(interceptor.releases == 0 && completion.calls == 0)

        val value = Any()
        pending!!.resume(value)
        check(completion.calls == 1 && completion.value === value)
        check(interceptor.releases == 1 && completion.releasesAtCompletion == 1)
    }

    @TestAttribute
    fun reentrantInitialCompletionReleasesOnlyOnce() {
        val value = Any()
        val block: suspend () -> Any? = {
            Callback { resume -> resume() }.await()
            value
        }
        for (failure in listOf(null, IllegalStateException("interceptor release"))) {
            val interceptor = ContextInterceptionAwaitCountingInterceptor(failure)
            val completion = InitialEntryCompletion(interceptor)
            val result = runCatching { block.startCoroutineUninterceptedOrReturn(completion) }
            check(interceptor.interceptions == 1)
            check(interceptor.releases == 1) { "Release callbacks: ${interceptor.releases}" }
            if (failure == null) {
                check(result.getOrThrow() === COROUTINE_SUSPENDED)
                check(completion.calls == 1 && completion.value === value && completion.releasesAtCompletion == 1)
            } else {
                check(result.exceptionOrNull() === failure)
                check(completion.calls == 0)
            }
        }
    }
}
