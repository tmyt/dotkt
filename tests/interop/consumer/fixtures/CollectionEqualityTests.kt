package interop.collectionequality

import NUnit.Framework.TestAttribute
import EqualityInterop.*
import MutableListInterop.MutableAndReadOnlyList
import MutableListInterop.RawMutableList
import MutableListInterop.SameElementList
import CollectionStorageInterop.MutableSetAndReadOnlyList
import CollectionStorageInterop.AmbiguousCollectionCounts

private open class TwoNumbers : AbstractList<Int>() {
    override val size get() = 2
    override fun get(index: Int) = when (index) {
        0 -> 7
        1 -> 9
        else -> throw IndexOutOfBoundsException()
    }
}

private class IdentitySensitiveList(val peer: Any) : TwoNumbers() {
    var calls = 0
    override fun equals(other: Any?): Boolean { calls++; return other === peer }
    fun inheritedEquals(other: Any) = super.equals(other)
}

private interface EqualityReader<T>
private object TextReader : EqualityReader<String>
@Suppress("UNCHECKED_CAST")
private fun erasedReader() = TextReader as EqualityReader<Any?>

private class ErasedReaderList : AbstractList<EqualityReader<Any?>>() {
    override val size get() = 1
    override fun get(index: Int) = erasedReader()
    override fun iterator(): Iterator<EqualityReader<Any?>> = EqualityReaderCursor()
}
private class EqualityReaderCursor : Iterator<EqualityReader<Any?>> {
    private var available = true
    override fun hasNext() = available
    override fun next(): EqualityReader<Any?> {
        if (!available) throw NoSuchElementException()
        available = false
        return erasedReader()
    }
}

private class ErasedReaderSet : AbstractSet<EqualityReader<Any?>>() {
    override val size get() = 1
    override fun iterator(): Iterator<EqualityReader<Any?>> = EqualityReaderCursor()
}

