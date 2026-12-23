// A coroutine can be resumed on another thread before the thread that suspended it has left the state machine. Neither
// thread may change whether the other one runs a finally. The handoff below forces that overlap at every suspension.
import CallbackAwaitable.Callback
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import NUnit.Framework.Legacy.ClassicAssert.IsTrue as assertTrue
import System.Threading.ManualResetEventSlim
import System.Threading.ThreadPool
import kotlin.coroutines.Continuation
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.intrinsics.COROUTINE_SUSPENDED
import kotlin.coroutines.intrinsics.suspendCoroutineUninterceptedOrReturn
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException
import kotlin.coroutines.startCoroutine

private class Handoff {
    private var passed = ManualResetEventSlim(false)
    private var left = ManualResetEventSlim(false)
    val trace = mutableListOf<String>()

    // Runs on the suspending thread, which stays here until the resumed thread is past the suspension point.
    fun resumeElsewhere(resume: () -> Unit) {
        val mine = ManualResetEventSlim(false)
        passed = mine
        left = ManualResetEventSlim(false)
        ThreadPool.QueueUserWorkItem({ _ -> resume(); suspendingThreadLeft() })
        assertTrue(mine.Wait(10000))
    }

    // Runs on the resumed thread, which stays here until the suspending thread has left the state machine.
    fun passSuspension(step: String) {
        passed.Set()
        assertTrue(left.Wait(10000))
        trace.add(step)
    }

    fun suspendingThreadLeft() { left.Set() }

    suspend fun suspendHere() {
        suspendCoroutineUninterceptedOrReturn<Unit> { c -> resumeElsewhere { c.resume(Unit) }; COROUTINE_SUSPENDED }
    }

    suspend fun failHere() {
        suspendCoroutineUninterceptedOrReturn<Unit> { c ->
            resumeElsewhere { c.resumeWithException(IllegalStateException("resumed")) }
            COROUTINE_SUSPENDED
        }
    }
}

private fun handoffTrace(body: suspend (Handoff) -> Unit): String {
    val handoff = Handoff()
    val done = ManualResetEventSlim(false)
    var failure: Throwable? = null
    val work: suspend () -> Unit = { body(handoff) }
    work.startCoroutine(Continuation(EmptyCoroutineContext) { failure = it.exceptionOrNull(); done.Set() })
    handoff.suspendingThreadLeft()
    assertTrue(done.Wait(10000))
    failure?.let { throw it }
    return handoff.trace.joinToString(",")
}

private suspend fun handoffDirect(handoff: Handoff) {
    try {
        suspendCoroutineUninterceptedOrReturn<Unit> { c -> handoff.resumeElsewhere { c.resume(Unit) }; COROUTINE_SUSPENDED }
        handoff.passSuspension("body")
    } finally { handoff.trace.add("finally") }
}

private suspend fun handoffLoop(handoff: Handoff) {
    for (i in 0..1) {
        if (i == 1) {
            handoff.passSuspension("next")
            break
        }
        suspendCoroutineUninterceptedOrReturn<Unit> { c ->
            handoff.resumeElsewhere { c.resume(Unit) }
            handoff.trace.add("captured:$i")
            COROUTINE_SUSPENDED
        }
    }
}

class SuspendFinallyHandoffTests {
    @TestAttribute
    fun handoffPreservesCapturedValuesAndRunsFinallyOnce() {
        assertEquals("captured:0,next", handoffTrace { handoffLoop(it) })
        assertEquals("body,finally", handoffTrace { handoffDirect(it) })
        assertEquals("body,finally", handoffTrace {
            try { it.suspendHere(); it.passSuspension("body") } finally { it.trace.add("finally") }
        })
        assertEquals("body,finally", handoffTrace { handoff ->
            try {
                Callback { continuation -> handoff.resumeElsewhere { continuation() } }.await()
                handoff.passSuspension("body")
            } finally { handoff.trace.add("finally") }
        })
    }

    @TestAttribute
    fun nestedAndRepeatedRegionsRunEveryFinallyOnce() {
        assertEquals("a,inner,b,outer", handoffTrace {
            try {
                try { it.suspendHere(); it.passSuspension("a") } finally { it.trace.add("inner") }
                it.suspendHere()
                it.passSuspension("b")
            } finally { it.trace.add("outer") }
        })
        assertEquals("0,f,1,f,2,f", handoffTrace {
            for (index in 0 until 3) {
                try { it.suspendHere(); it.passSuspension("$index") } finally { it.trace.add("f") }
            }
        })
    }

    @TestAttribute
    fun suspendingHandlerAndCleanupKeepTheOuterFinally() {
        assertEquals("body,catch,cleanup,outer", handoffTrace {
            try {
                try {
                    it.suspendHere()
                    it.passSuspension("body")
                    throw IllegalStateException("body")
                } catch (_: IllegalStateException) {
                    it.suspendHere()
                    it.passSuspension("catch")
                } finally {
                    it.suspendHere()
                    it.passSuspension("cleanup")
                }
            } finally { it.trace.add("outer") }
        })
    }

    @TestAttribute
    fun failuresAroundASuspensionRunFinallyOnce() {
        assertEquals("inner,catch,outer", handoffTrace {
            try {
                try { it.failHere() } finally { it.trace.add("inner") }
            } catch (_: IllegalStateException) {
                it.passSuspension("catch")
            } finally { it.trace.add("outer") }
        })
        // The block fails before anything can resume the coroutine.
        assertEquals("inner,catch", handoffTrace {
            try {
                try { suspendCoroutineUninterceptedOrReturn<Unit> { throw IllegalStateException("block") } }
                finally { it.trace.add("inner") }
            } catch (_: IllegalStateException) { it.trace.add("catch") }
        })
    }
}
