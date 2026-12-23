package roundtriptests.charsequencepolymorphic

import NUnit.Framework.TestAttribute
import kotlin.coroutines.*

private fun <T> complete(block: suspend () -> T): T {
    var result: Result<T>? = null
    block.startCoroutine(Continuation(EmptyCoroutineContext) { result = it })
    return result!!.getOrThrow()
}
private fun <T> asAny(block: suspend () -> T): Any? = complete(block)
private fun <T> same(value: T, block: suspend () -> T): Boolean = complete(block) == value
private fun isString(): Boolean = asAny<CharSequence> { "x" } is String
private fun isBuilder(): Boolean = asAny<CharSequence> { StringBuilder("x") } is StringBuilder
private fun equal(): Boolean = asAny<CharSequence> { "x" } == "x"
private fun cast(): Int = (asAny<CharSequence> { "abc" } as String).length
private fun found(): Int? = mapOf<Any?, Int>("x" to 1)[asAny<CharSequence> { "x" }]

class SuspendLambdaResultTests {
    // The result is handed on as the lambda made it, without a wrapper for the CharSequence interface.
    @TestAttribute
    fun aGenericConsumerSeesTheStringItself() {
        check(isString())
        check(isBuilder())
        check(equal())
        check(cast() == 3)
        check(found() == 1)
        check(same<CharSequence>("x") { "x" })
    }
}
