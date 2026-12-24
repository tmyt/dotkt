// Kotlin full casing uses pinned Unicode data; explicitly projected CLR calls
// and single-character upper/lower primitives remain native operations.
@file:Suppress("DEPRECATION", "DEPRECATION_ERROR")
import kotlin.text.unicode.*
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import NUnit.Framework.Legacy.ClassicAssert.IsTrue as assertTrue

class CharacterAndCaseMappingTests {
    @TestAttribute
    @OptIn(ExperimentalUnicodeApi::class)
    fun charOps() {
        assertTrue('\u0345'.toCodePoint().isLowerCase())
        assertTrue('\u2160'.toCodePoint().isUpperCase())
        assertTrue("\uD801\uDC00".codePointAt(0).isUpperCase())
        val c = 'a'
        assertTrue(c.isLetter())            // true
        assertTrue('7'.isDigit())           // true
        assertTrue(' '.isWhitespace())      // true
        assertTrue(c.isLetterOrDigit())     // true
        assertEquals('A', c.uppercaseChar()) // A
        assertEquals('z', 'Z'.lowercaseChar()) // z
        assertTrue('Q'.isUpperCase())       // true
        assertTrue(c.isLowerCase())         // true
        assertEquals(97, c.code)            // 97  (Char -> Int code point)
        assertEquals('b', 98.toChar())      // b   (Int -> Char)
    }

    @TestAttribute
    fun fullUnicodeCasing() {
        assertEquals("SS", "ß".uppercase())
        assertEquals("STRASSE", "straße".uppercase())
        assertEquals("FFI", "\uFB03".uppercase())
        assertEquals("SS", 'ß'.uppercase())
        assertEquals("FFI", '\uFB03'.uppercase())
        assertEquals("ABC", "abc".uppercase())
        assertEquals("hello", "HELLO".lowercase())
        assertEquals("i\u0307", "\u0130".lowercase())
        assertEquals("i\u0307", '\u0130'.lowercase())
        assertEquals("ος", "ΟΣ".lowercase())
        assertEquals("οσα", "ΟΣΑ".lowercase())
        assertEquals("σ", "Σ".lowercase())
        assertEquals("a\u0301ς'", "A\u0301Σ'".lowercase())
        assertEquals("aσ\u0301b", "AΣ\u0301B".lowercase())
        assertEquals("aς\uA7D1", "AΣ\uA7D1".lowercase())
        assertEquals("\u0345σ", "\u0345Σ".lowercase())
        assertEquals("Ss", 'ß'.titlecase())
        assertEquals("Ffi", '\uFB03'.titlecase())
        assertEquals("\u02BCN", '\u0149'.titlecase())
        assertEquals("\u01C5", '\u01C6'.titlecase())
        assertEquals('\u01C5', '\u01C6'.titlecaseChar())
        assertEquals("\u10D0", '\u10D0'.titlecase())
        // A later Unicode addition must not silently enter the pinned table.
        assertEquals("\uA7D1", "\uA7D1".uppercase())
        assertEquals("\uA7D1", '\uA7D1'.uppercase())
        assertEquals('\uA7D1', '\uA7D1'.titlecaseChar())
        assertEquals("I", '\u0131'.uppercase())
        assertEquals('I', '\u0131'.titlecaseChar())

        val upper = System.Char.ConvertFromUtf32(0x10400)
        val lower = System.Char.ConvertFromUtf32(0x10428)
        assertEquals(upper, lower.uppercase())
        assertEquals(lower, upper.lowercase())
        assertEquals(lower + "ς", (upper + "Σ").lowercase())
        assertEquals("aσ" + lower, ("AΣ" + upper).lowercase())
        val malformed = charArrayOf(0xd800.toChar(), 'a', 0xdc00.toChar(), 0xdfff.toChar(), 'Σ').concatToString()
        val malformedUpper = charArrayOf(0xd800.toChar(), 'A', 0xdc00.toChar(), 0xdfff.toChar(), 'Σ').concatToString()
        val malformedLower = charArrayOf(0xd800.toChar(), 'a', 0xdc00.toChar(), 0xdfff.toChar(), 'σ').concatToString()
        assertEquals(malformedUpper, malformed.uppercase())
        assertEquals(malformedLower, malformed.lowercase())
        for (unit in charArrayOf(0xd800.toChar(), 0xdc00.toChar(), 0xdfff.toChar())) {
            assertEquals(unit.toString(), unit.uppercase())
            assertEquals(unit.toString(), unit.lowercase())
            assertEquals(unit.toString(), unit.titlecase())
        }

        val uppercase: (String) -> String = String::uppercase
        val lowercase: (Char) -> String = Char::lowercase
        assertEquals("STRASSE", uppercase("straße"))
        assertEquals("i\u0307", lowercase('\u0130'))
        val before = System.Globalization.CultureInfo.CurrentCulture
        try {
            for (name in listOf("en-US", "tr-TR", "lt-LT")) {
                System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(name)
                assertEquals("II\u0130SS", "iıİß".uppercase())
                assertEquals("ii\u0307ς", "IİΣ".lowercase())
                assertEquals("Straße", "straße".capitalize())
                assertEquals("i\u0307stanbul", "İstanbul".decapitalize())
                assertEquals("STRASSE", "straße".toUpperCase())
                assertEquals("ος", "ΟΣ".toLowerCase())
            }
        } finally {
            System.Globalization.CultureInfo.CurrentCulture = before
        }
        // Native controls are intentionally not full Kotlin case conversion.
        assertEquals("ß", System.String('ß', 1).ToUpperInvariant())
        assertEquals('ß', 'ß'.uppercaseChar())
        assertEquals(System.Char.ToLowerInvariant('\u0130'), '\u0130'.lowercaseChar())
    }
}
