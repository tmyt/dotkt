package kotlin.coroutines.intrinsics

suspend inline fun suspendCoroutineUninterceptedOrReturn(value: Int, block: (Int) -> Int): Int = block(value)

suspend fun otherInlineOverload(): Int {
    return suspendCoroutineUninterceptedOrReturn(100) { return it + 1 }
}
