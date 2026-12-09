package roundtriptests.charsequencepolymorphic

import NUnit.Framework.TestAttribute
import roundtrip.charsequencesupertypes.PropertyReferenceValue
import roundtrip.charsequencesupertypes.liftedPropertyReference
import roundtrip.charsequencesupertypes.selectedSequenceOuter
import roundtriptests.builderconstruction.checkBuilderConstructorSnapshot

private class ConstructorValue<T>(val source: T)
private fun captureOffset(offset: Int): (Int) -> Int = { value -> offset + value }

private enum class ConstructorPriority(val weight: Int) { Low(10), High(20) }
private fun <T : Comparable<T>> precedes(first: T, second: T): Boolean = first < second

private open class ConstructorText(val source: CharSequence?) {
    constructor(marker: String, source: String) : this(marker + source)
    fun length() = source?.length ?: -1
}
private class DerivedText(a: String, b: String) : ConstructorText(a + b)
private class OuterText<T>(val outer: T) {
    open inner class Base<U>(val value: U)
    inner class Child(text: String) : Base<CharSequence>(text)
    fun textLength(text: String) = Child(text).value.length
}

class CharSequenceConstructorTests {
    @TestAttribute
    fun selectedConstructorAdaptsStringsAndPreservesNullAndExistingViews() {
        checkBuilderConstructorSnapshot()
        check(captureOffset(10)(32) == 42)
        check(ConstructorPriority.High.weight == 20)
        check(precedes(ConstructorPriority.Low, ConstructorPriority.High))
        var inlineCalls = 0
        val stringRef = liftedPropertyReference(PropertyReferenceValue("text")) { inlineCalls++ }
        val intRef = liftedPropertyReference(PropertyReferenceValue(42)) { inlineCalls++ }
        check(inlineCalls == 2 && stringRef.get() == "text" && intRef.get() == 42)
        var reads = 0
        fun read(value: String?): String? { reads++; return value }
        check(ConstructorText(read("abc")).length() == 3)
        check(ConstructorText(read(null)).length() == -1)
        check(reads == 2)
        check(ConstructorText("a", "bc").length() == 3)
        check(DerivedText("a", "bc").length() == 3)
        check(OuterText(42).textLength("abc") == 3)
        check(ConstructorValue<CharSequence>("ab").source.length == 2)
        val custom = object : CharSequence {
            override val length: Int get() = 17
            override fun get(index: Int): Char = 'x'
            override fun subSequence(startIndex: Int, endIndex: Int): CharSequence = this
        }
        check(ConstructorText(custom).source === custom)

        // Infer the referenced receiver; the local namesake must not supply its inner factory.
        val outer = selectedSequenceOuter()
        val imported = outer.Entry<Int>("abc", 17)
        val missing = outer.Entry<Int>(null, 18)
        val unchanged = outer.Entry<Int>(custom, 19)
        check(imported.outerSlot?.length == 3 && imported.innerSlot == 17)
        check(missing.outerSlot == null && missing.innerSlot == 18)
        check(unchanged.outerSlot === custom && unchanged.innerSlot == 19)
    }
}
