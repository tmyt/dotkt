import NUnit.Framework.TestAttribute
import kotlin.concurrent.atomics.AtomicReference
import kotlin.concurrent.atomics.ExperimentalAtomicApi
import kotlin.concurrent.atomics.update
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import NUnit.Framework.Legacy.ClassicAssert.IsTrue as assertTrue
import kotlin.enums.EnumEntries

private enum class IdentityEntry { FIRST, SECOND }
private var entryTrace = ""
private fun entries(): EnumEntries<IdentityEntry> {
    entryTrace += "f"
    return IdentityEntry.entries
}
private val entries: EnumEntries<IdentityEntry>
    get() {
        entryTrace += "p"
        return IdentityEntry.entries
    }
private fun entries(index: Int): List<IdentityEntry> {
    entryTrace += "o"
    return listOf(IdentityEntry.entries[index])
}
private fun entryArgument(): Int {
    entryTrace += "a"
    return 1
}
private enum class CompanionIdentityEntry(val score: Int) {
    FIRST(2), SECOND(3);
    companion object {
        fun entries(): EnumEntries<CompanionIdentityEntry> {
            entryTrace += "c"
            return CompanionIdentityEntry.entries
        }
    }
}
private class EntryIdentitySource {
    fun entries(): EnumEntries<IdentityEntry> {
        entryTrace += "m"
        return IdentityEntry.entries
    }
}
private fun entrySource(): EntryIdentitySource {
    entryTrace += "r"
    return EntryIdentitySource()
}
private class EntryIdentityExtensionSource
private fun extensionEntrySource(): EntryIdentityExtensionSource {
    entryTrace += "r"
    return EntryIdentityExtensionSource()
}
private fun EntryIdentityExtensionSource.entries(): EnumEntries<IdentityEntry> {
    entryTrace += "x"
    return IdentityEntry.entries
}
private val EntryIdentityExtensionSource.entries: EnumEntries<IdentityEntry>
    get() {
        entryTrace += "y"
        return IdentityEntry.entries
    }

private fun <T> sameEntry(a: T, b: T) = a === b
private fun isSecond(entry: IdentityEntry?) = entry === IdentityEntry.SECOND

class EnumEntriesIdentityTests {
    private enum class Nested { ONLY }

    @OptIn(ExperimentalAtomicApi::class)
    @TestAttribute
    fun boxedEntriesPreserveReferenceIdentity() {
        val first: Any = IdentityEntry.FIRST
        check(first === IdentityEntry.FIRST)
        val elements = arrayOf(IdentityEntry.FIRST)
        check(first === elements[0])
        val target = arrayOf<Any>(0)
        elements.copyInto<Any>(target)
        check(first === target[0])
        val packed = arrayOf<Any>(IdentityEntry.FIRST, *elements)
        check(first === packed[0] && first === packed[1])
        val widened: List<Any> = mutableListOf(IdentityEntry.FIRST)
        check(first === widened[0] && first === (widened as List<*>)[0])
        for (value in widened) check(first === value)
        check(first === ArrayList<Any>(widened)[0])
        check(sameEntry(Nested.ONLY, Nested.ONLY))
        check(sameEntry(IdentityEntry.FIRST, IdentityEntry.entries[0]))
        check(!sameEntry(IdentityEntry.FIRST, IdentityEntry.SECOND))
        check(isSecond(IdentityEntry.SECOND) && !isSecond(null))
        val state = AtomicReference(IdentityEntry.FIRST)
        check(!state.compareAndSet(IdentityEntry.SECOND, IdentityEntry.FIRST))
        check(state.compareAndSet(IdentityEntry.FIRST, IdentityEntry.SECOND))
        check(state.compareAndSet(state.load(), IdentityEntry.FIRST))
        var attempts = 0
        state.update { check(++attempts == 1); IdentityEntry.SECOND }
        check(isSecond(state.load()))

        data class Token(val n: Int)
        val token = Token(1)
        check(!AtomicReference(token).compareAndSet(Token(1), token))
    }

    @TestAttribute
    fun ordinaryEntriesFunctionRetainsItsCall() {
        entryTrace = ""
        val result = entries()
        assertEquals("f", entryTrace)
        assertTrue(result === IdentityEntry.entries)
        assertEquals(2, result.size)
    }

    @TestAttribute
    fun ordinaryEntriesPropertyRetainsItsGetter() {
        entryTrace = ""
        val result = entries
        assertEquals("p", entryTrace)
        assertTrue(result === IdentityEntry.entries)
    }

    @TestAttribute
    fun entriesOverloadRetainsArgumentsAndItsResult() {
        entryTrace = ""
        val result = entries(entryArgument())
        assertEquals("ao", entryTrace)
        assertEquals(1, result.size)
        assertEquals(IdentityEntry.SECOND, result[0])
    }

    @TestAttribute
    fun companionAndMemberEntriesRetainTheirReceivers() {
        entryTrace = ""
        assertTrue(CompanionIdentityEntry.entries() === CompanionIdentityEntry.entries)
        assertEquals("c", entryTrace)
        assertTrue(entrySource().entries() === IdentityEntry.entries)
        assertEquals("crm", entryTrace)
        assertTrue(extensionEntrySource().entries() === IdentityEntry.entries)
        assertEquals("crmrx", entryTrace)
        assertTrue(extensionEntrySource().entries === IdentityEntry.entries)
        assertEquals("crmrxry", entryTrace)
    }
}
