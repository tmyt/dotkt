package scope.friendowner

import kotlin.clr.ClrEvent
import kotlin.clr.ClrField
import kotlin.clr.clrEvent

internal class HiddenOwner(val value: Int) {
    @ClrField var field = value
    val changed: ClrEvent<System.Action> by clrEvent()
    fun read() = value
    fun fire() { changed() }
    class Nested(val value: Int)
    companion object { fun readCompanion() = 42 }
}

internal fun makeHiddenOwner() = HiddenOwner(42)

internal object HiddenObject { fun read() = 42 }

interface LeftCall { fun joinedRead(): Int }
interface RightCall { fun joinedRead(): Int }
internal interface JoinedCall : LeftCall, RightCall
private class JoinedImplementation : JoinedCall { override fun joinedRead() = 42 }
internal fun makeJoinedCall(): JoinedCall = JoinedImplementation()

class PublicOwner(val value: Int)