class CollectionEqualityTests {
    @TestAttribute
    fun boundSetAndMapCursorsKeepTheirSelectedCurrentAndDisposal() {
        val selectedSet = SplitCurrentSet()
        selectedSet.Add(7)
        val opaqueSet: Any = selectedSet
        val ordinarySet: Any = CurrentPeers.Set(7)
        val differentSet: Any = CurrentPeers.Set(11)
        check(opaqueSet == ordinarySet && ordinarySet == opaqueSet)
        check(opaqueSet.hashCode() == ordinarySet.hashCode())
        check(opaqueSet != differentSet && differentSet != opaqueSet)
        check(selectedSet.Cursor.Reads > 0 && selectedSet.Cursor.RawReads == 0)
        check(selectedSet.Cursor.Opens > 0 && selectedSet.Cursor.Opens == selectedSet.Cursor.Disposes)
        selectedSet.Cursor.ThrowOnCurrent = true
        var failed = false
        try { opaqueSet.hashCode() } catch (_: SelectedCurrentFailure) { failed = true }
        check(failed && selectedSet.Cursor.Opens == selectedSet.Cursor.Disposes)

        // Kotlin iteration buffers advancement, not the selected generic Current.
        val opens = selectedSet.Cursor.Opens
        val reads = selectedSet.Cursor.Reads
        val cursor = (opaqueSet as Iterable<Int>).iterator()
        check(cursor.hasNext() && cursor.hasNext())
        check(selectedSet.Cursor.Opens == opens + 1 && selectedSet.Cursor.Reads == reads)
        failed = false
        try { cursor.next() } catch (_: SelectedCurrentFailure) { failed = true }
        check(failed && selectedSet.Cursor.Reads == reads + 1 && selectedSet.Cursor.RawReads == 0)
        selectedSet.Cursor.ThrowOnCurrent = false
        check((opaqueSet as System.Collections.Generic.IEnumerable<Int>).iterator().next() == 7)
        check(selectedSet.Cursor.Reads == reads + 2 && selectedSet.Cursor.RawReads == 0)

        val selectedMap = SplitCurrentMap()
        selectedMap.Add(7, 11)
        val opaqueMap: Any = selectedMap
        val ordinaryMap: Any = CurrentPeers.Map(11)
        val differentMap: Any = CurrentPeers.Map(12)
        // The split-left direction already worked: preserve its lookup path.
        check(opaqueMap == ordinaryMap && ordinaryMap == opaqueMap)
        check(opaqueMap.hashCode() == ordinaryMap.hashCode())
        check(opaqueMap != differentMap && differentMap != opaqueMap)
        check(selectedMap.Cursor.Reads > 0 && selectedMap.Cursor.RawReads == 0)
        check(selectedMap.Cursor.Opens > 0 && selectedMap.Cursor.Opens == selectedMap.Cursor.Disposes)
        val before = selectedMap.Cursor.Reads
        check((opaqueMap as Map<Int, Int>).toString() == "{7=11}")
        check(selectedMap.Cursor.Reads == before + 1 && selectedMap.Cursor.RawReads == 0)
        check(selectedMap.Cursor.Opens == selectedMap.Cursor.Disposes)
        selectedMap.Cursor.ThrowOnCurrent = true
        failed = false
        try { ordinaryMap.equals(opaqueMap) } catch (_: SelectedCurrentFailure) { failed = true }
        check(failed && selectedMap.Cursor.Opens == selectedMap.Cursor.Disposes)

        val nullableSet = SplitCurrentNullableSet()
        val nullSet: Any = nullableSet
        val sameNullSet: Any = setOf<String?>(null, "value")
        check(nullSet == sameNullSet && sameNullSet == nullSet && nullSet.hashCode() == sameNullSet.hashCode())
        check(nullableSet.Cursor.RawReads == 0 && nullableSet.Cursor.Opens == nullableSet.Cursor.Disposes)
        val nullableMap = SplitCurrentNullableMap()
        val nullMap: Any = nullableMap
        val sameNullMap: Any = mapOf<Int, String?>(7 to null)
        check(nullMap == sameNullMap && sameNullMap == nullMap && nullMap.hashCode() == sameNullMap.hashCode())
        check(nullableMap.Cursor.RawReads == 0 && nullableMap.Cursor.Opens == nullableMap.Cursor.Disposes)
        val nullKeys = SplitCurrentNullKeyMap()
        val withNullKey: Any = nullKeys
        val sameNullKey: Any = mapOf<Any?, String>(null to "null-value")
        check(withNullKey == sameNullKey && sameNullKey == withNullKey && withNullKey.hashCode() == sameNullKey.hashCode())
        check(nullKeys.Cursor.RawReads == 0 && nullKeys.Cursor.Opens == nullKeys.Cursor.Disposes)

        val erasedBound: Any = linkedSetOf<Any?>(erasedReader())
        val erasedAuthored: Any = ErasedReaderSet()
        check(erasedBound == erasedAuthored && erasedAuthored == erasedBound)
        check(erasedBound.hashCode() == erasedAuthored.hashCode())
        val emptySet = SplitCurrentSet()
        val emptyMap = SplitCurrentMap()
        check((emptySet as Any).hashCode() == 0 && (emptyMap as Any).hashCode() == 0)
        check(emptySet.Cursor.Reads == 0 && emptySet.Cursor.Opens == emptySet.Cursor.Disposes)
        check(emptyMap.Cursor.Reads == 0 && emptyMap.Cursor.Opens == emptyMap.Cursor.Disposes)
    }

    @TestAttribute
    fun nullableForeignClassifierGuardsDoNotCallEquals() {
        val value = OverriddenList()
        val opaque: Any? = value
        check(opaque is System.Collections.Generic.List<*>?)
        check((opaque as System.Collections.Generic.List<*>?) === value)
        check(value.Calls == 0)
        val absent: Any? = null
        check(absent is System.Collections.Generic.List<*>?)
        check((absent as System.Collections.Generic.List<*>?) === null)
    }

