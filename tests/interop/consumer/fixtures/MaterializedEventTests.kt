import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import NUnit.Framework.Legacy.ClassicAssert.IsTrue as assertTrue
import MaterializedEvents.Source
import MaterializedEvents.Derived
import MaterializedEvents.ExplicitSource
import MaterializedEvents.ISource
import MaterializedEvents.Concurrency
import MaterializedEvents.ProtectedIntEventSource
import MaterializedEvents.DualSignal
import MaterializedEvents.ISignal
import Eventext.Beacon
import dotkt.support.events.EventBox
import dotkt.support.events.LocalSource
import dotkt.support.events.InferredHandlerSource
import dotkt.support.events.NullableHandlerSource
import dotkt.support.events.localInferredHandler
import dotkt.support.events.NominalLocalSource
import dotkt.support.events.inlineFire
import dotkt.support.events.nominalHandle
import dotkt.support.events.withInlineHandle
import dotkt.support.events.withProjectedHandle
import dotkt.support.events.StoredEvent
import dotkt.support.events.ForwardedEvent
import dotkt.support.events.InheritedForwardedEvent
import dotkt.support.events.GenericSource
import dotkt.support.events.ProtectedGenericSource
import dotkt.support.events.ReorderedSource
import dotkt.support.events.passEvent
import dotkt.support.events.subscribeLater
import kotlin.clr.ClrEvent
import kotlin.clr.ClrName
import kotlin.clr.clrEvent

private class ProtectedEventClient : ProtectedIntEventSource() {
    fun bind(handler: (Int) -> Unit) = Changed.subscribe { handler(it) }
}

private class ProtectedGenericEventClient<A, B> : ProtectedGenericSource<A, B>() {
    fun bind(other: ProtectedGenericEventClient<*, B>, handler: (B) -> Unit) = other.Changed.subscribe(handler)
}

private open class RenamedEventBase {
    open val Changed: ClrEvent<System.Action1<Int>> by clrEvent()
    @ClrName("add_Changed")
    fun unrelated(handler: System.Action1<Int>) { handler(99) }
}

private class RenamedEventOverride : RenamedEventBase() {
    override val Changed: ClrEvent<System.Action1<Int>> by clrEvent()
}

private class DelegatingSignal(delegate: ISignal<String>) : ISignal<String> by delegate

private class ReferenceListener(val factor: Int) {
    var total = 0
    fun record(value: Int) { total += value * factor }
    override fun equals(other: Any?): Boolean = other is ReferenceListener
    override fun hashCode(): Int = 1
}

class MaterializedEventTests {
    @TestAttribute
    fun directAndDelegatedHandlesKeepTheSelectedConstructedEventSlot() {
        val source = DualSignal()
        val direct: ClrEvent<System.Action1<String>> = source.Pulse
        val delegated = DelegatingSignal(source.StringFace()).Pulse
        for (handle in listOf(direct, delegated)) {
            var observed = ""
            val token = handle.subscribe { observed += it }
            source.FireInt(7)
            source.FireString("selected")
            token.close()
            source.FireString("ignored")
            assertEquals("selected", observed)
        }
    }

    @TestAttribute
    fun retainedReceiverIsEvaluatedOnceAndCanOutliveTheRead() {
        val source = Source()
        var reads = 0
        fun next(): Source { reads++; return source }
        val event = next().Changed
        assertEquals(1, reads)
        assertEquals(0, source.AddCount)
        var value = 0
        val subscription = event.subscribe { value = it }
        source.Fire(42)
        assertEquals(42, value)
        subscription.close()
        subscription.close()
        source.Fire(100)
        assertEquals(42, value)
        assertEquals(1, reads)
        assertEquals(1, source.RemoveCount)
        assertTrue(source.AddedHandler === source.RemovedHandler)

        val direct = Source()
        val first = ReferenceListener(3)
        val equalButDistinct = ReferenceListener(7)
        val stored: (Int) -> Unit = first::record
        direct.AddHandler(stored)
        direct.RemoveHandler(equalButDistinct::record)
        check(!direct.LastHandlersMatch())
        direct.Fire(2)
        check(first.total == 6 && equalButDistinct.total == 0)
        direct.RemoveHandler(first::record)
        check(direct.LastHandlersMatch())
        direct.Fire(100)
        check(first.total == 6)
        direct.AddHandler(first::record)
        direct.RemoveHandler(stored)
        check(direct.LastHandlersMatch())

        val retained = Source()
        val receiver = ReferenceListener(5)
        retained.AddHandler(receiver::record)
        // Keep only the subscribed CLR delegate alive, not a Kotlin callable value.
        System.GC.Collect()
        retained.Fire(2)
        retained.RemoveHandler(receiver::record)
        check(retained.LastHandlersMatch())
        retained.Fire(100)
        check(receiver.total == 10)
    }

