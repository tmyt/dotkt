import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import NUnit.Framework.Legacy.ClassicAssert.IsNull as assertNull
import NUnit.Framework.Legacy.ClassicAssert.IsTrue as assertTrue

// `a?.member` and `a ?: b` over nullable primitives. The two arms can have different physical types: an erased
// generic member yields an object beside a Nullable<T>, and a fallback can have any type.

private enum class ConditionalLevel { LOW, HIGH }
private data class ConditionalAmount(val value: Long)
private class ConditionalCell<T>(val item: T?) { fun read(): T? = item }

// One function per receiver: a parameter or a val is read in place, everything else is bound to a temporary.
private fun <T> conditionalId(value: T?): T? = value
private fun safeByte(map: Map<String, Byte>?): Byte? = map?.get("a")
private fun safeShort(map: Map<String, Short>?): Short? = map?.get("a")
private fun safeInt(map: Map<String, Int>?): Int? = map?.get("a")
private fun safeLong(map: Map<String, Long>?): Long? = map?.get("a")
private fun safeFloat(map: Map<String, Float>?): Float? = map?.get("a")
private fun safeDouble(map: Map<String, Double>?): Double? = map?.get("a")
private fun safeBoolean(map: Map<String, Boolean>?): Boolean? = map?.get("a")
private fun safeChar(map: Map<String, Char>?): Char? = map?.get("a")
private fun safeUByte(map: Map<String, UByte>?): UByte? = map?.get("a")
private fun safeUShort(map: Map<String, UShort>?): UShort? = map?.get("a")
private fun safeUInt(map: Map<String, UInt>?): UInt? = map?.get("a")
private fun safeULong(map: Map<String, ULong>?): ULong? = map?.get("a")
private fun safeEnum(map: Map<String, ConditionalLevel>?): ConditionalLevel? = map?.get("a")
private fun safeObject(map: Map<String, ConditionalAmount>?): ConditionalAmount? = map?.get("a")

private val conditionalSizes: Map<String, Long>? = mapOf("a" to 4294967301L)
private fun safeLocal(map: Map<String, Long>?): Long? { val local = map; val result: Long? = local?.get("a"); return result }
private fun safeVar(map: Map<String, Long>?): Long? { var local: Map<String, Long>? = null; local = map; return local?.get("a") }
private fun safeProperty(): Long? = conditionalSizes?.get("a")
private fun safePropertyInlined(): Long? = run { conditionalSizes?.get("a") }
private fun safeCallInlined(map: Map<String, Long>?): Long? = run { conditionalId(map)?.get("a") }
private fun safeGenericProperty(cell: ConditionalCell<Long>?): Long? = cell?.item
private fun safeGenericMember(cell: ConditionalCell<Boolean>?): Boolean? = cell?.read()
private fun safeFirst(list: List<Int>?): Int? = list?.firstOrNull()
private fun safePut(map: MutableMap<String, Int>?): Int? = map?.put("a", 9)
private fun safeOnNullableValue(value: Int?): Int? = value?.let { conditionalId(it) }
// The receiver itself is a nullable primitive, and the member is a real call rather than an inlined `let`.
private fun <T> T.conditionalSelf(): T? = this
private fun safeSelfInt(value: Int?): Int? = value?.conditionalSelf()
private fun safeSelfLong(value: Long?): Long? = value?.conditionalSelf()
private fun safeSelfDouble(value: Double?): Double? = value?.conditionalSelf()
private fun safeSelfBoolean(value: Boolean?): Boolean? = value?.conditionalSelf()
private fun safeSelfChar(value: Char?): Char? = value?.conditionalSelf()
private fun safeSelfULong(value: ULong?): ULong? = value?.conditionalSelf()

