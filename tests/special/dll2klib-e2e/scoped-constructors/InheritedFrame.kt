package scoped.consumer

import scoped.constructor.FrameItem
import scoped.constructor.FrameOwner

class SelectedItem(override val id: Int) : FrameItem

class ConsumerOwner<A, B : FrameItem>(value: A) : FrameOwner<A>(value) {
    inner class Derived(value: B) : Frame<B>(value) {
        override fun <R : B> identify(input: R?, fallback: R): R {
            check(outerValue() != null)
            return super.identify(input, fallback)
        }
    }
}

fun main() {
    val frame: FrameOwner<String>.Frame<SelectedItem> = ConsumerOwner<String, SelectedItem>("outer").Derived(SelectedItem(12))
    check(frame.identify(null, SelectedItem(42)).id == 42)
    check(frame.identify(SelectedItem(7), SelectedItem(42)).id == 7)
    check(frame.outerValue() == "outer")
}
