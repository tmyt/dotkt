package roundtriptests.genericsequence

import kotlin.coroutines.*

private class Box<T>(val value: T) {
    fun <R> member(input: R): R = input
}

private fun <T> same(value: T): T = value
private suspend fun <T> echo(value: T): T = value
private fun <T> complete(block: suspend () -> T): T {
    var result: Result<T>? = null
    block.startCoroutine(Continuation(EmptyCoroutineContext) { result = it })
    return result!!.getOrThrow()
}

// The two consumers use different scalar slots: string and the interface.
internal fun checkGenericSequence(text: CharSequence) {
    val maybe: CharSequence? = text
    val deferred by lazy { text }
    check(same(text).length == 3)
    check((1 to text).second.length == 3)
    check(Box(text).value.length == 3)
    check(Box(1).member(text)[1] == 'b')
    check(mapOf(1 to text).getValue(1).length == 3)
    check(requireNotNull(maybe).length == 3)
    check(deferred.length == 3)
    check(same<CharSequence?>(null) == null)
    check((Box<CharSequence?>("abc").value as CharSequence).length == 3)
    check(same(text) === text)
    check((1 to text).second === text)

    val list = listOf(text)
    check(list.contains(text))
    check(list.filter { it.length == 3 }.single().length == 3)
    check(list.toTypedArray()[0].length == 3)
    val widened: List<CharSequence> = listOf("abc")
    check(widened.filter { it[0] == 'a' }.single().length == 3)
    val copy = listOf(text, text).toTypedArray()
    check(copy[0].length == 3)
    val fresh = arrayOf(text)
    check(fresh[0].length == 3)

    check(complete { echo<CharSequence>("abc").length } == 3)
    check(complete<CharSequence> { "abc" }.length == 3)
    check(complete { echo(text) } === text)
    var resume: Continuation<Unit>? = null
    var received: Any? = null
    val native = "abc"
    val delayed: suspend () -> Any? = {
        suspendCoroutine<Unit> { resume = it }
        check(echo<CharSequence>(native).length == 3)
        echo<CharSequence>(native)
    }
    delayed.startCoroutine(Continuation(EmptyCoroutineContext) { received = it.getOrThrow() })
    check(received == null)
    resume!!.resume(Unit)
    check(received === native)
}
