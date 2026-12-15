package kotlin.coroutines

suspend fun suspendCoroutine(value: Int): Int = value + 1
suspend fun ordinaryOverload(): Int = suspendCoroutine(716)
suspend fun standardBlock(value: Int): Int = suspendCoroutine { it.resume(value) }

suspend inline fun suspendCoroutine(value: Int, block: (Int) -> Int): Int = block(value)
suspend fun inlineOverload(): Int {
    return suspendCoroutine(80) { return it + 1 }
}
