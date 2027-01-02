package abi.baseline

import System.Runtime.InteropServices.FieldOffsetAttribute
import System.Runtime.InteropServices.LayoutKind
import System.Runtime.InteropServices.StructLayoutByType_LayoutKind
import kotlin.clr.ClrField
import kotlin.reflect.KType
import kotlin.reflect.typeOf

open class Step(private val seed: Int) {
    companion object {}
    open fun step(value: Int): Int = 10 * value + seed
}

// The reader and the producer materialize the same declaration's T, not
// the concrete argument of either call.
inline fun <T> declaredShape(use: (KType) -> KType): KType = use(typeOf<List<T>>())
fun producerShape(): KType = declaredShape<String> { it }
fun <T> distinctShape() = typeOf<List<T>>()

interface Combine {
    fun mix(left: Int, right: Int): Int
}

fun dispatch(step: Step, combine: Combine, value: Int): Int =
    combine.mix(step.step(value), value + 1)

fun encode(value: Int, last: Int = 7): Int = 10 * value + last

fun <A, B> second(first: A, second: B): B = second

suspend fun resumeStep(step: suspend () -> Int): Int = step() + 1

typealias NullableTexts = Array<String?>

fun replaceTexts(values: NullableTexts, update: (String?) -> String?): NullableTexts {
    for (index in values.indices) values[index] = update(values[index])
    return values
}

class StepSource<T : Step>(val current: T)

companion inline fun <reified R> StepSource.accepts(value: R): Boolean =
    if (value == null) typeOf<R>() == typeOf<Int?>() else typeOf<R>() == typeOf<String?>()

@Deprecated("Use the general overload", level = DeprecationLevel.HIDDEN)
fun selectText(value: Step): String = "hidden"

fun selectText(value: Any): String = "public:$value"

// Keep a callable CLR entry without granting Kotlin source access to it.
@PublishedApi internal fun selectText(value: String): String = "internal:$value"

@StructLayoutByType_LayoutKind(LayoutKind.Explicit, Pack = 1, Size = 16)
class LayoutRecord {
    @ClrField @field:FieldOffsetAttribute(0)
    var left: Int = 7

    @ClrField @field:FieldOffsetAttribute(4)
    var right: Int = 11

    @field:FieldOffsetAttribute(8)
    private var tag: Int = 3

    fun checksum(): Int = left * 100 + right * 10 + tag
}
