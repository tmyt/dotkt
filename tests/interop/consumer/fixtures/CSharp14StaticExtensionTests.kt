import CSharp14StaticExtensions.*
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals

class CSharp14StaticExtensionTests {
    @TestAttribute
    fun staticExtensionMethodsAndProperties() {
        assertEquals(42, Alpha.Answer())
        assertEquals(84, Beta.Answer())
        assertEquals(1, Alpha.Pick("a"))
        assertEquals(2, Beta.Pick("b"))
        val answer: () -> Int = Alpha::Answer
        assertEquals(42, answer())
        assertEquals(3, Alpha.Select(3))
        assertEquals("selected", Alpha.Select("selected"))
        val echo: (String) -> String = Alpha::Echo
        assertEquals("referenced", echo("referenced"))
        assertEquals("alpha", Alpha.Label)
        Alpha.Mutable = 9
        assertEquals(9, Alpha.Mutable)
        val mutable = Alpha::Mutable
        assertEquals(9, mutable.get())
        mutable.set(11)
        assertEquals(11, Alpha.Mutable)
        assertEquals("ComparableValue", GenericTarget.TypeName<ComparableValue>())
    }
}