private fun safeChain(map: Map<String, Int>?): Int? = map?.get("a")?.let { left -> map?.get("b")?.let { left + it } }
private fun safeAsAny(map: Map<String, Int>?): Any? = map?.get("a")
private fun safeAsGeneric(map: Map<String, Int>?): Int? = conditionalId(map?.get("a"))
private fun safeInList(map: Map<String, Int>?): List<Int?> = listOf(1, map?.get("a"))
private fun safeInTemplate(map: Map<String, Int>?): String = "<${map?.get("a")}>"
private fun safeArithmetic(map: Map<String, Int>?): Int { val value = map?.get("a"); return if (value != null) value * 2 else -1 }
private fun safeDefault(map: Map<String, Long>?): Long = map?.get("a") ?: 9L
private fun safeReturn(map: Map<String, Long>?): Any { val value = map?.get("a") ?: return "returned"; return value }
private fun safeThrow(map: Map<String, Long>?): Long = map?.get("a") ?: throw IllegalStateException("absent")
private fun safeAsserted(map: Map<String, Long>?): Long = map?.get("a")!!

private fun elvisNullable(first: Int?, second: Int?): Int? = first ?: second
private fun elvisChain(first: Boolean?, second: Boolean?): Boolean = first ?: second ?: true
private fun elvisText(value: Int?): Any = value ?: "none"
private fun elvisTemplate(value: Int?): String = "<${value ?: "none"}>"
private fun elvisWider(value: Int?, other: Long): Any = value ?: other
private fun elvisDouble(value: Int?, other: Double): Any = value ?: other
private fun elvisUnsigned(value: UInt?, other: ULong): Any = value ?: other
private fun elvisNumber(value: Char?): Any = value ?: 7
private fun elvisObject(value: Boolean?): Any = value ?: ConditionalAmount(3L)
private fun elvisNull(value: Double?): Any? = value ?: null
private fun elvisErased(value: Long?, map: Map<String, Long>): Long? = value ?: map["a"]
private fun elvisInlined(value: Int?, other: Int?): Any? = conditionalId(run { value ?: other })
private fun elvisSmartCast(value: Int?, other: Int?): Int = if (other != null) value ?: other else -1

class NullableConditionalTests {
    @TestAttribute
    fun safeCallsKeepEveryPrimitiveFromAnErasedMember() {
        assertEquals((-5).toByte(), safeByte(mapOf("a" to (-5).toByte())))
        assertEquals((-500).toShort(), safeShort(mapOf("a" to (-500).toShort())))
        assertEquals(5, safeInt(mapOf("a" to 5)))
        assertEquals(4294967301L, safeLong(mapOf("a" to 4294967301L)))
        assertEquals(2.5f, safeFloat(mapOf("a" to 2.5f)))
        assertEquals(1.25e100, safeDouble(mapOf("a" to 1.25e100)))
        assertEquals(true, safeBoolean(mapOf("a" to true)))
        assertEquals(false, safeBoolean(mapOf("a" to false)))
        assertEquals('x', safeChar(mapOf("a" to 'x')))
        assertEquals(200.toUByte(), safeUByte(mapOf("a" to 200.toUByte())))
        assertEquals(60000.toUShort(), safeUShort(mapOf("a" to 60000.toUShort())))
        assertEquals(4000000000u, safeUInt(mapOf("a" to 4000000000u)))
        assertEquals(18446744073709551615uL, safeULong(mapOf("a" to 18446744073709551615uL)))
        assertEquals(ConditionalLevel.HIGH, safeEnum(mapOf("a" to ConditionalLevel.HIGH)))
        assertEquals(ConditionalAmount(5L), safeObject(mapOf("a" to ConditionalAmount(5L))))
        assertNull(safeByte(null))
        assertNull(safeLong(null))
        assertNull(safeLong(mapOf("b" to 1L)))
        assertNull(safeBoolean(null))
        assertNull(safeULong(mapOf()))
        assertNull(safeEnum(null))
    }

    @TestAttribute
    fun safeCallsDoNotDependOnTheReceiver() {
        val map = mapOf("a" to 4294967301L)
        assertEquals(4294967301L, safeLocal(map))
        assertEquals(4294967301L, safeVar(map))
        assertEquals(4294967301L, safeProperty())
        assertEquals(4294967301L, safePropertyInlined())
        assertEquals(4294967301L, safeCallInlined(map))
        assertNull(safeCallInlined(null))
        assertEquals(4294967301L, safeGenericProperty(ConditionalCell(4294967301L)))
        assertNull(safeGenericProperty(ConditionalCell<Long>(null)))
        assertEquals(true, safeGenericMember(ConditionalCell(true)))
        assertEquals(5, safeFirst(listOf(5)))
        assertNull(safeFirst(listOf<Int>()))
        assertEquals(5, safePut(mutableMapOf("a" to 5)))
        assertEquals(5, safeOnNullableValue(5))
        assertNull(safeOnNullableValue(null))
    }

