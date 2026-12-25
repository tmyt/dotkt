import NUnit.Framework.TestAttribute
import ProjectedViewCacheInterop.CollectibleLists
import ProjectedViewCacheInterop.DynamicList
import ProjectedViewCacheInterop.FailingList
import ProjectedViewCacheInterop.FreshLists
import ProjectedViewCacheInterop.IListReader

// The view that a read selects is remembered per runtime type and static view. Every test reads more than once,
// so that both the first selection and the remembered one are observed.
private const val READS = 4

private inline fun <reified E : Throwable> failure(read: () -> Any?): E {
    try { read() } catch (error: Throwable) {
        check(error is E) { "unexpected $error" }
        return error
    }
    error("expected a failure")
}

private fun <T> sizeOf(list: List<T>): Int = list.size
private fun <T> firstOf(list: List<T>): T = list[0]
private fun <T> countOf(collection: Collection<T>): Int = collection.size

private class ListReader : IListReader {
    override fun Read(list: Any?): Int {
        val values = list as List<*>
        check(!values.isEmpty() && values[0] == 7 && values.first() == 7 && 7 in values)
        return (list as Collection<*>).size
    }
    override fun <T> ReadAs(list: Any?): Int {
        val values = list as List<T>
        check(!values.isEmpty() && values[0] == values.first())
        return countOf(values)
    }
}

class ProjectedViewCacheTests {
    @TestAttribute fun eachStaticViewKeepsItsOwnSelection() {
        val value: Any = CollectionStorageInterop.AmbiguousCollectionCounts()
        val integers = value as List<Int>
        val strings = value as List<String>
        val star: List<*> = integers
        repeat(READS) {
            check(integers.size == 2 && sizeOf(integers) == 2 && integers[1] == 1 && !integers.isEmpty())
            failure<IllegalStateException> { star.size }
            check(strings.size == 3 && sizeOf(strings) == 3 && strings[1] == "item" && !strings.isEmpty())
            failure<IllegalStateException> { star[0] }
            failure<IllegalStateException> { star.isEmpty() }
            check(countOf(value as Collection<Int>) == 2 && countOf(value as Collection<String>) == 3)
            failure<IllegalStateException> { countOf(star) }
        }
    }

    @TestAttribute fun eachFamilyKeepsItsOwnSelection() {
        val mutable: Any = MutableListInterop.MutableAndReadOnlyList()
        val entries: Any = CollectionStorageInterop.OrderedDictionaryWithList()
        repeat(READS) {
            val list = mutable as MutableList<*>
            check(list.size == 2 && list[0] == 7 && !list.isEmpty())
            check((mutable as List<String>).size == 3 && (mutable as List<String>)[0] == "other")
            check((mutable as List<Int>).size == 2 && (mutable as List<Int>)[0] == 7)
            failure<IllegalStateException> { (mutable as Collection<*>).size }
            check((entries as List<*>).size == 1 && (entries as List<*>)[0] == "list")
            check((entries as Collection<*>).size == 1 && !(entries as Collection<*>).isEmpty())
        }
    }

    @TestAttribute fun setsAndCollectionsKeepTheirOwnSelection() {
        val source: Any = CollectionStorageInterop.MutableSetAndReadOnlyList()
        val plain: Any = hashSetOf(7, 9)
        repeat(READS) {
            check((source as Set<*>).size == 3 && !(source as Set<*>).isEmpty() && "b" in (source as Set<*>))
            check((source as MutableSet<*>).size == 3 && (source as Set<String>).toList().sorted() == listOf("a", "b", "c"))
            check((source as List<*>).size == 2 && (source as Collection<Int>).size == 2)
            check((source as Collection<String>).size == 3)
            failure<IllegalStateException> { (source as Collection<*>).size }
            check((plain as Set<Any>).size == 2 && (plain as MutableSet<Int>).size == 2 && (plain as Collection<*>).size == 2)
            check((plain as Set<*>).sumOf { it as Int } == 16)
        }
    }

    @TestAttribute fun widenedElementTypesReadTheActualView() {
        val integers: Any = arrayListOf(7, 9)
        val strings: Any = arrayListOf(null, "a")
        repeat(READS) {
            val wide = integers as List<Any?>
            check(wide.size == 2 && wide[0] == 7 && firstOf(wide) == 7 && wide.first() == 7 && !wide.isEmpty())
            check(sizeOf(integers as List<Int>) == 2 && firstOf(integers as List<Int>) == 7)
            check(countOf(integers as Collection<Comparable<Int>>) == 2)
            val nullable = strings as List<Any?>
            check(nullable.size == 2 && nullable[0] == null && firstOf(nullable) == null && nullable[1] == "a")
            check((strings as List<String?>)[0] == null && strings.lastIndex == 1)
        }
    }

