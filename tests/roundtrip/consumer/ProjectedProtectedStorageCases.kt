package roundtriptests.protectedfamily

import ProtectedDefaultAccess.GenericBase
import kotlin.clr.ClrRef
import kotlin.clr.byref
import kotlin.coroutines.Continuation
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.resume
import kotlin.coroutines.startCoroutine
import kotlin.coroutines.suspendCoroutine
import roundtrip.protectedfamily.FamilyDerived

private fun <T> verifyAliasedStorage(first: ClrRef<T>, second: ClrRef<T>, value: T, observe: () -> T) {
    val previous = second.value
    first.value = value
    check(second.value == value && observe() == value)
    second.value = previous
    check(first.value == previous)
}

private class ProjectedNativeField<T>(value: T) : GenericBase<T>(value) {
    fun readExact(): T = Value
    fun <U, D : ProjectedNativeField<U>> readAcross(other: D): U = other.Value
    fun <U, D : ProjectedNativeField<U>> captureAcross(other: D): () -> U = { other.Value }
    fun fixedRead(other: ProjectedNativeField<Int?>): Int = other.Frozen
    fun <U, D : ProjectedNativeField<U>> writeAcross(other: D, value: U) { other.Value = value }
    fun <U, D : ProjectedNativeField<U>> verifyAddressAcross(other: D, value: U) =
        verifyAliasedStorage(byref(other.Value), byref(other.Value), value) { other.readExact() }
    fun counterValue(): Int = Counter.Number
    suspend fun <U, D : ProjectedNativeField<U>> changeAfterSuspend(other: D, wait: suspend () -> Int) {
        setProjectedCounter(byref(other.Counter.Number), wait())
    }
}

private fun addToProjectedField(location: ClrRef<Int>) { location.value += 11 }
private fun setProjectedCounter(location: ClrRef<Int>, value: Int) { location.value = value }

private class ProjectedKotlinField<out T>(val witness: T) : FamilyDerived<String>("storage") {
    fun <U, D : ProjectedKotlinField<U>> updateOther(other: D) { addToProjectedField(byref(other.raw)) }
}

private open class StorageConstraintBase
private interface StorageConstraintMark
private class StorageItem<T> : StorageConstraintBase(), StorageConstraintMark

private class ConstrainedStorage<T>(value: T) : GenericBase<T>(value)
    where T : StorageConstraintBase, T : StorageConstraintMark {
    fun <U, D : ConstrainedStorage<U>> verify(other: D, value: U)
        where U : StorageConstraintBase, U : StorageConstraintMark =
        verifyAliasedStorage(byref(other.Value), byref(other.Value), value) { other.readExact() }

    fun readExact(): T = Value
}

private fun projectedConstruction(value: StorageItem<*>) = ConstrainedStorage(value)

internal fun checkProjectedProtectedStorage() {
    val caller = ProjectedNativeField("caller")
    val receiver = ProjectedNativeField<Int?>(null)
    check(caller.readAcross(receiver) == null)
    caller.writeAcross(receiver, 41)
    caller.verifyAddressAcross(receiver, 42)
    check(receiver.readExact() == 41 && caller.readExact() == "caller")
    check(caller.captureAcross(receiver)() == 41 && caller.fixedRead(receiver) == 17)

    var result: Result<Unit>? = null
    var pending: Continuation<Int>? = null
    val change: suspend () -> Unit = { caller.changeAfterSuspend(receiver) { suspendCoroutine { pending = it } } }
    change.startCoroutine(Continuation(EmptyCoroutineContext) { result = it })
    check(result == null && receiver.counterValue() == 0)
    pending!!.resume(73)
    check(result!!.isSuccess && receiver.counterValue() == 73)

    val item = StorageItem<Int>()
    check(projectedConstruction(item).readExact() === item)
    val typed = ConstrainedStorage(item)
    ConstrainedStorage(StorageItem<String>()).verify(typed, StorageItem<Int>())
    check(typed.readExact() === item)

    val source = ProjectedKotlinField(13)
    val wider: ProjectedKotlinField<Any> = ProjectedKotlinField("actual")
    source.updateOther<Any, ProjectedKotlinField<Any>>(wider)
    check(wider.alias() == 47 && source.alias() == 36)
}
