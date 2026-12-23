// Ordinals and comparisons of an enum operand whose static type is nullable. A basic, `@ClrEnum` or .NET enum is then
// a Nullable<E>. No expectation is 1, which is what reading the ordinal from that struct used to give.
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import NUnit.Framework.Legacy.ClassicAssert.IsNull as assertNull
import NUnit.Framework.Legacy.ClassicAssert.IsTrue as assertTrue
import NUnit.Framework.Legacy.ClassicAssert.IsFalse as assertFalse

private enum class NullableLevel { DEBUG, INFO, WARN, ERROR }
private class NullableLevelBox(val level: NullableLevel?)
private class NullableEnumItem<T>(val item: T?)
private var nullableTopLevel: NullableLevel? = NullableLevel.WARN

private fun <T : Enum<T>> nullableGenericOrdinal(value: T?): Int = value!!.ordinal
private fun <T : Enum<T>> nullableGenericLess(left: T?, right: T?): Boolean = left!! < right!!
private inline fun <reified T : Enum<T>> nullableReifiedOrdinal(value: T?): Int = value!!.ordinal
private inline fun nullableInlineOrdinal(value: () -> NullableLevel?): Int = value()!!.ordinal

private fun nullableLevelLabel(level: NullableLevel?): String = when (level) {
    null -> "none"
    NullableLevel.WARN -> "warn"
    else -> if (level > NullableLevel.INFO) "high" else "low"
}

class NullableEnumTests {
    @TestAttribute
    fun ordinalReadsTheValueOfEveryNullableOperand() {
        val level: NullableLevel? = NullableLevel.WARN
        assertEquals(2, level!!.ordinal)
        val parameter = { value: NullableLevel? -> value!!.ordinal }
        assertEquals(0, parameter(NullableLevel.DEBUG))
        assertEquals(3, parameter(NullableLevel.ERROR))
        assertEquals(2, NullableLevelBox(NullableLevel.WARN).level!!.ordinal)
        assertEquals(2, nullableTopLevel!!.ordinal)
        assertEquals(2, mapOf("a" to NullableLevel.WARN)["a"]!!.ordinal)
        assertEquals(3, listOf(null, NullableLevel.ERROR)[1]!!.ordinal)
        assertEquals(2, arrayOf(NullableLevel.WARN, null)[0]!!.ordinal)
        assertEquals(3, NullableLevel.entries.maxOrNull()!!.ordinal)
        assertEquals(2, NullableEnumItem(NullableLevel.WARN).item!!.ordinal)
        assertEquals(2, nullableGenericOrdinal(NullableLevel.WARN))
        assertEquals(2, nullableReifiedOrdinal(NullableLevel.WARN))
        assertEquals(2, nullableInlineOrdinal { NullableLevel.WARN })
        var captured: NullableLevel? = null
        val capture = { captured = NullableLevel.ERROR }
        capture()
        assertEquals(3, captured!!.ordinal)
        assertEquals(NullableLevel.WARN, NullableLevel.entries[parameter(NullableLevel.WARN)])

        var evaluations = 0
        fun next(value: NullableLevel?): NullableLevel? { evaluations++; return value }
        assertEquals(3, next(NullableLevel.ERROR)!!.ordinal)
        assertEquals(1, evaluations)
        val failure = try { next(null)!!.ordinal.toString() } catch (e: NullPointerException) { "null" }
        assertEquals("null", failure)
    }

    @TestAttribute
    fun comparisonsReadTheValueOfEitherNullableOperand() {
        fun operators(left: NullableLevel?, right: NullableLevel?) =
            listOf(left!! < right!!, left!! <= right!!, left!! > right!!, left!! >= right!!, left!! == right!!, left!! != right!!)
                .joinToString("") { if (it) "1" else "0" }
        assertEquals("110001", operators(NullableLevel.DEBUG, NullableLevel.ERROR))
        assertEquals("010110", operators(NullableLevel.WARN, NullableLevel.WARN))
        assertEquals("001101", operators(NullableLevel.WARN, NullableLevel.INFO))
        val warn: NullableLevel? = NullableLevel.WARN
        assertTrue(warn!! > NullableLevel.INFO)
        val again: NullableLevel? = NullableLevel.WARN
        assertTrue(NullableLevel.INFO < again!!)
        fun compared(left: NullableLevel?, right: NullableLevel) = left!!.compareTo(right)
        assertTrue(compared(NullableLevel.WARN, NullableLevel.DEBUG) > 0)
        assertTrue(compared(NullableLevel.WARN, NullableLevel.ERROR) < 0)
        assertEquals(0, compared(NullableLevel.WARN, NullableLevel.WARN))
        assertTrue(nullableGenericLess(NullableLevel.INFO, NullableLevel.WARN))
        fun within(value: NullableLevel?, end: NullableLevel?) = value!! in NullableLevel.INFO..end!!
        assertTrue(within(NullableLevel.WARN, NullableLevel.ERROR))
        assertFalse(within(NullableLevel.ERROR, NullableLevel.WARN))
        fun lookup(key: NullableLevel?) = hashMapOf(NullableLevel.WARN to "found")[key!!]
        assertEquals("found", lookup(NullableLevel.WARN))
        assertNull(lookup(NullableLevel.INFO))
    }

    @TestAttribute
    fun explicitAndRichEnumsReadTheValueOfANullableOperand() {
        fun explicit(value: EnumExplicitInt?) = listOf<Any>(value!!.name, value!!.ordinal, value!! > EnumExplicitInt.NEGATIVE)
        assertEquals(listOf<Any>("FOUR", 0, false), explicit(EnumExplicitInt.FOUR))
        assertEquals(listOf<Any>("ZERO", 2, true), explicit(EnumExplicitInt.ZERO))
        fun wide(value: EnumExplicitULong?) = value!!.ordinal
        assertEquals(0, wide(EnumExplicitULong.MAX))
        fun parameterized(value: EnumPlanet?) = value!!.name == EnumPlanet.entries[value!!.ordinal].name && value!! <= value!!
        assertTrue(EnumPlanet.entries.all { parameterized(it) })
        fun bodied(value: EnumOp?) = listOf<Any>(value!!.name, value!!.ordinal, value!! > EnumOp.PLUS, value!!.apply(6, 2))
        assertEquals(listOf<Any>("TIMES", 2, true, 12), bodied(EnumOp.TIMES))
        assertEquals(listOf<Any>("PLUS", 0, false, 8), bodied(EnumOp.PLUS))
        assertEquals(2, nullableGenericOrdinal(EnumOp.TIMES))
    }

    @TestAttribute
    fun checkedNullableEnumsKeepTheirValue() {
        fun smart(value: NullableLevel?) = if (value == null) -1 else value.ordinal
        assertEquals(-1, smart(null))
        assertEquals(2, smart(NullableLevel.WARN))
        fun safe(value: NullableLevel?) = value?.ordinal
        assertNull(safe(null))
        assertEquals(3, safe(NullableLevel.ERROR))
        fun elvis(value: NullableLevel?) = (value ?: NullableLevel.ERROR).ordinal
        assertEquals(3, elvis(null))
        assertEquals(2, elvis(NullableLevel.WARN))
        fun joined(value: NullableLevel?, use: Boolean) = (if (use) value!! else NullableLevel.DEBUG).ordinal
        assertEquals(2, joined(NullableLevel.WARN, true))
        assertEquals(0, joined(null, false))
        assertEquals("none|low|warn|high",
            listOf(null, NullableLevel.INFO, NullableLevel.WARN, NullableLevel.ERROR).joinToString("|") { nullableLevelLabel(it) })
    }
}
