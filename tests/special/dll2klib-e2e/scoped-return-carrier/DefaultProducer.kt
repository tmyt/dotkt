import System.Threading.Thread
import System.Threading.ThreadStart
import kotlin.coroutines.intrinsics.COROUTINE_SUSPENDED
import kotlin.coroutines.intrinsics.suspendCoroutineUninterceptedOrReturn
import kotlin.coroutines.resume

class String(val number: Int)

suspend fun producerText(): String = suspendCoroutineUninterceptedOrReturn { continuation ->
    Thread(ThreadStart { continuation.resume(String(37)) }).Start()
    COROUTINE_SUSPENDED
}

suspend fun producerUnit(): Unit = suspendCoroutineUninterceptedOrReturn { continuation ->
    Thread(ThreadStart { continuation.resume(Unit) }).Start()
    COROUTINE_SUSPENDED
}
