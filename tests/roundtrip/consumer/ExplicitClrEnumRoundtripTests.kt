package roundtrip.consumer

import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import NUnit.Framework.TestAttribute
import roundtrip.clrenum.OrderedCode
import roundtrip.clrenum.RoundtripAccess
import roundtrip.clrenum.classifyOrderedCode
import roundtrip.clrenum.importedFolderDefault
import System.Convert

private fun <T : Enum<T>> consumedEnumOrdinal(value: T): Int = value.ordinal

class ExplicitClrEnumRoundtripTests {
    @TestAttribute
    fun orderedValuesAndPhysicalConstantsSurviveDllToKlibRoundtrip() {
        assertEquals(40, Convert.ToInt32(importedFolderDefault()))
        val values = OrderedCode.values()
        val negative: Any = OrderedCode.NEGATIVE
        check(negative === values[1] && negative !== values[0])
        assertEquals("FIRST", values[0].name)
        assertEquals("NEGATIVE", values[1].name)
        assertEquals("ZERO", values[2].name)
        val reifiedValues = enumValues<OrderedCode>()
        assertEquals("FIRST", reifiedValues[0].name)
        assertEquals("NEGATIVE", reifiedValues[1].name)
        assertEquals("ZERO", reifiedValues[2].name)
        assertEquals(0, OrderedCode.FIRST.ordinal)
        assertEquals(1, OrderedCode.NEGATIVE.ordinal)
        assertEquals(2, OrderedCode.ZERO.ordinal)
        assertEquals(0, consumedEnumOrdinal(OrderedCode.FIRST))
        assertEquals(1, consumedEnumOrdinal(OrderedCode.NEGATIVE))
        assertEquals(-2, OrderedCode.FIRST.compareTo(OrderedCode.ZERO))
        assertEquals("NEGATIVE", OrderedCode.valueOf("NEGATIVE").name)
        val numericName = try {
            OrderedCode.valueOf("10")
            "accepted"
        } catch (e: IllegalArgumentException) {
            "rejected"
        }
        assertEquals("rejected", numericName)
        val reifiedNumericName = try {
            enumValueOf<OrderedCode>("10")
            "accepted"
        } catch (e: IllegalArgumentException) {
            "rejected"
        }
        assertEquals("rejected", reifiedNumericName)
        assertEquals("negative", classifyOrderedCode(OrderedCode.NEGATIVE))
        assertEquals(526, OrderedCode.Companion.marker())

        val access = RoundtripAccess.READ or RoundtripAccess.WRITE
        assertEquals(RoundtripAccess.READ_WRITE, access)
        assertEquals(true, RoundtripAccess.READ in access)
    }
}
