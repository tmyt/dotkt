package roundtriptests.nullablesam

import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.IsTrue as assertTrue
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import roundtrip.nullablesam.*

private fun <T> importedSam(): Slot<T?> = Slot { it == null }
private fun <T> importedSupplier(value: T?): Supplier<T?> = Supplier { value }
private fun <T> importedPredicate(test: (T?) -> Boolean): Slot<T?> = Slot(test)

private class SlotOwner<T : Any>(value: T?) {
    val item = SlotValue<T?>(value)
    fun <U> checker(): Slot<U> = Slot { it == null }
    fun <U> nullableChecker(): Slot<U?> = Slot { it == null }
}

class NullableSamTests {
    @TestAttribute
    fun nullableSamSlotsPreserveDeclarationSubstitution() {
        val matches = importedPredicate<Int> { it == 42 }
        assertTrue(matches.inspect(42))
        assertTrue(!matches.inspect(null))
        assertTrue(nullableSam<Int>().inspect(null))
        assertTrue(!nullableSam<Int>().inspect(42))
        assertTrue(nullableSam<String>().inspect(null))
        assertTrue(!nullableSam<String>().inspect("value"))
        assertTrue(declaredNullableSam<Int>().inspect(null))
        assertTrue(!declaredNullableSam<Int>().inspect(42))
        assertEquals(42, nullableSupplier<Int>(42).get())
        assertEquals(null, nullableSupplier<Int>(null).get())
        assertEquals("value", nullableSupplier<String>("value").get())
        val authored: Slot<Int?> = AuthoredNullableSlot<Int>()
        assertTrue(authored.inspect(null))
        assertTrue(!authored.inspect(42))
        assertTrue(importedSam<Int>().inspect(null))
        assertTrue(!importedSam<Int>().inspect(42))
        assertEquals(42, importedSupplier<Int>(42).get())
        assertEquals(null, importedSupplier<Int>(null).get())
        val projected = inspecting<Int> { it == 42 }
        assertTrue(projected.inspect(SlotValue(42)))
        assertTrue(!projected.inspect(SlotValue(7)))
        val owner = SlotOwner("owner")
        assertTrue(owner.checker<String?>().inspect(null))
        assertTrue(!owner.nullableChecker<Int>().inspect(42))
    }
}
