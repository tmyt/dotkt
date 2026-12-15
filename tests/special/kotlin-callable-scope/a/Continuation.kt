package kotlin.coroutines

suspend fun suspendCoroutine(value: Int): Int = value + 1
suspend fun ordinaryOverload(): Int = suspendCoroutine(716)
suspend fun standardBlock(value: Int): Int = suspendCoroutine { it.resume(value) }
