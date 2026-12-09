package roundtrip.charsequencesupertypes

class SequenceConstructorOuter<A>(val marker: String) {
    inner class Entry<B>(val outerSlot: B, val innerSlot: A)
}
