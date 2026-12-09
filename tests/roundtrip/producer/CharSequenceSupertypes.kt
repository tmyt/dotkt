package roundtrip.charsequencesupertypes

interface Slot<T> { fun read(): T }

class Text : Slot<CharSequence> {
    override fun read(): CharSequence = "ok"
}

class NullableText(private val present: Boolean = false) : Slot<CharSequence?> {
    var reads = 0
    override fun read(): CharSequence? {
        reads++
        return if (present) "nullable" else null
    }
}

class NestedText : Slot<Slot<CharSequence>> {
    override fun read(): Slot<CharSequence> = Text()
}

open class Base<T>(val value: T)
class DerivedText(value: String = "base") : Base<CharSequence>(value)

class TextReader<T : CharSequence?>(val value: T) { fun lengthOrZero() = value?.length ?: 0 }

class SequenceConstructorOuter<A>(val marker: Int) {
    inner class Entry<B>(val outerSlot: A, val innerSlot: B)
}

fun selectedSequenceOuter(): SequenceConstructorOuter<CharSequence?> = SequenceConstructorOuter(42)

class PropertyReferenceValue<T>(val value: T)

inline fun <T> liftedPropertyReference(slot: PropertyReferenceValue<T>, before: () -> Unit): kotlin.reflect.KProperty0<T> {
    before()
    return slot::value
}

class UnchangedText : Slot<String> {
    override fun read(): String = "unchanged"
}

interface PairSlot<A, B> { fun left(): A; fun right(): B }
interface Marker<T>
class MixedText : PairSlot<CharSequence, Int?>, Marker<String> {
    override fun left(): CharSequence = "mixed"
    override fun right(): Int? = null
}