    @TestAttribute
    fun fieldsPropertiesReturnsAndCapturesComposeAcrossDlls() {
        val source = Source()
        val other = Source()
        val box = EventBox(passEvent(source.Changed))
        var sum = 0
        val later = box.event.subscribeLater(System.Action1<Int> { sum += it })
        box.event = other.Changed
        val subscription = later()
        source.Fire(6)
        other.Fire(99)
        assertEquals(6, sum)
        subscription.close()
        source.Fire(10)
        assertEquals(6, sum)

        val protectedSource = ProtectedEventClient()
        val protectedSubscription = protectedSource.bind { sum += it }
        protectedSource.Fire(36)
        protectedSubscription.close()
        protectedSource.Fire(99)
        assertEquals(42, sum)
    }

    @TestAttribute
    fun staticVirtualAndExplicitInterfaceHandlesKeepTheirDispatch() {
        val staticEvent = passEvent(Beacon.Pinged)
        var value = 0
        val staticSubscription = staticEvent.subscribe { value += it }
        Beacon.Ping(3)
        staticSubscription.close()
        Beacon.Ping(99)
        val derived = Derived()
        val base: Source = derived
        val virtualEvent = base.Changed
        val virtualSubscription = virtualEvent.subscribe { value += it }
        derived.Fire(7)
        assertEquals(1, derived.VirtualAdds)
        virtualSubscription.close()
        derived.Fire(99)
        val explicit = ExplicitSource()
        val face: ISource = explicit
        val interfaceEvent = face.Changed
        val interfaceSubscription = interfaceEvent.subscribe { value += it }
        explicit.Fire(11)
        interfaceSubscription.close()
        explicit.Fire(99)
        assertEquals(21, value)
    }

    @TestAttribute
    fun handlerShapeIsLosslessIncludingZeroArgumentsAndNonUnitReturn() {
        val source = Source()
        var calls = 0
        var sender: Any? = null
        var payload = ""
        val empty = passEvent(source.Empty).subscribe { calls++ }
        val pair = passEvent(source.Pair).subscribe { first, second -> sender = first; payload = second }
        val request = passEvent(source.Requested).subscribe { first, second, third, fourth ->
            first + second.length + (if (third) 10 else 0) + fourth.toInt()
        }
        source.FireEmpty()
        source.FirePair(source, "payload")
        assertEquals(1, calls)
        assertTrue(sender === source)
        assertEquals("payload", payload)
        assertEquals(42, source.Request(20, "abc", true, 9L))
        empty.close(); pair.close(); request.close()
        assertEquals(-1, source.Request(20, "abc", true, 9L))
    }

    @TestAttribute
    fun concurrentCloseRemovesTheExactHandlerOnce() {
        val source = Source()
        val event = source.Changed
        val subscription = event.subscribe { }
        Concurrency.DeliverAndClose(source) { subscription.close() }
        Concurrency.CloseMany { subscription.close() }
        assertEquals(1, source.RemoveCount)
        assertTrue(source.AddedHandler === source.RemovedHandler)
    }

    @TestAttribute
    fun kotlinDeclaredEventAndOrdinaryHandlePropertySurviveReimport() {
        val source = LocalSource()
        val event = EventBox(source.Changed).event
        var sum = 0
        val subscription = event.subscribe { sum += it }
        source.Changed.invoke(42)
        subscription.close()
        source.Changed(99)
        assertEquals(42, sum)
    }

