import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import NUnit.Framework.Legacy.ClassicAssert.IsNull as assertNull
import roundtrip.nullableconditionals.*

// The imported members return an erased object where the consumer expects a nullable primitive.
private fun importedItem(cell: NullableCell<Long>?): Long? = cell?.item
private fun importedRead(cell: NullableCell<Boolean>?): Boolean? = cell?.read()

class NullableConditionalRoundtripTests {
    @TestAttribute
    fun safeCallsOnImportedGenericMembers() {
        assertEquals(4294967301L, importedItem(NullableCell(4294967301L)))
        assertNull(importedItem(NullableCell<Long>(null)))
        assertNull(importedItem(null))
        assertEquals(true, importedRead(NullableCell(true)))
        assertNull(importedRead(null))
    }

    @TestAttribute
    fun conditionalsInsideImportedFunctions() {
        val sizes = mapOf("a" to 4294967301L)
        assertEquals(4294967301L, safeSize(sizes) { "a" })
        assertNull(safeSize(sizes) { "b" })
        assertNull(safeSize(null) { "a" })
        assertEquals(4294967301L, safeSizeOf { sizes })
        assertNull(safeSizeOf { null })
        assertEquals(4294967301L, safeSizeCompiled(sizes))
        assertNull(safeSizeCompiled(null))
        assertEquals('x', safeValue(mapOf("a" to 'x')) { "a" })
        assertNull(safeValue<Char>(null) { "a" })
        assertEquals(1, eitherNumber(1) { 4294967296L })
        assertEquals(4294967296L, eitherNumber(null) { 4294967296L })
        assertEquals(4294967296L, eitherNumberCompiled(null, 4294967296L))
        assertEquals(false, eitherFlag(null) { false })
        assertNull(eitherFlag(null) { null })
    }
}