    @TestAttribute fun rawListsKeepTheirOwnMembers() {
        val raw: Any = MutableListInterop.RawMutableList()
        val mutable = raw as MutableList<in Int>
        check(!mutable.retainAll(listOf(7, 9)))
        check(mutable.addAll(listOf(11)))
        check(mutable.retainAll(listOf(7, 9)))
        val withDictionary: Any = CollectionStorageInterop.RawListAndDictionary()
        repeat(READS) {
            check((raw as List<*>).size == 2 && (raw as List<*>)[1] == 9 && !(raw as Collection<*>).isEmpty())
            check((raw as MutableList<*>).size == 2 && (raw as MutableList<*>)[1] == 9)
            check((withDictionary as List<*>).size == 2 && (withDictionary as Collection<*>).size == 2)
        }
    }

    @TestAttribute fun memberFailuresKeepTheirIdentityAndAreNotRemembered() {
        val source = FailingList()
        val list = (source as Any) as List<Int>
        val star: List<*> = list
        for (error in listOf<System.Exception>(System.ArgumentException("argument"),
                System.Reflection.TargetInvocationException("invocation", System.Exception("inner")))) {
            source.Failure = error
            repeat(READS) {
                check(failure<Throwable> { list.size } === error)
                check(failure<Throwable> { list.isEmpty() } === error)
                check(failure<Throwable> { list[0] } === error)
                check(failure<Throwable> { star.size } === error)
                check(failure<Throwable> { list.iterator() } === error)
            }
            source.Failure = null
            check(list.size == 2 && star.size == 2 && list[0] == 7 && list.last() == 8)
        }
    }

    @TestAttribute fun instanceDependentInterfacesAreAskedOnEveryRead() {
        val first = DynamicList()
        val key = (first as Any) as System.Collections.IList
        val native = System.Collections.Generic.Dictionary<System.Collections.IList, System.Collections.IList>()
        val map = (native as Any) as MutableMap<System.Collections.IList, System.Collections.IList>
        map[key] = key
        check(map[key] === key && (map as Map<*, *>).containsKey(first as Any?))
        val otherMap = (System.Collections.Generic.Dictionary<System.Collections.IList, System.Collections.IList>()
            as Any) as MutableMap<System.Collections.IList, System.Collections.IList>
        otherMap[key] = key
        check(map == otherMap)
        check(map.remove(key) === key && map.isEmpty())
        val elements = mutableListOf(key)
        val erased: MutableCollection<*> = elements
        check(erased.remove(first as Any?) && elements.isEmpty())
        val destination = (elements as Any) as MutableCollection<in Any?>
        check(destination.add(first) && destination.remove(first))
        val second = DynamicList()
        first.Size = 2
        second.Size = 3
        val list = (first as Any) as List<*>
        val other = (second as Any) as List<*>
        repeat(READS) {
            check(list.size == 2 && other.size == 3 && list[1] == "dynamic1")
            first.IsList = false
            failure<UnsupportedOperationException> { list.size }
            failure<UnsupportedOperationException> { list[1] }
            check(((first as Any) as Collection<*>).size == 2 && other.size == 3)
            first.IsList = true
        }
        // An operation asks for the raw list only when it uses it.
        repeat(READS) {
            first.ListQuestions = 0
            check(!list.iterator().hasNext())
            check(first.ListQuestions == 0)
        }
        val mutable = (first as Any) as MutableList<Any?>
        repeat(READS) { read ->
            first.ListQuestions = 0
            mutable.add(0, "new")
            // At most the test, the cast and the call itself.
            check(first.Inserted == read + 1 && first.ListQuestions <= 3)
        }
    }

    @TestAttribute fun concurrentFirstReadsAgree() {
        val lists = FreshLists.Create()
        FreshLists.Race(8) { thread ->
            for (step in lists.indices) {
                // Half of the threads meet each type through another family or static view first.
                val value = lists[step]!!
                if ((thread and 1) == 0) check((value as List<Int>).size == 2 && (value as List<Any>)[1] == 9)
                check((value as Collection<*>).size == 2 && (value as List<*>)[0] == 7)
                check((value as List<Any>).size == 2 && (value as List<Int>)[1] == 9 && (value as List<*>).last() == 9)
            }
        }
    }

    @TestAttribute fun collectibleTypesUnloadAfterReads() {
        check(CollectibleLists.UnloadsAfterReads(ListReader()))
    }
}
