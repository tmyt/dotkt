package roundtriptests.protectedfamily

import NUnit.Framework.TestAttribute
import kotlin.clr.ClrRef
import kotlin.clr.byref
import roundtrip.protectedfamily.FamilyBase
import roundtrip.protectedfamily.FamilyDerived
import roundtrip.protectedfamily.FamilyCaptureBox

class ImportedFamily<T>(value: T) : FamilyDerived<T>(value) {
    fun imported(): Int { index = 23; raw = 29; return index + raw }
    fun importedAlias(): Int { val self = this; return self.index + self.raw }
    fun importedCapture(): () -> Int { val delta = 1; return { index + raw + delta } }
    fun importedInline(touch: () -> Unit): () -> Int = capturedInline { touch() }
    fun importedBound(): () -> Int = this::read
    fun inheritedBaseBound(): () -> Int = this::stable
    fun importedStarCall(box: FamilyCaptureBox<*>): Any? = takeBox(box)
    fun importedAliasStarCall(box: FamilyCaptureBox<*>): Any? { val self = this; return self.takeBox(box) }
    fun <D : ImportedFamily<T>> importedViaBound(other: D): Int = other.index + other.raw
    fun <U, D : ImportedFamily<U>> incrementAcrossBound(other: D): Int {
        other.raw += 7
        return other.raw
    }
    fun importedFunctions(): Int = transform { it + raw } + callback()
    override fun read(): Int = super.read() + 1000
}

private fun incrementLocation(location: ClrRef<Int>) { location.value += 11 }

open class PlainFamily {
    @kotlin.clr.ClrField protected var number = 19
    fun <T, D : GenericFamily<T>> update(other: D): Int {
        other.number += 1
        return other.number
    }
}

class GenericFamily<T> : PlainFamily()

open class FixedFamily(value: String) : FamilyDerived<String>(value) {
    fun <D : FixedFamily> incrementAddressViaBound(other: D): Int {
        incrementLocation(byref(other.raw))
        return other.raw
    }
}

private fun <T> checkImportedFamily(value: T) {
    val imported = ImportedFamily(value)
    check(imported.payload == value && imported.ordinary() == 38)
    check(imported.alias() == 38 && imported.captured()() == 39 && imported.viaBound(imported) == 38)
    check(imported.functions() == 56)
    check(imported.imported() == 52 && imported.importedAlias() == 52)
    check(imported.importedCapture()() == 53 && imported.importedViaBound(imported) == 52)
    check(imported.importedFunctions() == 75)
    check(imported.virtualRead() == 1152 && imported.bound()() == 1152 && imported.importedBound()() == 1152)
    check(imported.inheritedBound()() == 52 && imported.inheritedBaseBound()() == 52)
    check(imported.across(FamilyDerived("other construction")) == 36)
    val box = FamilyCaptureBox(value)
    check(imported.starCall(box) == value && imported.aliasedStarCall(box) == value)
    check(imported.capturedStarCall(box)() == value)
    check(imported.importedStarCall(box) == value && imported.importedAliasStarCall(box) == value)
    var calls = 0
    val deferred = imported.importedInline { calls++ }
    check(calls == 0 && deferred() == 52 && calls == 1)
}

class ProtectedFamilyAccessTests {
    @TestAttribute fun referencedProtectedFamilyAndGenuineInlineAccessKeepTheirContracts() {
        checkImportedFamily("reference")
        checkImportedFamily(47)
        checkImportedFamily<Int?>(null)
        val reference: FamilyBase<String> = ImportedFamily("base")
        check(reference.virtualRead() == 1136)
        protectedFieldBoundsKeepTheirActualReceiverAndStorage()
        checkProtectedInlinePublication()
    }

    private fun protectedFieldBoundsKeepTheirActualReceiverAndStorage() {
        checkProjectedProtectedStorage()
        check(PlainFamily().update(GenericFamily<String>()) == 20)
        val strings = ImportedFamily("caller")
        val numbers = ImportedFamily(13)
        check(strings.incrementAcrossBound(numbers) == 26)
        check(numbers.importedViaBound(numbers) == 43 && strings.importedViaBound(strings) == 36)

        val fixed = FixedFamily("caller")
        val other = FixedFamily("other")
        check(fixed.incrementAddressViaBound(other) == 30 && other.alias() == 47 && fixed.alias() == 36)
    }
}
