package consumer

import Probe.Widget
import Probe.WidgetExtensions
import Probe.StructuralEnumeration.StructuralSource
import Probe.StructuralEnumeration.StructuralSourceWithOtherFaces
import Probe.StructuralEnumeration.ConstructedStructuralSource
import Probe.StructuralEnumeration.CompetingGenericFaces
import Probe.StructuralEnumeration.SharedIteratorSlot
import Probe.StructuralEnumeration.DistinctIteratorSlot
import Probe.StructuralEnumeration.RefLikePermittingSource
import Probe.StructuralEnumeration.RawFirstEnumerable
import Probe.StructuralEnumeration.ForeignRange
import Probe.StructuralEnumeration.IForeignRange
import explicitslotprobe.downTo as foreignDownTo
import explicitslotprobe.until as foreignUntil
import kotlin.coroutines.Continuation
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.resume
import kotlin.coroutines.startCoroutine
import kotlin.coroutines.suspendCoroutine
import System.Collections.Generic.IEnumerable as TypedEnumerable
import System.Net.Http.HttpRequestMessage
import System.Text.StringBuilder
import Probe.IAdder
import Probe.BothIndependentFaces
import Probe.IIndependentFace
import Probe.Contracts.IIndependentFace as LegacyIndependentFace
import Probe.Bump
import Probe.IVisibleControl
import Probe.VisibilityProbe
import Probe.DefaultCarrier1
import Probe.DefaultCarrier2
import Probe.IPublicDefaultSlot
import Probe.GenericDefaultCarrier
import Probe.ExternalDefaultCarrier
import Probe.ExplicitDefaultCarrier
import Probe.IPublicGenericDefaultSlot
import Probe.Contracts.IVisibleGeneric
import Probe.Contracts.IExternalDefaultSlot
import Probe.Contracts.CrossAssemblyArity1
import GlobalWidgetExtensions
import GlobalBump
import Probe.ConstraintBox
import Probe.ConstraintApi
import Probe.ConstraintKind
import Probe.ConstrainedValue
import Probe.EnumConstraintBox
import Probe.FreshConstraintBox
import Probe.GoodConstraintSink
import Probe.MemberConstraintApi
import Probe.MemberConstraintHost
import Probe.MemberDefaultValue
import Probe.ReferenceConstraintBox
import Probe.StructConstraintBox
import Probe.PointerProbe
import Probe.PointerBase
import Probe.ConstrainedEventBase
import Probe.CovariantReturnBase
import Probe.InheritingReturnBase
import kotlin.clr.byref
import kotlin.clr.ClrEvent
import kotlin.clr.ClrPointer
import kotlin.clr.clrEvent

class LocalDefaultConstraintValue {
    val value: Int = 16
}

open class LocalReferenceConstraintBase

class LocalReferenceConstraintValue : LocalReferenceConstraintBase()

class NestedConstraintOuter<T : LocalReferenceConstraintBase>(val value: T) {
    inner class NestedConstraintInner<U>(val other: U) {
        fun read(): Int = ReferenceConstraintBox<T>().Value
    }
}

fun <T : LocalReferenceConstraintBase> readOpenMemberConstraint(value: T): Int =
    MemberConstraintApi.Reference(value)

fun readMemberConstraintDelegates(): Int {
    val staticCall: (Int) -> Int = MemberConstraintApi::Struct
    val boundCall: (Int) -> Int = MemberConstraintHost()::Struct
    return staticCall(1) + boundCall(1)
}

class DefaultCarrierSubclass1 : DefaultCarrier1()

class DefaultCarrierSubclass2 : DefaultCarrier2()

class GenericDefaultCarrierSubclass : GenericDefaultCarrier()

class ExternalDefaultCarrierSubclass : ExternalDefaultCarrier()

class ExplicitDefaultCarrierSubclass : ExplicitDefaultCarrier()

class PointerOverride(private val keep: Boolean) : PointerBase() {
    override fun Echo(value: ClrPointer<Unit>): ClrPointer<Unit> =
        if (keep) value else throw IllegalStateException("pointer rejected")
}