    @TestAttribute
    fun safeCallsOnNullablePrimitiveReceivers() {
        assertEquals(5, safeSelfInt(5))
        assertNull(safeSelfInt(null))
        assertEquals(21474836480L, safeSelfLong(21474836480L))
        assertNull(safeSelfLong(null))
        assertEquals(1.25e100, safeSelfDouble(1.25e100))
        assertNull(safeSelfDouble(null))
        assertEquals(true, safeSelfBoolean(true))
        assertEquals(false, safeSelfBoolean(false))
        assertNull(safeSelfBoolean(null))
        assertEquals('x', safeSelfChar('x'))
        assertNull(safeSelfChar(null))
        assertEquals(18446744073709551615uL, safeSelfULong(18446744073709551615uL))
        assertNull(safeSelfULong(null))
    }

    @TestAttribute
    fun safeCallResultsReachEveryUse() {
        val map = mapOf("a" to 5, "b" to 6)
        assertEquals(11, safeChain(map))
        assertNull(safeChain(mapOf("a" to 5)))
        assertTrue(safeAsAny(map) is Int)
        assertEquals(5, safeAsAny(map))
        assertNull(safeAsAny(null))
        assertEquals(5, safeAsGeneric(map))
        assertEquals(5, safeInList(map)[1])
        assertNull(safeInList(null)[1])
        assertEquals("<5>", safeInTemplate(map))
        assertEquals("<null>", safeInTemplate(null))
        assertEquals(10, safeArithmetic(map))
        assertEquals(-1, safeArithmetic(null))
        assertEquals(5L, safeDefault(mapOf("a" to 5L)))
        assertEquals(9L, safeDefault(null))
        assertEquals(5L, safeReturn(mapOf("a" to 5L)))
        assertEquals("returned", safeReturn(null))
        assertEquals(5L, safeThrow(mapOf("a" to 5L)))
        assertEquals("absent", try { safeThrow(null).toString() } catch (failure: IllegalStateException) { failure.message })
        assertEquals(5L, safeAsserted(mapOf("a" to 5L)))
        assertTrue(try { safeAsserted(null); false } catch (_: NullPointerException) { true })
    }

    @TestAttribute
    fun elvisKeepsBothSidesInTheirOwnType() {
        assertEquals(1, elvisNullable(1, 2))
        assertEquals(2, elvisNullable(null, 2))
        assertNull(elvisNullable(null, null))
        assertEquals(false, elvisChain(null, false))
        assertEquals(true, elvisChain(null, null))
        assertEquals(1, elvisText(1))
        assertEquals("none", elvisText(null))
        assertEquals("<1>", elvisTemplate(1))
        assertEquals("<none>", elvisTemplate(null))
        assertTrue(elvisWider(1, 4294967296L) is Int)
        assertEquals(4294967296L, elvisWider(null, 4294967296L))
        assertEquals(1.5, elvisDouble(null, 1.5))
        assertEquals(18446744073709551615uL, elvisUnsigned(null, 18446744073709551615uL))
        assertEquals('x', elvisNumber('x'))
        assertEquals(7, elvisNumber(null))
        assertEquals(true, elvisObject(true))
        assertEquals(ConditionalAmount(3L), elvisObject(null))
        assertEquals(1.5, elvisNull(1.5))
        assertNull(elvisNull(null))
        assertEquals(4294967301L, elvisErased(null, mapOf("a" to 4294967301L)))
        assertEquals(1L, elvisErased(1L, mapOf("a" to 4294967301L)))
        assertNull(elvisErased(null, mapOf()))
        assertEquals(2, elvisInlined(null, 2))
        assertEquals(2, elvisSmartCast(null, 2))
        assertEquals(1, elvisSmartCast(1, 2))
    }
}
