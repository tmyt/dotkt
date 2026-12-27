package roundtriptests.protectedfamily

import ProtectedDefaultAccess.GenericBase
import kotlin.clr.ClrRef
import kotlin.clr.byref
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
    fun <U, D : ProjectedNativeField<U>> writeAcross(other: D, value: U) { other.Value = value }
    fun <U, D : ProjectedNativeField<U>> verifyAddressAcross(other: D, value: U) =
        verifyAliasedStorage(byref(other.Value), byref(other.Value), value) { other.readExact() }
}

private fun addToProjectedField(location: ClrRef<Int>) { location.value += 11 }

private class ProjectedKotlinField<out T>(val witness: T) : FamilyDerived<String>("storage") {
    fun <U, D : ProjectedKotlinField<U>> updateOther(other: D) { addToProjectedField(byref(other.raw)) }
}

internal fun checkProjectedProtectedStorage() {
    val caller = ProjectedNativeField("caller")
    val receiver = ProjectedNativeField<Int?>(null)
    check(caller.readAcross(receiver) == null)
    caller.writeAcross(receiver, 41)
    caller.verifyAddressAcross(receiver, 42)
    check(receiver.readExact() == 41 && caller.readExact() == "caller")

    val source = ProjectedKotlinField(13)
    val wider: ProjectedKotlinField<Any> = ProjectedKotlinField("actual")
    source.updateOther<Any, ProjectedKotlinField<Any>>(wider)
    check(wider.alias() == 47 && source.alias() == 36)
}