    @TestAttribute
    fun retainedGenericSourcePreservesReorderedOwnerAndHandlerFrames() {
        val inferred: ClrEvent<Nothing> = InferredHandlerSource().Changed
        assertTrue(EventBox(inferred).event === inferred)
        val local = localInferredHandler()
        assertTrue(EventBox(local).event === local)
        val nullable = NullableHandlerSource().Changed.subscribe(null)
        nullable.close()
        val source = GenericSource<String, Int>()
        val wrapper = ReorderedSource<Int, String>(source)
        var value = 0
        val handler: (Int) -> Unit = { value = it }
        val subscription = wrapper.handle().subscribe(handler)
        val direct = source.Changed.subscribe(handler)
        source.Changed(42)
        assertEquals(42, value)
        subscription.close()
        source.Changed(43)
        assertEquals(43, value)
        direct.close()
        source.Changed(99)
        assertEquals(43, value)

        val projected: GenericSource<*, Int> = source
        val projectedSubscription = projected.Changed.subscribe(handler)
        source.Changed(44)
        projectedSubscription.close()
        source.Changed(99)
        assertEquals(44, value)

        val projectedInline = projected.withProjectedHandle { it.subscribe(handler) }
        source.Changed(45)
        projectedInline.close()
        source.Changed(99)
        assertEquals(45, value)

        val protectedSource = ProtectedGenericEventClient<String, Int>()
        val protectedObserver = ProtectedGenericEventClient<String, Int>()
        val protectedSubscription = protectedObserver.bind(protectedSource, handler)
        protectedSource.fire(46)
        protectedSubscription.close()
        protectedSource.fire(99)
        assertEquals(46, value)
    }

    @TestAttribute
    fun ordinaryHandlePropertiesKeepTheirRoleThroughClassDelegationAndInheritance() {
        val source = Source()
        val stored = StoredEvent(source.Changed)
        val direct = ForwardedEvent(stored)
        val inherited = InheritedForwardedEvent(stored)
        var sum = 0
        val first = direct.event.subscribe { sum += it }
        val second = inherited.event.subscribe { sum += it * 10 }
        source.Fire(2)
        assertEquals(22, sum)
        first.close()
        source.Fire(3)
        assertEquals(52, sum)
        second.close()
        source.Fire(99)
        assertEquals(52, sum)
        assertEquals(2, source.RemoveCount)
    }

    @TestAttribute
    fun reentrantCloseAndThrowingRemovalDoNotRemoveTwice() {
        val source = Source()
        val subscription = source.Changed.subscribe { }
        var removalCallbacks = 0
        source.Removing = System.Action { removalCallbacks++; subscription.close() }
        source.ThrowOnRemove = true
        var threw = false
        try { subscription.close() } catch (_: System.InvalidOperationException) { threw = true }
        assertTrue(threw)
        subscription.close()
        assertEquals(1, source.RemoveCount)
        assertEquals(1, removalCallbacks)
        assertTrue(source.AddedHandler === source.RemovedHandler)
    }

    @TestAttribute
    fun kotlinDeclaredNominalEventCanBeReadDirectlyAcrossDlls() {
        val source = NominalLocalSource()
        val event = source.Changed
        var value = 0
        val subscription = event.subscribe { value = it }
        source.fire(42)
        subscription.close()
        source.fire(99)
        assertEquals(42, value)

        var sum = 0
        val fromInline = source.withInlineHandle { handle -> handle.subscribe { sum += it } }
        val fromDefault = nominalHandle(source).subscribe { sum += 2 * it }
        source.inlineFire { 7 }
        assertEquals(21, sum)
        fromInline.close()
        source.inlineFire { 11 }
        fromDefault.close()
        source.inlineFire { 13 }
        assertEquals(43, sum)

        val actual = RenamedEventOverride()
        val base: RenamedEventBase = actual
        var throughBase = 0
        var throughOverride = 0
        val baseSubscription = base.Changed.subscribe { throughBase += it }
        val overrideSubscription = actual.Changed.subscribe { throughOverride += it }
        base.Changed(7)
        baseSubscription.close()
        base.Changed(11)
        overrideSubscription.close()
        base.Changed(13)
        assertEquals(7, throughBase)
        assertEquals(18, throughOverride)
    }
}
