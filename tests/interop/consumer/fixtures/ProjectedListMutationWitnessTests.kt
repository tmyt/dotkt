package interop.projectedlistmutationwitness

import MutableListInterop.DualMutableList
import NUnit.Framework.TestAttribute

private fun <T> mutateSelectedList(list: MutableList<T>, value: T, old: T) {
    val mutation = {
        val projected: MutableList<in T> = list
        check(projected[0] == old)
        check(projected.set(0, value) == old)
        check(projected.removeAt(0) == value)
    }
    mutation()
}

private fun mutateUnselectedList(list: MutableList<in String>) { list.set(0, "do not infer a view") }
private fun removeFromUnselectedList(list: MutableList<*>) { list.removeAt(0) }

class ProjectedListMutationWitnessTests {
    @TestAttribute fun predicateRemovalKeepsTheIterableElementView() {
        val source: Any = DualMutableList()
        val ints = source as MutableList<Int>
        val objects = source as MutableList<Any?>
        check(ints.removeAll { it == 7 })
        check(objects.retainAll { it == "b" })
        check(ints.size == 1 && ints[0] == 9)
        check(objects.size == 1 && objects[0] == "b")
    }

    @TestAttribute fun projectedSetAndRemoveRetainTheExactObjectView() {
        val native = DualMutableList()
        val exact = (native as Any) as MutableList<Any?>
        val projected: MutableList<in Any?> = exact
        check(projected.set(0, null) == "a")
        check(projected.removeAt(0) == null)
        projected.add(1, "inserted")
        check(exact.size == 3 && exact[0] == "b" && exact[1] == "inserted" && exact[2] == "c")
        val integers = (native as Any) as MutableList<Int>
        check(native.Count == 2 && integers[0] == 7 && integers[1] == 9)
        check((projected as Any) === (native as Any))
        check(exact.retainAll(listOf("b", "c")))
        check(exact.size == 2 && exact[1] == "c" && native.Count == 2)
    }

    @TestAttribute fun starRemovalRetainsTheExactValueView() {
        val native = DualMutableList()
        val exact = (native as Any) as MutableList<Int>
        val projected: MutableList<*> = exact
        check(projected.removeAt(0) == 7)
        check(exact.size == 1 && exact[0] == 9 && native.Count == 1)
        val objects = (native as Any) as MutableList<Any?>
        check(objects.size == 3 && objects[0] == "a")
        val collection: MutableCollection<Int> = exact
        val widened: MutableCollection<in Int> = collection
        check(widened.add(11))
        val sink: MutableList<in Int> = exact
        check(sink.addAll(listOf(11)))
        check(sink.removeAll(listOf(11)))
        check(!sink.removeAll(listOf(11)))
        check(sink.addAll(listOf(13)))
        check(sink.retainAll(listOf(9)))
        check(native.Count == 1 && exact[0] == 9 && objects.size == 3)
    }

    @TestAttribute fun genericCallerAndClosureKeepTheSelectedMutationView() {
        val native = DualMutableList()
        val objects = (native as Any) as MutableList<Any?>
        mutateSelectedList(objects, null, "a")
        check(objects.size == 2 && objects[0] == "b" && native.Count == 2)
        val integers = (native as Any) as MutableList<Int>
        mutateSelectedList(integers, 42, 7)
        check(integers.size == 1 && integers[0] == 9 && objects.size == 2)
    }

    @TestAttribute fun absentWitnessStillRejectsBothAmbiguousMutations() {
        val native = DualMutableList()
        var failures = 0
        try { mutateUnselectedList((native as Any) as MutableList<in String>) }
        catch (_: IllegalStateException) { failures++ }
        try { removeFromUnselectedList((native as Any) as MutableList<*>) }
        catch (_: IllegalStateException) { failures++ }
        check(failures == 2 && native.Count == 2)
        val objects = (native as Any) as MutableList<Any?>
        check(objects.size == 3 && objects[0] == "a")
    }
}
