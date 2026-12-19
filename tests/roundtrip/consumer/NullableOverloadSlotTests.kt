import NUnit.Framework.TestAttribute
import kotlin.coroutines.*

private fun <T> localOverloadSlot(marker: OverloadSlotMarker? = null): OverloadSlotResult<T> =
    OverloadSlotResult(marker, "marker")
private fun <T> localOverloadSlot(value: T): OverloadSlotResult<T> = OverloadSlotResult(null, "value")

private class LocalOverloadSlotFactory<T>(val owner: T) {
    fun <M> select(marker: OverloadSlotMarker?): OverloadSlotResult<T> = OverloadSlotResult(marker, "marker")
    fun <M> select(value: M): OverloadSlotResult<T> = OverloadSlotResult(null, "value")
}

private open class LocalInheritedSlotBase<T>(val owner: T) {
    fun select(marker: OverloadSlotMarker?): OverloadSlotResult<T> = OverloadSlotResult(marker, "marker")
}
private class LocalInheritedSlotDerived<T>(owner: T) : LocalInheritedSlotBase<T>(owner) {
    fun select(value: String): String = value
}
private open class LocalInheritedOverloadBase<T>(val owner: T) {
    fun <M> select(marker: OverloadSlotMarker?): OverloadSlotResult<T> = OverloadSlotResult(marker, "marker")
    fun <M> select(value: M): OverloadSlotResult<T> = OverloadSlotResult(null, "value")
}
private class LocalInheritedOverloadDerived : LocalInheritedOverloadBase<Int>(29)

private open class LocalCoincidentBase<T> {
    fun read(specific: String) = 20
    fun read(generic: T) = 10
}
private class LocalCoincidentChild : LocalCoincidentBase<String>()

private open class InlineBase<T> {
    fun read(generic: T) = 1
    inline fun read(specific: () -> Int) = specific()
}
private class InlineChild : InlineBase<() -> Int>()
private fun returnFromInline(): Int {
    InlineChild().read(specific = { return 5 })
    return 6
}

private open class ArrayBase<T>(val fallback: T) {
    fun read(vararg items: Int, useVararg: Int) = items.size
    fun read(generic: T = fallback, useDefault: Int) = (generic as IntArray).size
}
private class ArrayChild : ArrayBase<IntArray>(intArrayOf(1, 2))

private open class JoinBase<T>(val v: T) {
    infix fun join(other: Any?) = v
}
private class FirstJoin : JoinBase<String>("first")
private class SecondJoin : JoinBase<Int>(2)
private interface RootView<T> { fun read(): T }
private interface LeftView<T> : RootView<T>
private interface RightView<T> : RootView<T>
private interface BothViews<T> : LeftView<T>, RightView<T>
private class BothImpl : BothViews<Int> { override fun read() = 3 }

private suspend fun <T> localSuspendingOverload(marker: OverloadSlotMarker?): OverloadSlotResult<T> =
    OverloadSlotResult(marker, "marker")
private suspend fun <T> localSuspendingOverload(value: T): OverloadSlotResult<T> = OverloadSlotResult(null, "value")

private suspend fun <T> suspendedOverloadSlot(context: CoroutineContext, remote: Boolean): OverloadSlotResult<T> {
    val result = if (remote) remoteOverloadSlot<T>(context[OverloadSlotMarker])
        else localOverloadSlot<T>(context[OverloadSlotMarker])
    suspendCoroutine<Unit> { it.resume(Unit) }
    return result
}

class NullableOverloadSlotTests {
    @TestAttribute
    fun namedArgumentsSelectDistinctInheritedDeclarationsAfterSubstitution() {
        val local = LocalCoincidentChild()
        val remote = RemoteCoincidentChild()
        check(local.read(generic = "a") == 10)
        check(local.read(specific = "b") == 20)
        check(remote.read(generic = "a") == 10)
        check(remote.read(specific = "b") == 20)
        check(InlineChild().read(generic = { 4 }) == 1)
        check(returnFromInline() == 5)
        check(ArrayChild().read(useDefault = 0) == 2)
        check(ArrayChild().read(useVararg = 0) == 0)
        check((FirstJoin() join SecondJoin().join(1)) == "first")
        val projected: BothViews<*> = BothImpl()
        check(projected.read() == 3)
    }

    @TestAttribute
    fun localOverloadsUseSelectedParameterSlots() {
        val marker = OverloadSlotElement()
        val context: CoroutineContext = marker
        val selected = localOverloadSlot<String>(context[OverloadSlotMarker])
        check(selected.marker === marker)
        check(selected.selected == "marker")
        check(localOverloadSlot<Int>(EmptyCoroutineContext[OverloadSlotMarker]).marker == null)
        check(localOverloadSlot<String>("text").selected == "value")
        check(localOverloadSlot<Int>(23).selected == "value")
    }

