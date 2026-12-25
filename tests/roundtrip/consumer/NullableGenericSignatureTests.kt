package roundtriptests.nullablegenericsignature

import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import NUnit.Framework.Legacy.ClassicAssert.IsTrue as assertTrue
import System.ArraySegment
import roundtrip.nullablegenericsignature.*
import runCrossModuleSuspend

private interface ImportedReader : GenericReader
private object Reader : ImportedReader
private class ReadValue<T>(val value: T) : ReadStrategy<T> {
    override fun read(reader: GenericReader): T = value
}

class NullableGenericSignatureTests {
    @TestAttribute
    fun importedNullableValueBoundsAcceptBothRepresentations() {
        check(echoBoundedInt(7) == 7)
        check(echoBoundedInt<Int?>(9) == 9)
        check(echoBoundedInt<Int?>(null) == null)
        check(echoBoundedLevel(BoundLevel.High) == BoundLevel.High)
        check(echoBoundedLevel<BoundLevel?>(BoundLevel.Low) == BoundLevel.Low)
        check(echoBoundedLevel<BoundLevel?>(null) == null)
        val withValue: NullableIntBox<*> = NullableIntBox(11)
        val withoutValue: NullableIntBox<*> = NullableIntBox<Int?>(null)
        val restoredBound: Int? = withValue.value
        check(restoredBound == 11)
        check(withoutValue.value == null)

        val selector: NullableIntSelector = NullableIntSelection()
        val values = listOf(13, null)
        check(selector.select<Int>(values) == values)
        check(selector.select<Int?>(values) == values)
        val nonNull = deferredBoundedInt(17) {}
        val absent = deferredBoundedInt<Int?>(null) {}
        check(runCrossModuleSuspend { nonNull() } == 17)
        check(runCrossModuleSuspend { absent() ?: 19 } == 19)
    }

    @TestAttribute
    fun importedNullableOverloadsPreserveSelection() {
        val value = ArraySegment<Int>(arrayOf(7, 8))
        val nullable: ArraySegment<Int>? = value
        assertTrue(echo<Int>(null) == null)
        assertEquals(2, echo(nullable)!!.Count)
        assertEquals(2, choose(value))
        assertEquals(12, choose(nullable))
        assertEquals(-1, choose<Int>(null))
    }

    @TestAttribute
    fun importedOwnerAndMethodFramesRemainDistinct() {
        val reader: ImportedReader = Reader
        check(reader.readNullable(ReadValue<Int?>(41)) == 41)
        check(reader.readNullable(ReadValue<String?>("reader")) == "reader")
        check(reader.readNullable(ReadValue<String?>(null)) == null)
        val owner = SegmentEcho<String>()
        assertTrue(owner.echo(null) == null)
        assertEquals(1, owner.echo(ArraySegment<String>(arrayOf("owner")))!!.Count)
        val bound = owner::echo
        assertTrue(bound(null) == null)
        assertEquals(1, bound(ArraySegment<String>(arrayOf("bound")))!!.Count)
        val unbound = SegmentEcho<String>::echo
        assertTrue(unbound(owner, null) == null)
        assertEquals(1, unbound(owner, ArraySegment<String>(arrayOf("unbound")))!!.Count)
        assertTrue(owner.other<Int>(null) == null)
        assertEquals(2, owner.other<Int>(ArraySegment<Int>(arrayOf(3, 4)))!!.Count)
    }
}