fun consumePointers(): Int {
    val pointerProbe = PointerProbe()
    val pointer = pointerProbe.Null()
    pointerProbe.Value = pointerProbe.Echo(pointer)
    val nullablePointer = pointerProbe.EchoNullable(pointerProbe.NullNullable())
    try {
        pointerProbe.OverrideWorks(PointerOverride(false))
        error("expected the pointer override to throw")
    } catch (e: IllegalStateException) { check(e.message == "pointer rejected") }
    return (if (pointerProbe.IsNull(pointerProbe.Value)) 1 else 0) +
        (if (pointerProbe.IsNullVoid(pointerProbe.NullVoid())) 1 else 0) +
        (if (pointerProbe.IsNullNested(pointerProbe.NullNested())) 1 else 0) +
        (if (pointerProbe.IsNullNullable(nullablePointer)) 1 else 0) +
        (if (pointerProbe.IsNullStruct(pointerProbe.NullStruct())) 1 else 0) +
        (if (pointerProbe.OverrideWorks(PointerOverride(true))) 1 else 0)
}

fun consume(): Int {
    val maybe: String? = "x"
    val widget = Widget(3)
    val definitely: String = widget.Echo("x")
    widget.WriteOnly = 42
    check(widget.Value == 42)
    widget.Partial = 41
    widget.Partial++
    check(widget.Partial == 42)
    widget.Value = 5
    widget.Inherited = 11
    widget.Field = 7
    Widget.Global = 8
    widget[2] = 6
    val nested = Widget.Nested()
    val transformed = widget.Apply({ it + 2 }, 4)
    val externalTransformed = widget.ApplyExternal({ it * 3 }, 4)
    val externalGenericTransformed = widget.ApplyExternalGeneric({ it + 5 }, 4)
    val externalArity = widget.ApplyExternalArity({ CrossAssemblyArity1(it + 6) }, 4).Value
    val nullable: String? = widget.MaybeNull(true)
    val required: String = widget.Required()
    var changed = 0
    val subscription = widget.Changed.subscribe { changed = it; it }
    widget.Raise(5)
    subscription.close()
    subscription.close()
    widget.Raise(99)
    val adder: IAdder = widget
    var incremented = 10
    widget.Increment(byref(incremented))
    val shifted = widget + 4
    val staticBump = WidgetExtensions.Bump(widget, 1)
    val globalExtensionBump = widget.GlobalBump(1)
    val globalStaticBump = GlobalWidgetExtensions.GlobalBump(widget, 1)
    val visibility = VisibilityProbe()
    val visibleControl: IVisibleControl = visibility
    val visibleGeneric: IVisibleGeneric<String> = visibility
    val defaultCarrier1: IPublicDefaultSlot = DefaultCarrierSubclass1()
    val defaultCarrier2: IPublicDefaultSlot = DefaultCarrierSubclass2()
    check(DefaultCarrier1().WithDefault() == 107)
    check(defaultCarrier1.WithDefault(3) == 103)
    defaultCarrier1.M()
    defaultCarrier2.M()
    val genericDefaultCarrier: IPublicGenericDefaultSlot<String> = GenericDefaultCarrierSubclass()
    genericDefaultCarrier.Echo("ok")
    val externalDefaultCarrier: IExternalDefaultSlot = ExternalDefaultCarrierSubclass()
    externalDefaultCarrier.Value()
    val explicitDefaultCarrier: IExternalDefaultSlot = ExplicitDefaultCarrierSubclass()
    explicitDefaultCarrier.Value()
    val pointerResult = consumePointers()
    val genericConstraints = ConstraintBox<GoodConstraintSink>().Value +
        StructConstraintBox<Int>().Value +
        EnumConstraintBox<ConstraintKind>().Value +
        ReferenceConstraintBox<String>().Value +
        FreshConstraintBox<LocalDefaultConstraintValue>().Create().value +
        ConstraintApi.Read(ReferenceConstraintBox<String>()) +
        NestedConstraintOuter(LocalReferenceConstraintValue()).NestedConstraintInner(1).read() +
        MemberConstraintApi.Struct(1) +
        MemberConstraintApi.Enum(ConstraintKind.First) +
        MemberConstraintApi.Reference("member") +
        MemberConstraintApi.Fresh<MemberDefaultValue>().Value +
        MemberConstraintApi.NominalStruct(MemberConstraintApi.MemberValue()) +
        MemberConstraintApi.Unmanaged(1) +
        widget.ConstrainedValue(1) +
        readOpenMemberConstraint(LocalReferenceConstraintValue()) +
        readMemberConstraintDelegates()
    return widget.Add(4) + Widget.Twice(5) + definitely.length +
        widget.Value + widget.Inherited + widget.Field + Widget.Global + adder.Add(1) + widget.Identity(2) +
        widget[2] + nested.Triple(2) + transformed + widget.Bump(1) +
        externalTransformed + externalGenericTransformed + externalArity + staticBump + globalExtensionBump + globalStaticBump +
        (nullable?.length ?: 0) + required.length + changed + incremented + shifted.Add(0) +
        visibility.Read() + visibleControl.Read() + (if (visibleGeneric === visibility) 1 else 0) +
        genericConstraints + pointerResult
}

