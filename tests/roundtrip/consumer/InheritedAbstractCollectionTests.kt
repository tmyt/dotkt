package roundtriptests.inheritedabstractcollections

import NUnit.Framework.TestAttribute
import roundtrip.inheritedabstractcollections.*

private class ImportedSet : LibrarySet()
private class ImportedList<T>(elements: List<T>) : LibraryList<T>(elements)
private class ImportedLazy<T>(value: T) : LibraryLazy<T>(value)
private class ImportedEntries : ErasedEntries()
private class ImportedErasedMutableEntries : ErasedMutableEntries()
private class ImportedMutableEntries : MutableEntries()
private class ImportedBase : LibraryBase()
private class SetElementProbe<T>(val value: T)
private class DelegatingSet<E>(private val source: Set<E>) : AbstractSet<E>() {
    override val size: Int get() = source.size
    override fun iterator(): Iterator<E> = source.iterator()
    override fun containsAll(elements: Collection<E>): Boolean {
        val first = SetElementProbe<E?>(source.firstOrNull())
        if (first.value == null && source.isEmpty()) return elements.isEmpty()
        return super.containsAll(elements)
    }
}

private class MutationHost<U> {
    fun remove(rows: IndexedRows<Int, U>): U = rows.removeAt(0)
    fun pop(): (U, IndexedRows<Int, String>) -> String = { _, rows -> rows.removeAt(0) }
    fun replace(): (U, IndexedRows<Int, String>) -> String = { _, rows -> rows.set(1, "changed") }
}

class InheritedAbstractCollectionTests {
    private fun checkConstructedInterfaceElementStorage() {
        val rows = KeyEntries()
        val keys: EntryKeys = rows
        val declared: IndexedEntries<CursorEntry<Any?>> = keys
        @Suppress("UNCHECKED_CAST")
        val stored = TextEntry as CursorEntry<Any?>
        rows.add(0, stored)
        check((declared[0] as Any) === TextEntry)
        val next = CompatibleEntry()
        check((rows.set(0, next) as Any) === TextEntry)
        check(rows.removeAt(0) === next && rows.size == 0)
    }

    @TestAttribute
    fun importedMutableListViewPreservesIndexedMutationResults() {
        val rows: NamedRows = LibraryRows()
        rows.add(0, "inserted")
        check(MutationHost<Int>().replace()(42, rows) == "start")
        check(rows.removeAt(1) == "changed")
        check(MutationHost<Int>().pop()(42, rows) == "inserted")
        rows.add("generic")
        check(MutationHost<String>().remove(rows) == "generic")
        val view: MutableList<String> = rows
        val cursor = view.listIterator()
        cursor.add("one")
        check(cursor.hasPrevious() && cursor.previousIndex() == 0 && cursor.previous() == "one")
        cursor.set("two")
        check(cursor.hasNext() && cursor.hasNext() && cursor.nextIndex() == 0 && cursor.next() == "two")
        cursor.remove()
        check(rows.isEmpty())
    }

    @TestAttribute
    fun importedAbstractSetBaseRetainsItsSourceArityAndOverrides() {
        val original = ImportedSet()
        val source: Set<Any?> = original
        check(!source.isEmpty())
        check(original.emptyCalls == 1)
        check(source.size == 1)
        check(source.contains("x"))
        check(source.iterator().next() == "x")
        check((original as CollectionTag).tag() == "set")
        check(LibrarySet().contains("x"))
        val keyed = KeyedLibraryList<Int, String>(listOf("keyed"))
        check(keyed.contains("keyed") && !keyed.contains("different"))
        val delegating = DelegatingSet(setOf(1, 2))
        check(delegating.containsAll(listOf(1)) && !delegating.containsAll(listOf(3)))
    }

    @TestAttribute
    fun importedGenericAbstractListPreservesElementFrames() {
        checkConstructedInterfaceElementStorage()
        val entries = ImportedEntries()
        val list: List<*> = entries
        val cursor = list.iterator()
        check(cursor.next() === TextEntry && cursor.next() == null)
        check((entries[0] as Any?) === TextEntry)
        val abstractView: AbstractList<CursorEntry<Any?>?> = entries
        check((abstractView[0] as Any?) === TextEntry)
        check(list[0] === TextEntry && list[1] == null)
        check(entries.reads == 6)
        val mutableEntries = ImportedErasedMutableEntries()
        val erasedMutable: MutableList<*> = mutableEntries
        check(erasedMutable[0] === TextEntry && erasedMutable[1] == null)
        check(mutableEntries.reads == 2)
        val mutable = ImportedMutableEntries()
        val mutableView: MutableList<*> = mutable
        check((mutable[0] as Any) === TextEntry && (mutable.indexed(0) as Any) === TextEntry)
        check((mutable.iterator().next() as Any) === TextEntry && mutableView.iterator().next() === TextEntry)
        check(mutableView.listIterator(1).previous() === TextEntry)
        val integers: List<Int> = ImportedList(listOf(7, 9))
        check(integers[0] == 7 && integers[1] == 9)
        val nullable: List<String?> = ImportedList(listOf(null, "x"))
        check(nullable.size == 2)
        check(nullable[0] == null && nullable[1] == "x")
        val control = ImportedBase()
        check(control.value == null)
        check((control as CollectionTag).tag() == "base")
    }

    @TestAttribute
    fun importedInterfaceRetainsItsSourceArity() {
        val text: Lazy<String> = ImportedLazy("x")
        check(text.value == "x" && text.isInitialized())
        val nullable: Lazy<Int?> = ImportedLazy<Int?>(null)
        check(nullable.value == null && nullable.isInitialized())
        val integer: Lazy<Int> = ImportedLazy(7)
        check(integer.value == 7)
    }
}
