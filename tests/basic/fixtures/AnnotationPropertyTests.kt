import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import kotlin.clr.ClrField

annotation class UserAnnotationLabel(val value: String, val code: Int = 7)
annotation class UserAnnotationArrays(val names: Array<String>, val counts: IntArray)
annotation class UserAnnotationTags(vararg val tags: String)
annotation class UserAnnotationTypes(val nested: UserAnnotationLabel, val kind: DeprecationLevel)
annotation class UserFieldAnnotation(@ClrField val value: String)

@Retention(AnnotationRetention.BINARY)
@Target(AnnotationTarget.VALUE_PARAMETER)
annotation class SelfAppliedLabel(@SelfAppliedLabel(42) val value: Int)

@Retention(AnnotationRetention.BINARY)
@Target(AnnotationTarget.VALUE_PARAMETER)
annotation class FirstMutualLabel(@SecondMutualLabel(12) val value: Int)

@Retention(AnnotationRetention.BINARY)
@Target(AnnotationTarget.VALUE_PARAMETER)
annotation class SecondMutualLabel(@FirstMutualLabel(24) val value: Int)

class AnnotationPropertyTests {
    @TestAttribute
    fun constructorParametersKeepSelfAndMutuallyAppliedAnnotations() {
        fun parameterAttribute(owner: System.Type, attribute: System.Type): Any =
            owner.GetConstructors()[0].GetParameters()[0].GetCustomAttributes(attribute, false)[0]

        val self = SelfAppliedLabel::class as System.Type
        val first = FirstMutualLabel::class as System.Type
        val second = SecondMutualLabel::class as System.Type
        assertEquals(42, (parameterAttribute(self, self) as SelfAppliedLabel).value)
        assertEquals(12, (parameterAttribute(first, second) as SecondMutualLabel).value)
        assertEquals(24, (parameterAttribute(second, first) as FirstMutualLabel).value)
    }

    @TestAttribute
    fun scalarPropertiesKeepTheirSourceGetterIdentity() {
        val label = UserAnnotationLabel("value")
        assertEquals("value", label.value)
        assertEquals(7, label.code)
        assertEquals(13, UserAnnotationLabel("explicit", 13).code)
    }

    @TestAttribute
    fun arrayPropertiesKeepTheirSourceElementTypes() {
        val label = UserAnnotationArrays(arrayOf("first", "second"), intArrayOf(3, 5))
        assertEquals(2, label.names.size)
        assertEquals("second", label.names[1])
        assertEquals(2, label.counts.size)
        assertEquals(5, label.counts[1])
        assertEquals("second", UserAnnotationTags("first", "second").tags[1])
    }

    @TestAttribute
    fun annotationAndEnumPropertiesKeepTheirDeclaredTypes() {
        val label = UserAnnotationTypes(UserAnnotationLabel("nested"), DeprecationLevel.WARNING)
        assertEquals("nested", label.nested.value)
        assertEquals(DeprecationLevel.WARNING, label.kind)
    }

    @TestAttribute
    fun stdlibAnnotationPropertiesUseTheSameAccessorContract() {
        val deprecated = Deprecated("message")
        assertEquals("message", deprecated.message)
        assertEquals("", deprecated.replaceWith.expression)
        assertEquals("imported", ReplaceWith("expression", "imported").imports[0])
    }

    @TestAttribute
    fun propertyReferencesBindTheAnnotationAccessor() {
        val getter: (UserAnnotationLabel) -> String = UserAnnotationLabel::value
        assertEquals("referenced", getter(UserAnnotationLabel("referenced")))
    }

    @TestAttribute
    fun explicitClrFieldKeepsItsFieldAccess() {
        assertEquals("field", UserFieldAnnotation("field").value)
    }
}
