import abi.baseline.*
import kotlin.coroutines.*

private fun escape(): Int {
    // This only compiles if the imported transform is still inline.
    transform { return encode(it, 4) }
    error("non-local return was not taken")
}

fun main() {
    println("inline=${transform { it * 2 }}")
    println("non-local=${escape()}")
    val combine = object : Combine {
        override fun mix(left: Int, right: Int): Int = 100 * left - right
    }
    println("dispatch=${route(Step(5), combine, 4)}")
    println("generic=${second("discard", 23)}")

    val shared: NullableTexts = arrayOf("first", null)
    var calls = 0
    val updated = updateSharedTexts(shared) { value ->
        when (++calls) {
            1 -> { check(value == "first"); null }
            2 -> { check(value == null && shared[0] == null); "second" }
            else -> error("unexpected shared-text callback")
        }
    }
    check(updated === shared && calls == 2 && shared[0] == null && shared[1] == "second")
    println("shared=${shared[0]}/${shared[1]}")
    println("visibility=${selectText("text")}")

    var pending: Continuation<Int>? = null
    var answer: Int? = null
    val deferred: suspend () -> Int = {
        resumeThrough { suspendCoroutine<Int> { pending = it } }
    }
    deferred.startCoroutine(Continuation(EmptyCoroutineContext) { answer = it.getOrThrow() })
    check(answer == null)
    checkNotNull(pending).resume(40)
    println("resumed=$answer")
}