    @TestAttribute
    fun importedOverloadsKeepSelectionDespiteReverseDeclarationOrder() {
        val marker = OverloadSlotElement()
        val context: CoroutineContext = marker
        val selected = remoteOverloadSlot<String>(context[OverloadSlotMarker])
        check(selected.marker === marker)
        check(selected.selected == "marker")
        check(remoteOverloadSlot<Int>(EmptyCoroutineContext[OverloadSlotMarker]).marker == null)
        check(remoteOverloadSlot<String>("text").selected == "value")
        check(remoteOverloadSlot<Int>(23).selected == "value")
        check(remoteTextResult<Int> { "ok" } == "ok")
        check(remoteTextResult<Int> { null } == "absent")
        check(remoteIntResult<Int> { 42 } == 42)
        check(remoteIntResult<Int> { null } == -1)
    }

    @TestAttribute
    fun memberOverloadsPreserveOwnerAndMethodFrames() {
        val marker = OverloadSlotElement()
        val context: CoroutineContext = marker
        val local = LocalOverloadSlotFactory(17)
        val remote = RemoteOverloadSlotFactory("owner")
        check(local.select<String>(context[OverloadSlotMarker]).marker === marker)
        check(remote.select<Int>(context[OverloadSlotMarker]).marker === marker)
        check(local.select<String>("value").selected == "value")
        check(remote.select<Int>(23).selected == "value")
        check(local.owner == 17)
        check(remote.owner == "owner")
        val inheritedLocal = LocalInheritedSlotDerived(19)
        val inheritedRemote = RemoteInheritedSlotDerived("remote")
        check(inheritedLocal.select(context[OverloadSlotMarker]).marker === marker)
        check(inheritedRemote.select(context[OverloadSlotMarker]).marker === marker)
        check(inheritedLocal.select(EmptyCoroutineContext[OverloadSlotMarker]).marker == null)
        check(inheritedRemote.select(EmptyCoroutineContext[OverloadSlotMarker]).marker == null)
        check(inheritedLocal.select("local sibling") == "local sibling")
        check(inheritedRemote.select("remote sibling") == "remote sibling")
        val bound: (OverloadSlotMarker?) -> OverloadSlotResult<String> = inheritedRemote::select
        val unbound: (RemoteInheritedSlotDerived<String>, OverloadSlotMarker?) -> OverloadSlotResult<String> =
            RemoteInheritedSlotDerived<String>::select
        val owner: (RemoteInheritedSlotDerived<String>) -> String = RemoteInheritedSlotDerived<String>::owner
        check(bound(marker).marker === marker)
        check(unbound(inheritedRemote, marker).marker === marker)
        check(owner(inheritedRemote) == "remote")
        check(inheritedLocal.owner == 19)
        check(inheritedRemote.owner == "remote")
        val overloadedLocal = LocalInheritedOverloadDerived()
        val overloadedRemote = RemoteInheritedOverloadDerived()
        check(overloadedLocal.select<String>(context[OverloadSlotMarker]).marker === marker)
        check(overloadedRemote.select<String>(context[OverloadSlotMarker]).marker === marker)
        check(overloadedLocal.select<String>("value").selected == "value")
        check(overloadedRemote.select<Int>(7).selected == "value")
        check(overloadedLocal.owner == 29)
        check(overloadedRemote.owner == 31)
    }

    @TestAttribute
    fun suspendedCallersProjectNullableGenericResultsBeforeArguments() {
        val marker = OverloadSlotElement()
        var completions = 0
        val block: suspend () -> Unit = {
            check(suspendedOverloadSlot<String>(marker, false).marker === marker)
            check(suspendedOverloadSlot<Int>(marker, true).marker === marker)
            check(suspendedOverloadSlot<String>(EmptyCoroutineContext, false).marker == null)
            check(suspendedOverloadSlot<Int>(EmptyCoroutineContext, true).marker == null)
            check(localSuspendingOverload<String>(marker[OverloadSlotMarker]).marker === marker)
            check(remoteSuspendingOverload<Int>(marker[OverloadSlotMarker]).marker === marker)
            check(localSuspendingOverload<Int>(EmptyCoroutineContext[OverloadSlotMarker]).marker == null)
            check(remoteSuspendingOverload<String>(EmptyCoroutineContext[OverloadSlotMarker]).marker == null)
            check(localSuspendingOverload<Int>(7).selected == "value")
            check(remoteSuspendingOverload<String>("value").selected == "value")
        }
        block.startCoroutine(object : Continuation<Unit> {
            override val context: CoroutineContext = EmptyCoroutineContext
            override fun resumeWith(result: Result<Unit>) { result.getOrThrow(); completions++ }
        })
        check(completions == 1)
    }
}
