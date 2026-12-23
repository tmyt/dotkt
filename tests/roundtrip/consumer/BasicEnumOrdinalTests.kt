package roundtrip.consumer

import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import roundtrip.basicenum.BasicEnumHolder
import roundtrip.basicenum.GenericBasicEnumHolder
import roundtrip.basicenum.producerBasicOrdinal
import roundtrip.basicenum.producerGenericOrdinal
import roundtrip.basicenum.producerNullableOrder
import roundtrip.clrenum.OrderedCode
import roundtrip.entries.BasicEntry

private fun <E : Enum<E>> consumerGenericOrdinal(value: E): Int = value.ordinal
private inline fun <reified E : Enum<E>> consumerReifiedOrdinal(value: E): Int = value.ordinal

class BasicEnumOrdinalRoundtripTests {
    @TestAttribute
    fun importedBasicOrdinalUsesTheProducerDeclarationMap() {
        assertEquals(0, BasicEntry.FIRST.ordinal)
        assertEquals(1, BasicEntry.SECOND.ordinal)
        assertEquals(1, producerBasicOrdinal(BasicEntry.SECOND))
        assertEquals(1, BasicEntry.entries[1].ordinal)
        assertEquals(1, enumValues<BasicEntry>()[1].ordinal)
        assertEquals(BasicEntry.SECOND, BasicEntry.valueOf("SECOND"))
        assertEquals(BasicEntry.SECOND, enumValueOf<BasicEntry>("SECOND"))
        val render: (BasicEntry) -> String = BasicEntry::toString
        assertEquals("SECOND", render(BasicEntry.SECOND))
        val numericName = try {
            BasicEntry.valueOf("1")
            false
        } catch (e: IllegalArgumentException) { true }
        val reifiedNumericName = try {
            enumValueOf<BasicEntry>("1")
            false
        } catch (e: IllegalArgumentException) { true }
        assertEquals(true, numericName)
        assertEquals(true, reifiedNumericName)
    }

    @TestAttribute
    fun genericAndReifiedCallersKeepImportedBasicOrdinals() {
        assertEquals(0, consumerGenericOrdinal(BasicEntry.FIRST))
        assertEquals(1, consumerGenericOrdinal(BasicEntry.SECOND))
        assertEquals(1, producerGenericOrdinal(BasicEntry.SECOND))
        assertEquals(1, consumerReifiedOrdinal(BasicEntry.SECOND))
    }

    @TestAttribute
    fun nestedImportedBasicEnumKeepsItsOwnOrdinalMap() {
        assertEquals(0, BasicEnumHolder.Nested.FIRST.ordinal)
        assertEquals(2, BasicEnumHolder.Nested.LAST.ordinal)
        assertEquals(2, consumerGenericOrdinal(BasicEnumHolder.Nested.LAST))
        assertEquals(2, producerGenericOrdinal(BasicEnumHolder.Nested.LAST))
        assertEquals(2, consumerReifiedOrdinal(BasicEnumHolder.Nested.LAST))
        assertEquals(1, GenericBasicEnumHolder.Nested.LAST.ordinal)
        assertEquals(1, consumerGenericOrdinal(GenericBasicEnumHolder.Nested.LAST))
        assertEquals(1, producerGenericOrdinal(GenericBasicEnumHolder.Nested.LAST))
        assertEquals(1, consumerReifiedOrdinal(GenericBasicEnumHolder.Nested.LAST))
    }

    @TestAttribute
    fun nullableImportedEnumsReadTheirValue() {
        fun nested(value: BasicEnumHolder.Nested?) = listOf<Any>(value!!.ordinal, value!! > BasicEnumHolder.Nested.SECOND)
        assertEquals(listOf<Any>(0, false), nested(BasicEnumHolder.Nested.FIRST))
        assertEquals(listOf<Any>(2, true), nested(BasicEnumHolder.Nested.LAST))
        assertEquals(listOf<Any>(0, false), producerNullableOrder(BasicEnumHolder.Nested.FIRST))
        assertEquals(listOf<Any>(2, true), producerNullableOrder(BasicEnumHolder.Nested.LAST))
        fun explicit(value: OrderedCode?) = listOf<Any>(value!!.ordinal, OrderedCode.NEGATIVE < value!!)
        assertEquals(listOf<Any>(0, false), explicit(OrderedCode.FIRST))
        assertEquals(listOf<Any>(2, true), explicit(OrderedCode.ZERO))
    }
}
