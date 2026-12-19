import callableScope.CopyValue
import callableScope.FieldCopyValue
import callableScope.FrameTwin
import callableScope.NestedFrameTwin
import callableScope.PlainFrame
import callableScope.storageFrameValue
import callableScope.fromA
import callableScope.fromB
import callableScope.liftedFromA
import callableScope.liftedFromB
import callableScope.FieldTwin
import callableScope.GenericTwin
import callableScope.StaticNest
import callableScope.StaticTwin
import callableScope.representationA
import callableScope.representationB
import callableScope.isProducerCompanion
import callableScope.localCompanion
import callableScope.producerCompanion
import kotlin.coroutines.Continuation
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.startCoroutine
import kotlin.coroutines.intrinsics.otherInlineOverload
import kotlin.coroutines.intrinsics.suspendCoroutineUninterceptedOrReturn
import kotlin.coroutines.inlineOverload
import kotlin.coroutines.ordinaryOverload
import kotlin.coroutines.standardBlock
import kotlin.coroutines.suspendCoroutine

private interface LocalResource : System.IDisposable
private interface CombinedResource : callableScope.RemoteResource, LocalResource
private class Resource : CombinedResource {
    var calls = 0
    override fun Dispose() { calls++ }
}

private fun runSuspended(invoke: suspend () -> Int): Int {
    var completed: Int? = null
    invoke.startCoroutine(object : Continuation<Int> {
        override val context = EmptyCoroutineContext
        override fun resumeWith(result: Result<Int>) { completed = result.getOrThrow() }
    })
    return checkNotNull(completed)
}

private suspend fun importedInline(): Int {
    return suspendCoroutine(90) { return it + 1 }
}

private suspend fun otherImportedInline(): Int {
    return suspendCoroutineUninterceptedOrReturn(110) { return it + 1 }
}

private inline fun <T> retain(x: () -> T): T = x()

fun main() {
    val value = defaultValue()
    check(retain { value } === value && inlineValue { 41 }.value == 41)
    check(value.value == 23 && readItem(long(value)) === value && long.Nested(value).item === value)
    val resource = Resource()
    callableScope.releaseInProducer(resource)
    val local: LocalResource = resource
    local.Dispose()
    val native: System.IDisposable = resource
    native.Dispose()
    check(resource.calls == 3)

    check(runSuspended { inlineOverload() } == 81)
    check(runSuspended { importedInline() } == 91)
    check(runSuspended { otherInlineOverload() } == 101)
    check(runSuspended { otherImportedInline() } == 111)
    check(callableScope.userCode() == 42 && 'a'.code == 97)
    check(runSuspended { ordinaryOverload() } == 717)
    check(runSuspended { suspendCoroutine(98) } == 99)
    check(runSuspended { standardBlock(731) } == 731)
    checkSelectedMapIterators()
    checkOrdinaryMapIterators()
    checkSelectedIteratorValues()
    check(CopyValue(42).copy().value == 42)
    check(FieldCopyValue(43).copy().value == 43)
    check(fromA { it + 1 } == 23)
    check(fromB { it + 1 } == 45)
    check(liftedFromA(1) == 11)
    check(liftedFromB(2) == 22)
    check(representationA() == 63)
    check(representationB() == 123)
    check(isProducerCompanion(producerCompanion()))
    check(!isProducerCompanion(localCompanion()))
    check(GenericTwin.companionValue() == 31)
    check(StaticTwin.staticValue() == 32)
    val property = GenericTwin.Companion::companionProperty
    check(property.get() == 34)
    val ordinary = GenericTwin.Companion::companionValue
    check(ordinary() == 31)
    val selected: suspend (Int) -> Int = GenericTwin.Companion::companionSuspended
    check(runSuspended { selected(2) } == 33)
    val static: suspend (Int) -> Int = StaticTwin::staticSuspended
    check(runSuspended { static(3) } == 35)
    val projected: FieldTwin<*> = FieldTwin("producer-a")
    check(projected.value == "producer-a")
    check(StaticNest.Nested.field == 37)
    StaticNest.Nested.field = 38
    check(StaticNest.Nested.field == 38)
    val frame = FrameTwin<Int>(41)
    val values = arrayOf(0)
    frame.setFirst(values, 42)
    check(frame.value == 41 && values[0] == 42 && storageFrameValue() == 43)
    check(PlainFrame<String>().run { 44 } == 44)
    val nested: NestedFrameTwin<String>.Child<Int> = NestedFrameTwin("producer-a").Child(45)
    check(nested.read() == ("producer-a" to 45))
}
