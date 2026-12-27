@file:Suppress("UNCHECKED_CAST")

private class ComparisonArrayBox<T>(val value: T)

class InheritedNativeArrayComparison : RawComparisonArrayObserver()

open class KotlinArrayComparison : Comparable<Any> {
    override fun compareTo(other: Any): Int = (other as Array<ComparisonArrayBox<Int>>)[0].value
}

open class KotlinArraySlot {
    open fun CompareTo(other: System.Array): Int = (other as Array<ComparisonArrayBox<Int>>)[0].value
}

fun checkNativeArrayComparison(receiver: ComparisonArrayObserver): Boolean {
    val original = ComparisonArrayBox("original")
    val array = arrayOf(original)
    val kotlinView = array as Array<ComparisonArrayBox<Int>>
    kotlinView[0] = ComparisonArrayBox(42)

    val comparable = receiver as Comparable<Any>
    val rejected = try {
        comparable.compareTo(array)
        false
    } catch (_: ClassCastException) {
        true
    }
    check(rejected && receiver.Calls == 0 && kotlinView[0].value == 42)
    kotlinView[0] = ComparisonArrayBox(43)
    check(kotlinView[0].value == 43)
    array[0] = original
    check(comparable.compareTo(array) == 1 && receiver.Calls == 1 && receiver.Last === array)
    return try {
        kotlinView[0] = ComparisonArrayBox(44)
        false
    } catch (_: ClassCastException) {
        array[0] === original
    }
}

fun compareKotlinOnlyArray(receiver: Any): Int {
    val array = arrayOf(ComparisonArrayBox("original"))
    val kotlinView = array as Array<ComparisonArrayBox<Int>>
    kotlinView[0] = ComparisonArrayBox(42)
    val privateStorage = arrayOf<Any?>(null)
    privateStorage[0] = array
    return (receiver as Comparable<Any>).compareTo(privateStorage[0]!!)
}