private fun invokeOrFallback(f: () -> Int): Int =
    if (f is kotlin.reflect.KMutableProperty0<*>) f() else kotlin.FunctionMeter<Int>().invoke()

fun main() {
    check(invokeOrFallback { -1 } == 42)
    checkSelectedBaseSlots()
    checkEventPropertySlots()
    check(explicitslotprobe.DefaultOverride().InheritedDefault() == 143)
    checkStructuralEnumeration()
    checkSuspendingEnumeration()
    checkProgressionIdentity()
    checkCountedEndpoints()
    checkRangeMembershipIdentity()
    val both = BothIndependentFaces()
    val legacy: LegacyIndependentFace = both
    val generic: IIndependentFace<Int> = both
    check(legacy.ReadLegacy() + generic.ReadValue() == 42)
    println(consume())
}

private fun checkEventPropertySlots() {
    val source = explicitslotprobe.EventPropertySlotSource()
    var trace = ""
    val first = source.First.subscribe { trace += "first;" }
    val second = source.Second.subscribe { trace += "second;" }
    source.fireFirst()
    check(trace == "first;")
    source.Second()
    check(trace == "first;second;")
    first.close()
    source.fireFirst()
    second.close()
    source.Second()
    check(trace == "first;second;")
}

private class StreamChunk<T> : System.IO.MemoryStream()

private class ProjectedEventOverride : ConstrainedEventBase<StreamChunk<*>>() {
    override val Changed: ClrEvent<System.Action> by clrEvent()
    fun raiseChange() { Changed() }
}

private class InheritedCovariantOverride : InheritingReturnBase() {
    override fun Make(): String = "override"
}

private fun checkSelectedBaseSlots() {
    val split = PropertySlots.SplitCarrier()
    split.Split = 1
    check(split.Split == 42)
    val implementation = ProjectedEventOverride()
    val eventBase: ConstrainedEventBase<StreamChunk<*>> = implementation
    var count = 0
    val subscription = eventBase.Changed.subscribe { count++ }
    implementation.raiseChange()
    check(count == 1)
    subscription.close()
    implementation.raiseChange()
    check(count == 1)

    val methodBase: CovariantReturnBase = InheritedCovariantOverride()
    check(methodBase.Make() == "override")
}

private class KotlinIteratorOverride : SharedIteratorSlot() {
    override fun iterator(): Iterator<String> = listOf("kotlin").iterator()
}

private fun <T> firstBoxable(source: RefLikePermittingSource<T>): T =
    source.iterator().next()

private var parked: Continuation<Unit>? = null
private var supplied: Int? = null

private suspend fun waitForEnumerationResume(value: Int) {
    supplied = value
    suspendCoroutine<Unit> { parked = it }
}

private suspend fun sumAfterResume(input: TypedEnumerable<Int>): Int {
    var sum = 0
    scan@ for (value in input) {
        waitForEnumerationResume(value)
        if (value == 42) continue@scan
        sum += value
    }
    return sum
}

private fun checkSuspendingEnumeration() {
    fun checkResumesAt(points: List<Int>, expected: Int, body: suspend () -> Int) {
        var finished: Int? = null
        body.startCoroutine(object : Continuation<Int> {
            override val context = EmptyCoroutineContext
            override fun resumeWith(result: Result<Int>) { finished = result.getOrThrow() }
        })
        for (point in points) {
            check(finished == null && supplied == point)
            val continuation = checkNotNull(parked)
            parked = null
            continuation.resume(Unit)
        }
        check(parked == null && finished == expected)
    }
    checkResumesAt(listOf(42, 43), 43) { sumAfterResume(RawFirstEnumerable()) }
    checkResumesAt(listOf(Int.MIN_VALUE), 1) {
        var count = 0
        for (value in Int.MIN_VALUE downTo Int.MIN_VALUE) {
            if (++count == 2) break
            waitForEnumerationResume(value)
        }
        count
    }
}

