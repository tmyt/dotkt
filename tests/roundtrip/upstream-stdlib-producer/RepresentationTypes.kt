package roundtrip.representationtypes

class RepresentationText(private val text: String) : CharSequence {
    override val length: Int get() = text.length
    override fun get(index: Int): Char = text[index]
    override fun subSequence(startIndex: Int, endIndex: Int): CharSequence =
        RepresentationText(text.substring(startIndex, endIndex))
    override fun toString(): String = "rendered"
}

fun representationAt(value: CharSequence, index: Int): Char = value[index]
fun echoRepresentation(value: CharSequence): CharSequence = value
fun nullableRepresentation(value: CharSequence?): CharSequence? = value
fun <T> genericRepresentation(value: T, text: CharSequence): T {
    check(text.length > 0)
    return value
}
class RepresentationReceiver<T>(val value: T) {
    fun <R> select(text: CharSequence, result: R): R {
        check(text[1] == 'b')
        return result
    }
    fun echo(text: CharSequence): CharSequence = text
}
fun <T : CharSequence> boundedRepresentation(value: T): T = value
class RepresentationBox<T : CharSequence>(val value: T)
fun boxedRepresentation(value: RepresentationBox<*>): Any? = value.value
fun nativeRepresentation(value: System.Version): System.Version = value

const val SCALAR_UNSIGNED: UInt = 0xf1000001u
const val SCALAR_CHARACTER: Char = '\u03a9'

class ScalarTypeSlots(val count: Int, var text: String?) {
    @kotlin.clr.ClrField var fraction: Float = 1.25f
    fun total(extra: Int?): Int? = extra?.let { count + it }
    fun identity(value: Any?): Any? = value
}
