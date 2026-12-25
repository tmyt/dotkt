import NUnit.Framework.TestAttribute
import fieldprojection.FieldBox
import fieldprojection.FieldMiddle
import fieldprojection.CovariantFieldBox
import fieldprojection.ReadonlyFieldBox
import fieldprojection.RestrictedFieldBox
import fieldprojection.readField
import fieldprojection.initializedProjectedField
import fieldprojection.updateField
import fieldprojection.writeRestrictedField
import fieldprojection.topLevelReadOnly
import fieldprojection.topLevelWritable
import fieldprojection.topLevelRestricted
import fieldprojection.writeTopLevelRestricted
import kotlin.clr.byref

private fun checkReferencedStarFieldReferences(box: FieldBox<*>) {
    check(box::value.get() == box.value)
    check(FieldBox<*>::value.get(box) == box.value)
}

private fun <T> checkReferencedExactFieldReferences(box: FieldBox<T>, next: T) {
    val bound = box::value
    val unbound = FieldBox<T>::value
    val initial = box.value
    check(bound.get() == initial)
    bound.set(next)
    check(unbound.get(box) == next)
    unbound.set(box, initial)
    check(box.value == initial && bound.get() == initial)
}

class ReferencedProjectedClrFieldTests {
    @TestAttribute fun referencedStarFieldReadsPreserveNativeInstantiations() {
        val text = FieldBox("reference")
        val number = FieldBox(42)
        val nullable = FieldBox<Int?>(null)
        val textView: FieldBox<*> = text
        val numberView: FieldBox<*> = number
        val nullableView: FieldBox<*> = nullable
        val sequenceView: FieldBox<out CharSequence> = text
        check(sequenceView.value.length == 9)
        check(textView.value === text.value && readField(text) == "reference")
        check(textView === text && textView.value === text.value)
        check(numberView.value == 42 && readField(number) == 42)
        checkReferencedStarFieldReferences(textView)
        checkReferencedStarFieldReferences(numberView)
        checkReferencedExactFieldReferences(text, "changed")
        checkReferencedExactFieldReferences(number, 73)
        check(number.extensionValue("ext") == 3 && initializedProjectedField == 45)
        check(nullableView.value == null && readField(nullable) == null)
        val readonly: ReadonlyFieldBox<*> = ReadonlyFieldBox(43)
        check(readonly.value == 43)
    }

    @TestAttribute fun referencedProjectedWritesRemainVisibleThroughOtherViews() {
        val importedInline = FieldBox(23)
        check(updateField(importedInline) { value, seed -> value + seed } == 42)
        check(importedInline.value == 42)

        val concrete = FieldBox<Any?>("before")
        val writer: FieldBox<in String> = concrete
        val reader: FieldBox<out Any?> = concrete
        writer.value = "after"
        check(concrete.value == "after" && reader.value == "after" && readField(concrete) == "after")
        val nullable = FieldBox<Int?>(null)
        val nullableWriter: FieldBox<in Int?> = nullable
        nullableWriter.value = 44
        check(readField(nullable) == 44)
        nullableWriter.value = null
        check(readField(nullable) == null)
        val restricted = RestrictedFieldBox<Any?>("before")
        writeRestrictedField(restricted, "after")
        val restrictedView: RestrictedFieldBox<*> = restricted
        check(restrictedView.value == "after")

        check(topLevelReadOnly == 42)
        check(System.Threading.Volatile.Read(byref(topLevelReadOnly)) == 42)
        topLevelWritable = 43
        check(topLevelWritable == 43)
        writeTopLevelRestricted(44)
        check(topLevelRestricted == 44)
    }

    @TestAttribute fun referencedDeclarationSiteVarianceReadsTheNativeField() {
        val exact = CovariantFieldBox("covariant")
        val wide: CovariantFieldBox<Any?> = exact
        val projected: CovariantFieldBox<*> = exact
        check(exact.value == "covariant" && wide.value == "covariant" && projected.value == "covariant")
        val number: CovariantFieldBox<Any?> = CovariantFieldBox(42)
        check(number.value == 42)
    }

    @TestAttribute fun inheritedFieldsKeepTheirActualDeclaringConstruction() {
        val concrete = FieldMiddle<Int, String>("base")
        val projected: FieldMiddle<*, *> = concrete
        check(projected.value == "base")
        val writable = FieldMiddle<Int, Any?>("before")
        val writer: FieldMiddle<*, in String> = writable
        writer.value = "after"
        check(writable.value == "after" && (writable as FieldBox<*>).value == "after")
    }
}