    @TestAttribute
    fun realStdlibDefaultsPreserveTheNativeEqualsHashContract() {
        val bound: Any = arrayListOf<Any?>(erasedReader())
        val authored: Any = ErasedReaderList()
        check(bound == authored && authored == bound && bound.hashCode() == authored.hashCode())
        val typed = SplitCurrent()
        typed.Add(7); typed.Add(9)
        val split: Any = typed
        val numbers: Any = arrayListOf(7, 9)
        check(numbers == split && split == numbers && split.hashCode() == numbers.hashCode())
        val first = LinkedHashSet<Int>()
        first.add(23); first.add(42)
        val second = LinkedHashSet<Int>()
        second.add(42); second.add(23)
        check(NativeEqualityContract.EqualHashAndLookup(first, second))
        val nestedFirst = LinkedHashSet<Any>()
        nestedFirst.add(listOf(23))
        nestedFirst.add(mapOf(1 to "x", 2 to "y"))
        val nestedSecond = LinkedHashSet<Any>()
        nestedSecond.add(listOf(23))
        nestedSecond.add(mapOf(2 to "y", 1 to "x"))
        check(NativeEqualityContract.EqualHashAndLookup(nestedFirst, nestedSecond))
        val left: Any = mutableListOf<Any?>(listOf(23), "x", null).subList(0, 3)
        val right: Any = mutableListOf<Any?>(listOf(23), "x", null).subList(0, 3)
        check(NativeEqualityContract.EqualHashAndLookup(left, right))
    }

    @TestAttribute
    fun mapEqualityUsesLookupRatherThanACartesianEntryScan() {
        val stdlib = (HashMap<Any?, Any?>() as System.Object).GetType().Assembly
        check(NativeEqualityContract.HasMapLookupMetadata(stdlib)) { "Missing native map lookup metadata roots" }
        var smallerCalls = 0
        for (size in arrayOf(32, 64)) {
            val left = HashMap<LookupKey, Int>()
            val right = HashMap<LookupKey, Int>()
            for (index in 0 until size) { left[LookupKey(index)] = index; right[LookupKey(index)] = index }
            LookupKey.Calls = 0
            check(left == right)
            val calls = LookupKey.Calls
            check(calls > 0)
            // Doubling the input doubles lookup work, while a Cartesian entry scan grows approximately fourfold.
            // Allow constant-factor storage differences without assuming a fixed number of queries per key.
            if (smallerCalls != 0) check(calls <= smallerCalls * 3)
            smallerCalls = calls
        }
    }

    @TestAttribute
    fun nativeOverridesWinButNewSlotHidingDoesNotReplaceObjectEquals() {
        val overridden = OverriddenList()
        val opaque: Any = overridden
        check(!opaque.equals(opaque) && overridden.Calls == 1)
        check(!(opaque == opaque) && overridden.Calls == 2)
        check(!opaque.equals(null) && overridden.Calls == 3)
        val hidden: Any = HiddenList()
        check(hidden == listOf(7, 9))
        val hashOnly: Any = InheritsNativeHash()
        check(hashOnly == emptyList<Int>() && hashOnly.hashCode() == 73)
        val equalsOnly = NativeEqualsList()
        val asAny: Any = equalsOnly
        equalsOnly.Add(1)
        check(!asAny.equals(asAny) && asAny.hashCode() == 32)
        equalsOnly[0] = 2
        check(asAny.hashCode() == 33)
    }

    @TestAttribute
    fun boundClassFamilyIgnoresUnrelatedForeignFaces() {
        val first: Any = MutableAndReadOnlyList()
        val second: Any = MutableAndReadOnlyList()
        val ordinary: Any = listOf(7, 9)
        check(first == ordinary && ordinary == first && first == second)
        val set: Any = MutableSetAndReadOnlyList()
        val ordinarySet: Any = setOf("a", "b", "c")
        check(set == ordinarySet && ordinarySet == set)
        check(set != listOf(0, 1))
        val ambiguous: Any = AmbiguousCollectionCounts()
        check(!ordinary.equals(ambiguous))
        // The same exact native readonly interface can be reimplemented. Its
        // Count stays virtual; equality does not read private List storage.
        val reimplemented: Any = SameElementList()
        check((reimplemented as List<*>).size == 3)
        check((reimplemented as MutableList<*>).size == 2)
        check(!reimplemented.equals(ordinary))
        val inherited: Any = TwoNumbers()
        check(inherited == first && first == inherited)
        check(inherited != ambiguous && inherited != reimplemented)
        check(inherited.equals(RawMutableList()))
        check(!inherited.equals(intArrayOf(7, 9)))
        val authored = IdentitySensitiveList(first)
        check(authored == first && authored.calls == 1)
        check(authored.inheritedEquals(first) && authored.calls == 1)
    }
}