private fun checkProgressionIdentity() {
    val foreign = mutableListOf<Int>()
    for (value in 5 foreignDownTo 1) foreign.add(value)
    check(foreign == listOf(105, 103, 101))
    val standard = mutableListOf<Int>()
    for (value in 5 downTo 1) standard.add(value)
    check(standard == listOf(5, 4, 3, 2, 1))
}

private fun checkCountedEndpoints() {
    var count = 0
    descending@ for (value in Int.MIN_VALUE downTo Int.MIN_VALUE) {
        if (++count == 2) break
        check(value == Int.MIN_VALUE)
        continue@descending
    }
    check(count == 1)
    count = 0
    for (value in Int.MAX_VALUE..Int.MAX_VALUE) {
        if (++count == 2) break
        check(value == Int.MAX_VALUE)
    }
    check(count == 1)
}

private fun checkRangeMembershipIdentity() {
    check(101L in (1L foreignUntil 3L))
    val order = mutableListOf<Int>()
    fun operand(mark: Int, value: Int): Int {
        order.add(mark)
        return value
    }
    check(operand(3, 2) in (operand(1, 1) until operand(2, 3)))
    check(order == listOf(1, 2, 3))
}

private operator fun StringBuilder.iterator(): Iterator<Int> = listOf(1, 2).iterator()
private operator fun IForeignRange.iterator(): Iterator<Int> = listOf(42).iterator()

private fun interface IteratorScan {
    fun run(): Any?
}

private fun <T> makeScan(source: TypedEnumerable<T>): IteratorScan = IteratorScan {
    var result: Any? = null
    for (value in source) result = value
    result
}

private class LocalIterationValue(val number: Int)

private fun checkStructuralEnumeration() {
    check(firstBoxable(RefLikePermittingSource<Int>()) == 0)
    val shared: SharedIteratorSlot = KotlinIteratorOverride()
    check(shared.iterator().next() == "kotlin")
    var dispatched = ""
    for (value in shared) dispatched += value
    check(dispatched == "kotlin")

    val distinct = DistinctIteratorSlot()
    check(distinct.iterator().next() == "pattern")
    val distinctTyped: TypedEnumerable<String> = distinct
    check(distinctTyped.iterator().next() == "typed")

    val structural = StructuralSource()
    var sum = 0
    for (value in structural) sum += value
    check(sum == 3)

    val first = structural.iterator()
    val second = structural.iterator()
    check(first.hasNext() && first.hasNext())
    check(first.next() == 1 && second.next() == 1)
    check(first.next() == 2 && !first.hasNext() && !first.hasNext())
    check(second.next() == 2 && !second.hasNext())

    val competing = StructuralSourceWithOtherFaces()
    check(explicitslotprobe.firstStructuralValue(competing) { it * 2 } == 2)
    var pattern = 0
    for (value in competing) pattern += value
    check(pattern == 3 && competing.iterator().next() == 1)
    val typed: TypedEnumerable<Int> = competing
    var typedSum = 0
    for (value in typed) typedSum += value
    check(typedSum == -1 && typed.iterator().next() == -1)

    val local: TypedEnumerable<LocalIterationValue> = CompetingGenericFaces(LocalIterationValue(42))
    check(local.iterator().next().number == 42)
    var localSum = 0
    for (value in local) localSum += value.number
    check(localSum == 42)

    val constructed = ConstructedStructuralSource<Int, String>("selected base slot")
    val exact = constructed.iterator()
    check(exact.next() == "selected base slot" && !exact.hasNext())

    val headers = HttpRequestMessage().Headers
    headers.Add("A", "1")
    var keys = ""
    for (entry in headers) keys += entry.Key
    check(keys == "A")
    val entries = headers.iterator()
    check(entries.next().Key == "A" && !entries.hasNext())

    val rawFirst = RawFirstEnumerable()
    var rawFirstSum = 0
    for (value in rawFirst) rawFirstSum += value
    check(rawFirstSum == 85 && rawFirst.iterator().next() == 42)
    check(makeScan(CompetingGenericFaces(42)).run() == 42)

    val authored = StringBuilder()
    var authoredSum = 0
    for (value in authored) authoredSum += value
    check(authoredSum == 3 && authored.iterator().next() == 1)

    var foreignRangeSum = 0
    for (value in ForeignRange.Create()) foreignRangeSum += value
    check(foreignRangeSum == 42)
}
