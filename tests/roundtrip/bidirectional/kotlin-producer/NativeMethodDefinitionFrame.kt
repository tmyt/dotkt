import BidirectionalInterop.StarMethodOwner
import kotlin.coroutines.resume
import kotlin.coroutines.suspendCoroutine

// The selected CLR method's own generic parameter must survive rebinding
// the enclosing Kotlin function's generic parameters into its state machine.
suspend fun <T> projectAcrossSuspension(receiver: Any, captured: T): String {
    suspendCoroutine<Unit> { it.resume(Unit) }
    val result = (receiver as StarMethodOwner<*>).Echo("exact")
    check(captured != null)
    return result
}
