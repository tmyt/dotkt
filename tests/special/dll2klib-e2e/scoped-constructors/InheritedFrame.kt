package scoped.consumer

import Probe.Scope.CaptureBox
import Probe.Scope.IFrameItem
import Probe.Scope.Item
import Probe.Scope.Reader
import kotlin.clr.byref

import scoped.constructor.Base
import scoped.constructor.FrameItem
import scoped.constructor.FrameOwner
import scoped.constructor.MethodFacet

private var identifyCalls = 0

class SelectedItem(override val id: Int) : FrameItem
private class FacetItem(override val id: Int) : Base(), FrameItem

private fun <T> relay(method: MethodFacet, first: T, fallback: T): T where T : Base, T : FrameItem =
    method.select(first, fallback)

private fun readCaptured(box: CaptureBox<out IFrameItem>): Int {
    var count = 2
    val result = Reader.Read(box, byref(count))
    check(result == count)
    return count
}

class ConsumerOwner<A, B : FrameItem>(value: A) : FrameOwner<A>(value) {
    inner class Derived(value: B) : Frame<B>(value) {
        override fun <R : B> identify(input: R?, fallback: R): R {
            identifyCalls++
            return super.identify(input, fallback)
        }
    }
}

fun main() {
    val frame: FrameOwner<String>.Frame<SelectedItem> = ConsumerOwner<String, SelectedItem>("outer").Derived(SelectedItem(12))
    check(frame.identify(null, SelectedItem(42)).id == 42)
    check(frame.identify(SelectedItem(7), SelectedItem(42)).id == 7)
    check(identifyCalls == 2)
    check(frame.outerValue() == "outer")
    check(relay(MethodFacet(), FacetItem(0), FacetItem(17)).id == 17)
    check(readCaptured(CaptureBox(Item(40))) == 42)
}
