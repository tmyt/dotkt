package roundtriptests.genericboundoverloads

import NUnit.Framework.TestAttribute
import kotlin.coroutines.*
import mpp.app.DerivedChoice
import roundtrip.genericboundoverloads.*

private class MemorySink<T> : Sink<T>, Tag { override fun send(value: T) {} }

private class LeftValue : LeftBound
private class RightValue : RightBound
private class OtherValue : OtherBound
private class Choice : DerivedChoice {
    override fun <T : LeftBound> choose(value: T) = 11
    override fun <T : RightBound> choose(value: T) = 22
    override fun <T : OtherBound> choose(value: T) = 33
}

interface PublishedChoiceView : OrderedChoice
internal interface OrderedChoiceView : PublishedChoiceView
internal open class ImportedOrderedChoice : OrderedChoiceView, OrderedChoiceBase() {
    var calls = 0

    override fun <T> choose(input: ChoiceValue<T>): T {
        calls++
        return input.value()
    }
}

private class ComparableValue(val order: Int) : Comparable<ComparableValue> {
    override fun compareTo(other: ComparableValue): Int = order - other.order
}

private class Completion : Continuation<Unit> {
    override val context: CoroutineContext get() = EmptyCoroutineContext
    var done = false
    var failure: Throwable? = null
    override fun resumeWith(result: Result<Unit>) {
        failure = result.exceptionOrNull()
        done = true
    }
    fun assertDone() {
        check(done)
        failure?.let { throw it }
    }
}

private fun <E : Any, C : Sink<E>> forward(source: Source<E?>, destination: C): C =
    source.copyTo(destination)

class GenericBoundOverloadTests {
    @TestAttribute
    fun ownerGenericFrameRemainsInItsSignatureMarker() {
        val host = BoundHost<String>()
        val destination = mutableListOf("x")
        val sink = MemorySink<String>()
        check(host.copy(destination) === destination)
        check(host.copy(sink) === sink)
    }

    @TestAttribute
    fun multipleUpperBoundsRemainDistinct() {
        check(copyTagged(MemorySink<String>()) == 2)
    }

    @TestAttribute
    fun importedOverrideImplementsThePublishedMultiModifierSlot() {
        val instance = ImportedOrderedChoice()
        val throughInterface: OrderedChoice = instance
        val value = object : ChoiceValue<String?> { override fun value(): String? = null }
        check(throughInterface.choose(value) == null)
        check(instance.calls == 1)
        check(throughInterface.chooseOrPrevious(value, "previous") == "previous")
    }

    @TestAttribute
    fun modifiedGenericValueBoxesAtAnInterfaceBranch() {
        val duration = System.TimeSpan(0, 0, 1)
        check(chooseValue(true, duration).CompareTo(duration) == 0)
        check(chooseValue(false, duration).CompareTo(duration) == 0)
    }

    @TestAttribute
    fun comparableUpperBoundRetainsItsImportedSignature() {
        val value = ComparableValue(3)
        check(keepComparable(value) === value)
    }

    @TestAttribute
    fun nullableParameterRetainsItsSourceBoundDiscriminator() {
        check(chooseNullable<System.TimeSpan>(null) == 1)
    }

    @TestAttribute
    fun starCapturedReceiverIgnoresSignatureMarkersInItsValueFrame() {
        val key: Key<*> = SampleKey<SampleElement>()
        check(key.drain(mutableListOf("x")) == 1)
    }

    @TestAttribute
    fun functionParameterRetainsTheSelectedOverload() {
        val source = Source<String?>(Pending())
        val destination = mutableListOf("x")
        check(source.copyWith(destination) {} === destination)
    }

    @TestAttribute
    fun importedBoundsSelectDistinctBodiesWithoutRenaming() {
        val derived: DerivedChoice = Choice()
        val base: BaseChoice = derived
        check(derived.choose(LeftValue()) == 11)
        check(derived.choose(RightValue()) == 22)
        check(base.choose(LeftValue()) == 11)
        val other: OtherChoice = derived
        check(derived.choose(OtherValue()) == 33 && other.choose(OtherValue()) == 33)

        val source = Source<String?>(Pending())
        val collection = mutableListOf("collection")
        val sink = MemorySink<String>()
        check(source.copyTo(collection) === collection)
        check(source.copyTo(sink) === sink)
        check(source.collections == 1 && source.sinks == 1)
    }

    @TestAttribute
    fun localBoundsSelectDistinctBodiesWithoutRenaming() {
        check(localCallsKeepTheirBounds())
    }

    @TestAttribute
    fun genericForwardingKeepsTheSelectedBound() {
        val source = Source<Int?>(Pending())
        val sink = MemorySink<Int>()
        check(forward(source, sink) === sink)
        check(source.collections == 0 && source.sinks == 1)
    }

    @TestAttribute
    fun importedColdEntriesKeepDistinctBodiesAcrossSuspensions() {
        val pending = Pending()
        val source = Source<String?>(pending)
        val collection = mutableListOf("collection")
        val sink = MemorySink<String>()
        val completion = Completion()
        val run: suspend () -> Unit = {
            check(source.copyWaiting(collection) === collection)
            check(source.copyWaiting(sink) === sink)
        }
        run.startCoroutine(completion)
        check(!completion.done && source.collections == 0 && source.sinks == 0)
        pending.complete()
        check(!completion.done && source.collections == 1 && source.sinks == 0)
        pending.complete()
        completion.assertDone()
        check(source.collections == 1 && source.sinks == 1)
    }
}
