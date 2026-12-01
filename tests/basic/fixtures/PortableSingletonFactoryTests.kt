@file:Suppress("INVISIBLE_MEMBER", "INVISIBLE_REFERENCE")

package portablesingletonfactories

import NUnit.Framework.TestAttribute

private class CountedKey {
    var hashes = 0
    override fun hashCode(): Int { hashes++; return 37 }
}

class PortableSingletonFactoryTests {
    private fun rejectsWrite(write: () -> Unit) {
        try { write() } catch (_: UnsupportedOperationException) { return }
        error("completed builder accepted a write")
    }

    @TestAttribute fun completedBuilderViewsCannotChangeThePublishedStorage() {
        var actions = 0
        lateinit var listBuilder: MutableList<String?>
        lateinit var range: MutableList<String?>
        lateinit var cursor: MutableIterator<Int>
        lateinit var entry: MutableMap.MutableEntry<String, Int>
        val list = buildList<String?> {
            actions++
            check(this is RandomAccess)
            listBuilder = this
            add("discarded")
            clear()
            check(isEmpty())
            add(null)
            add("filtered")
            check(removeAll { it != null })
            range = subList(0, 1)
            range[0] = "ready"
        }
        val set = buildSet<Int> {
            actions++
            add(3)
            cursor = iterator()
            check(cursor.next() == 3)
        }
        val map = buildMap<String, Int> {
            actions++
            put("first", 1)
            entry = entries.single()
            check(entry.setValue(2) == 1)
        }
        check(actions == 3)
        check(list !is MutableList<*> && set !is MutableSet<*> && map !is MutableMap<*, *>)
        rejectsWrite { listBuilder.clear() }
        rejectsWrite { range[0] = null }
        rejectsWrite { cursor.remove() }
        rejectsWrite { entry.setValue(3) }
        // A view obtained from the published list cannot grant write access to its backing list.
        val publishedIterator = list.iterator()
        check(publishedIterator.next() == "ready")
        if (publishedIterator is MutableIterator<*>) rejectsWrite { publishedIterator.remove() }
        val publishedCursor = list.listIterator(list.size)
        check(publishedCursor.previous() == "ready")
        if (publishedCursor is MutableListIterator<*>) rejectsWrite { publishedCursor.remove() }
        val publishedRange = list.subList(0, list.size)
        if (publishedRange is MutableList<*>) rejectsWrite { publishedRange.clear() }
        check(list.single() == "ready" && set.single() == 3 && map["first"] == 2)
        check(list == listOf("ready") && list.hashCode() == listOf("ready").hashCode())
        check(set == setOf(3) && set.hashCode() == setOf(3).hashCode())
        check(map == mapOf("first" to 2) && map.hashCode() == mapOf("first" to 2).hashCode())
        check(buildList<Int>(0) {}.isEmpty() && buildSet<Int> {}.isEmpty() && buildMap<Int, Int> {}.isEmpty())
        val key = CountedKey()
        var atEnd = 0
        val keys = buildSet { add(key); atEnd = key.hashes }
        check(key.hashes == atEnd && keys.size == 1)
        val keyed = buildMap { put(key, 1); atEnd = key.hashes }
        check(key.hashes == atEnd && keyed.size == 1)
        check(keyed.entries.single() in keyed.entries && key.hashes > atEnd)
    }

    @TestAttribute fun buildersDoNotReplaceTheActionException() {
        val failure = IllegalStateException("builder action")
        var calls = 0
        for (kind in 0..2) {
            try {
                when (kind) {
                    0 -> buildList<Int>(1) { calls++; add(1); throw failure }
                    1 -> buildSet<Int>(1) { calls++; add(1); throw failure }
                    else -> buildMap<Int, Int>(1) { calls++; put(1, 1); throw failure }
                }
                error("builder published a result after the action failed")
            } catch (error: IllegalStateException) { check(error === failure) }
        }
        check(calls == 3)
    }

    @TestAttribute fun capacityHintsAreElementCountsWithoutOverflow() {
        for (size in listOf(Int.MIN_VALUE, -1, 0, 1, 2, 3, 100, (1 shl 30) - 1, 1 shl 30, Int.MAX_VALUE)) {
            check(kotlin.collections.mapCapacity(size) == size)
        }
    }

    @TestAttribute fun singletonFactoriesPreserveNullsAndNativeFaces() {
        val pair: Pair<String?, String?> = null to null
        val map = mapOf(pair)
        check(map.size == 1 && map.containsKey(null) && map[null] == null)
        check(map.keys.single() == null && map.values.single() == null)
        val nativeMap = (mapOf("native" to "value") as Any) as System.Collections.IDictionary
        check(nativeMap.Count == 1 && nativeMap.Contains("native") && nativeMap["native"] == "value")
        val set = setOf<String?>(null)
        check(set.size == 1 && null in set && set.single() == null)
        val nativeSet = (set as Any) as System.Collections.Generic.ICollection<String?>
        check(nativeSet.Count == 1 && nativeSet.Contains(null))
    }

    @TestAttribute fun singletonCopiesHaveIndependentEntriesAndStorage() {
        val source = linkedMapOf<String?, Int?>(null to null)
        val copy = source.toMap()
        val entry = source.entries.single()
        entry.setValue(7)
        check(copy.size == 1 && copy.containsKey(null) && copy[null] == null)
        source.clear()
        check(copy.size == 1 && copy.entries.single().key == null)
        val ordinary = linkedMapOf("key" to "before")
        val readonly = ordinary.toMap()
        ordinary["key"] = "after"
        check(readonly["key"] == "before")
    }

    @TestAttribute fun sharedFactoriesKeepDuplicateAndInsertionOrderPolicy() {
        val map = mapOf("b" to 1, "a" to 2, "b" to 3, "c" to 4)
        check(map.keys.toList() == listOf("b", "a", "c") && map["b"] == 3)
        check(setOf("b", "a", "b", "c").toList() == listOf("b", "a", "c"))
        for (capacity in 0..4) {
            val builtMap = buildMap<String?, Int>(capacity) { put("b", 1); put(null, 2); put("a", 3); put("b", 4) }
            check(builtMap.keys.toList() == listOf("b", null, "a") && builtMap["b"] == 4)
            val builtSet = buildSet<String?>(capacity) { add("b"); add(null); add("a"); add("b") }
            check(builtSet.toList() == listOf("b", null, "a"))
        }
    }

    @TestAttribute fun negativeCapacitiesFailBeforeRunningBuilderActions() {
        var actions = 0
        for (capacity in listOf(-1, Int.MIN_VALUE)) {
            var mapFailed = false
            try { buildMap<Int, Int>(capacity) { actions++; put(1, 2) } }
            catch (_: IllegalArgumentException) { mapFailed = true }
            var setFailed = false
            try { buildSet<Int>(capacity) { actions++; add(1) } }
            catch (_: IllegalArgumentException) { setFailed = true }
            var listFailed = false
            try { buildList<Int>(capacity) { actions++; add(1) } }
            catch (_: IllegalArgumentException) { listFailed = true }
            check(mapFailed && setFailed && listFailed && actions == 0)
        }
        var inputs = ""
        fun key(): String { inputs += "k"; return "key" }
        fun value(): Int { inputs += "v"; return 7 }
        check(mapOf(key() to value())["key"] == 7 && inputs == "kv")
        inputs = ""
        check(setOf(key()).single() == "key" && inputs == "k")
    }
}
