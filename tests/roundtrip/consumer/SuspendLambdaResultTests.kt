package roundtriptests.lambdaresult

import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import kotlin.coroutines.*

private fun <T> complete(block: suspend () -> T): T {
    var result: Result<T>? = null
    block.startCoroutine(Continuation(EmptyCoroutineContext) { result = it })
    return result!!.getOrThrow()
}
private val text = ResultBox("abc")
private suspend fun length(): Int = resultWithin { text.get() }!!.length
private suspend fun loaded(): Boolean = resultWithin { text.load() } == "abc"
private suspend fun optional(): String = "n " + resultOrNull { ResultBox(7).get() }
private suspend fun returned(): String = "n " + resultWithin { resultGuarded { 1 } }
private suspend fun crossed(): Boolean = resultLength { text.get() } == 3
private inline fun finish(slot: ResultSlot, crossinline ready: () -> Boolean) {
    ready()
    slot.value = Unit
}
private suspend inline fun poll(crossinline ready: () -> Boolean) {
    while (ready()) withResultSlot { finish(it, ready) }
}
private suspend fun forwarded(): Int {
    var n = 0
    poll { n++ < 3 }
    return n
}
private suspend fun <T> generic(box: ResultBox<T>): List<T?> = listOf(resultWithin { box.get() })

class SuspendLambdaResultTests {
    @TestAttribute
    fun aLambdaForAnImportedFunctionReturnsItsOwnResult() {
        assertEquals(3, complete { length() })
        assertEquals(true, complete { loaded() })
        assertEquals("n 7", complete { optional() })
        assertEquals("n 1", complete { returned() })
        assertEquals(true, complete { crossed() })
        assertEquals(5, complete { forwarded() })
        assertEquals("abc", complete { generic(text) }[0])
    }
}
