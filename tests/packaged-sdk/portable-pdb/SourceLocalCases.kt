import kotlin.coroutines.*
import kotlin.coroutines.intrinsics.*

fun sourceLocalScopes(): Int {
    repeat(1) { check(it == 0) }
    var changed = 1
    check(changed == 1)
    changed = 42
    check(changed == 42)
    if (changed > 0) {
        val nested = 7
        check(nested == 7)
    }
    if (changed > 0) {
        val shadow = 11
        check(shadow == 11)
    }
    if (changed > 0) {
        val shadow = 22
        check(shadow == 22)
    }
    return changed
}

inline fun sourceLocalInline(input: Int, finish: (Int) -> Int): Int {
    val materialized = input + 1
    check(materialized > 0)
    return finish(materialized)
}

fun sourceLocalExpressions(): Int {
    val expression = run {
        val inExpression = 7
        inExpression + 1
    }
    check(expression == 8)
    val result = sourceLocalInline(sourceLocalSeed()) { it }
    check(result == 42)
    return result
}

private fun sourceLocalSeed(): Int = 41

fun sourceLocalEarlyReturn(flag: Boolean): Int {
    if (flag) {
        val branchLocal = 7
        return branchLocal
    }
    val branchLocal = 9
    return branchLocal
}

fun sourceLocalStructured(): Int {
    var sum = 0
    for ((left, right) in arrayOf(Pair(20, 22))) sum += left + right
    return when (val subject = sum.toString()) { "42" -> subject.length; else -> 0 }
}

private var sourcePending: Continuation<Int>? = null

private suspend fun sourceSuspendPoint(): Int = suspendCoroutineUninterceptedOrReturn { continuation ->
    sourcePending = continuation
    COROUTINE_SUSPENDED
}

suspend fun sourceLocalResume(flag: Boolean): Int {
    val resumed = if (flag) {
        val before = 7
        check(before == 7)
        sourceSuspendPoint()
    } else 0
    val after = resumed + 1
    check(after == 42)
    return after
}

suspend fun sourceLocalIntrinsicTail(): Int {
    val result = suspendCoroutineUninterceptedOrReturn<Int> {
        val ordinary = 41
        ordinary
    }
    return result + 1
}

suspend fun sourceLocalDirectSuspend(): Int {
    val direct = 42
    check(direct == 42)
    return direct
}

fun sourceLocalResumeCases() {
    var observed = 0
    val completion = object : Continuation<Int> {
        override val context: CoroutineContext = EmptyCoroutineContext
        override fun resumeWith(result: Result<Int>) { observed = result.getOrThrow() }
    }
    suspend { sourceLocalResume(true) }.startCoroutine(completion)
    check(observed == 0)
    sourcePending!!.resumeWith(Result.success(41))
    check(observed == 42)
    observed = 0
    suspend { sourceLocalIntrinsicTail() }.startCoroutine(completion)
    check(observed == 42)
    observed = 0
    suspend { sourceLocalDirectSuspend() }.startCoroutine(completion)
    check(observed == 42)
}
