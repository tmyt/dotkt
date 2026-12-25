package roundtrip.nullablegenericsignature

import System.ArraySegment
import kotlin.coroutines.*

interface ReadStrategy<out T> { fun read(reader: GenericReader): T }
interface GenericReader {
    fun <T> readValue(strategy: ReadStrategy<T>): T = strategy.read(this)
    fun <T : Any> readNullable(strategy: ReadStrategy<T?>): T? = readValue(strategy)
}

fun <T> echo(value: ArraySegment<T>?): ArraySegment<T>? = value

enum class BoundLevel { Low, High }

fun <T : Int?> echoBoundedInt(value: T): T = value
fun <T : BoundLevel?> echoBoundedLevel(value: T): T = value
class NullableIntBox<T : Int?>(val value: T)

interface NullableIntSelector {
    fun <T : Int?> select(values: List<T?>): List<T?>
}

open class NullableIntSelectionBody {
    fun <T : Int?> select(values: List<T?>): List<T?> = values
}

class NullableIntSelection : NullableIntSelectionBody(), NullableIntSelector

inline fun <T : Int?> deferredBoundedInt(value: T, before: () -> Unit): suspend () -> T {
    before()
    return { value }
}

fun <T> choose(value: ArraySegment<T>?): Int = if (value == null) -1 else value.Count + 10
fun <T> choose(value: ArraySegment<T>): Int = value.Count

class SegmentEcho<T> {
    fun echo(value: ArraySegment<T>?): ArraySegment<T>? = value
    fun <U> other(value: ArraySegment<U>?): ArraySegment<U>? = value
    suspend fun suspendEcho(value: ArraySegment<T>?): ArraySegment<T>? = value
}

class SignatureGate {
    private var pending: Continuation<Unit>? = null
    suspend fun await(): Unit = suspendCoroutine { pending = it }
    fun complete() { pending!!.resume(Unit) }
}

suspend fun <T> delayedEcho(value: ArraySegment<T>?, gate: SignatureGate): ArraySegment<T>? {
    gate.await()
    return value
}
