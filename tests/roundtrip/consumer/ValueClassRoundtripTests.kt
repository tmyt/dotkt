import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert
import roundtrip.valueclass.FieldToken
import roundtrip.valueclass.TokenBase
import roundtrip.valueclass.projectedToken
import roundtrip.valueclass.tokenOf
import roundtrip.valueclass.tokenValue

class ValueClassRoundtripTests {
    @TestAttribute
    fun nonPublicUnderlyingPropertyMetadata() {
        val token = tokenOf(21)
        ClassicAssert.AreEqual(22, token.computed)
        ClassicAssert.AreEqual(42, token.doubled())
        ClassicAssert.AreEqual(42, tokenValue(token))
        ClassicAssert.AreEqual("selected", (projectedToken().value as TokenBase).text)
        ClassicAssert.AreEqual(17, FieldToken(17).raw)
    }
}
