// Declarations whose function-typed slots receive the `T?` result of a generic call in another assembly.
package roundtrip.functiongeneric

fun <T> T.keepIf(on: Boolean): T? = if (on) this else null
inline fun <T> T.keepIfInline(test: (T) -> Boolean): T? = if (test(this)) this else null
fun <K, V> lookup(map: Map<K, V>, key: K): V? = map[key]
fun <R> functionRoot(value: Function<R>): Function<R> = value
fun <F : Function<*>> boundedFunctionRoot(value: F): F = value
fun nullableFunctionRoot(value: Function<*>?): Function<*>? = value
fun call(f: ((Int) -> Int)?): Int? = f?.invoke(1)
fun callNullable(f: ((Int?) -> Int?)?): String = "${f?.invoke(null)} ${f?.invoke(3)}"
fun callFive(f: ((Int, Int?, String, Long, Char) -> String)?): String? = f?.invoke(1, null, "c", 4L, 'e')
fun <T> callGeneric(value: T?, f: ((T?) -> T)?): T? = if (f == null) null else f(value)
fun <T> callAfter(value: T?, f: ((Int) -> Int)?): String = "$value ${f?.invoke(1)}"
fun isSame(first: ((Int) -> Int)?, second: (Int) -> Int): Boolean = first === second
open class CallbackOwner(val first: ((Int) -> Int)?) {
    var second: ((Int) -> Int)? = null
    open fun use(f: ((Int) -> Int)?): Int? = f?.invoke(1)
}
class GenericCallbackOwner<T>(val value: T?, val first: ((T?) -> T)?) {
    var second: ((T) -> T)? = null
    fun use(f: ((T?) -> T)?): T? = f?.invoke(value)
}
interface CallbackSink { fun put(f: ((Int) -> Int)?): Int? }

// Two inherited declarations of one member: a call through the joined interface names both, and neither is its own.
interface Taker<T> { fun take(value: T, f: ((T?) -> String)?): String }
interface OtherTaker<T> { fun take(value: T, f: ((T?) -> String)?): String }
interface JoinedTaker : Taker<Int>, OtherTaker<Int>
private class PlainTaker : JoinedTaker { override fun take(value: Int, f: ((Int?) -> String)?): String = f?.invoke(value) ?: "none" }
fun joinedTaker(): JoinedTaker = PlainTaker()

class ReferenceReceiver(val increment: Int) {
    var count = 0
    @kotlin.clr.ClrName("UpdateReferenceReceiver")
    fun update() { count += increment }
}

fun ReferenceReceiver.referenceFromProducer(): () -> Unit = this::update
inline fun ReferenceReceiver.inlineReferenceFromProducer(): () -> Unit = this::update
fun Iterable<String>.iteratorFromProducer(): () -> Iterator<String> = this::iterator
