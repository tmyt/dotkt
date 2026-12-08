package roundtriptests.constructorselection

import NUnit.Framework.TestAttribute
import roundtrip.constructorselection.*

fun <T> checkImportedGenericSelection(input: T) {
    check(SelectedConstructor<T>(value = input).chosen == 1)
    check(SelectedConstructor<T>(marker = 61).chosen == 2)
}

private class DerivedSelectionOuter(seed: String) : SelectionReferenceOuter<String>(seed)

private fun <T, U> importedInnerFactory(owner: SelectionReferenceOuter<T>):
    (U) -> SelectionReferenceOuter<T>.GenericChild<U> = owner::GenericChild

private fun <T, U> importedUnboundInnerFactory(): (SelectionReferenceOuter<T>, U) -> SelectionReferenceOuter<T>.GenericChild<U> =
    SelectionReferenceOuter<T>::GenericChild

private fun <T> nestedUnboundInnerFactory(): (SelectionReferenceOuter<T>, Int) -> SelectionReferenceOuter<T>.GenericChild<Int> {
    fun <U> make(): (SelectionReferenceOuter<T>, U) -> SelectionReferenceOuter<T>.GenericChild<U> =
        SelectionReferenceOuter<T>::GenericChild
    return make<Int>()
}

private fun <T> deferredInnerFactory(owner: SelectionReferenceOuter<String>): () -> Any = {
    val make: (T) -> SelectionReferenceOuter<String>.GenericChild<T> = owner::GenericChild
    make
}

private fun <T> checkInnerOverloads(owner: SelectionOuter<T>, input: T) {
    val byValue: (T) -> SelectionOuter<T>.Child = owner::Child
    val byMarker: (Int) -> SelectionOuter<T>.Child = owner::Child
    check(byValue(input).chosen == 1)
    check(byMarker(17).chosen == 2)
    val unboundByValue: (SelectionOuter<T>, T) -> SelectionOuter<T>.Child = SelectionOuter<T>::Child
    val unboundByMarker: (SelectionOuter<T>, Int) -> SelectionOuter<T>.Child = SelectionOuter<T>::Child
    check(unboundByValue(owner, input).chosen == 1)
    check(unboundByMarker(owner, 19).chosen == 2)
}

private class ReferenceBox<T>(val value: T) {
    inner class PairWith<U>(val other: U) {
        fun read(): Pair<T, U> = value to other
    }
}

private class ReferenceChoice<T> {
    val chosen: Int
    constructor(value: T) { chosen = 1 }
    constructor(marker: Int) { chosen = 2 }
}

private fun <T> genericConstructorChoice(value: T): Int {
    val make: (T) -> ReferenceChoice<T> = ::ReferenceChoice
    return make(value).chosen
}

private class ReferencePair<A, B>(val first: A, val second: B)

private fun <T> readMixedReference(value: T): Pair<T, Int> {
    class Host {
        fun <U> make(): (T, U) -> ReferencePair<T, U> = ::ReferencePair
    }
    val pair = Host().make<Int>()(value, 47)
    return pair.first to pair.second
}

private fun <T> readCapturedReference(input: T): Pair<T, String> {
    class Captured<U>(val value: U) {
        fun read(): Pair<T, U> = input to value
    }
    class TypeOnly<U>(val tag: U) {
        fun keep(value: T): T = value
    }
    val typeOnly: (String) -> TypeOnly<String> = ::TypeOnly
    check(typeOnly("type").keep(input) == input)
    val make: (String) -> Captured<String> = ::Captured
    return make("capture").read()
}

class SelectedGenericConstructorTests {
    @TestAttribute
    fun localDeclarationsRemainDistinctAfterInstantiation() {
        checkLocalConstructorSelection()
        val create: (String) -> ReferenceBox<String> = ::ReferenceBox
        check(create("local").value == "local")
        check(genericConstructorChoice(44) == 1)
        check(readMixedReference("mixed") == ("mixed" to 47))
        check(readCapturedReference(41) == (41 to "capture"))

        var evaluations = 0
        fun outer(): ReferenceBox<String> {
            evaluations++
            return create("outer")
        }
        val bind: (Int) -> ReferenceBox<String>.PairWith<Int> = outer()::PairWith
        check(evaluations == 1)
        check(bind(42).read() == ("outer" to 42))
        check(bind(43).read() == ("outer" to 43) && evaluations == 1)
        val unbound: (ReferenceBox<String>, Int) -> ReferenceBox<String>.PairWith<Int> = ReferenceBox<String>::PairWith
        check(unbound(create("unbound"), 48).read() == ("unbound" to 48))
    }

    @TestAttribute
    fun importedDeclarationsRemainDistinctAfterInstantiation() {
        val input = selectionInput()
        check(SelectionBoundHolder(input).write("imported") === input)
        check(input.read() == "imported")
        val star: SelectionInvariant<*> = input
        check(SelectionBox(star).value === input)
        val nullableChild = NullableSelectionOuter<Int>(null).Child("nullable")
        check(NullableSelectionHolder(nullableChild).child.value == "nullable")
        val genericHolder = GenericNullableSelectionHolder(109, nullableChild)
        check(genericHolder.marker == 109 && genericHolder.child.value == "nullable")
        check(CovariantSelectionOuter("imported").Child().read() == "imported")
        val genericChild = CovariantSelectionOuter("imported").GenericChild(107)
        check(genericChild.read() == "imported" && genericChild.own == 107)
        check(ReceiverSelectedConstructor { length }.run("receiver") == 8)
        val pair = System.Collections.Generic.KeyValuePair2<Int, String>(key = 79, value = "clr")
        check(pair.Key == 79 && pair.Value == "clr")
        val list = System.Collections.Generic.List<Int>(capacity = 2)
        check(list.Capacity >= 2)
        val factory = System.Threading.ThreadLocal<Int>({ 83 })
        check(factory.Value == 83)
        factory.Dispose()
        check(SelectedConstructor<Int>(value = 3).chosen == 1)
        check(SelectedConstructor<Int>(marker = 5).chosen == 2)
        check(SelectedConstructor<String>(value = "text").chosen == 1)
        check(SelectedConstructor<String>(marker = 7).chosen == 2)
        check(SelectedConstructor<Int?>(value = null).chosen == 1)
        check(NestedSelectedConstructor<Int>(box = SelectionBox(17)).chosen == 1)
        check(NestedSelectedConstructor<Int>(number = SelectionBox(19)).chosen == 2)
        check(MultiSelectedConstructor<Int, String>(first = 23, second = "a").chosen == 1)
        check(MultiSelectedConstructor<Int, String>(number = 31, other = "b").chosen == 2)
        check(NullableSelectedConstructor<Int>(value = null).chosen == 1)
        check(NullableSelectedConstructor<Int>(number = null).chosen == 2)
        check(ArraySelectedConstructor<String>(values = arrayOf("generic")).chosen == 1)
        check(ArraySelectedConstructor<String>(strings = arrayOf("concrete")).chosen == 2)
        val outer = SelectionOuter(67)
        check(outer.Child(value = 71).chosen == 1)
        val secondary = outer.Child(marker = 0)
        check(secondary.chosen == 2 && secondary.value == 67)
        checkImportedGenericSelection(73)
        checkImportedGenericSelection("method")
        checkImportedGenericSelection<Int?>(null)
        checkImportedInnerConstructorReferences()
        val unbound = importedUnboundInnerFactory<String, Int>()
        check(unbound(DerivedSelectionOuter("first"), 41).read() == ("first" to 41))
        check(unbound(SelectionReferenceOuter("second"), 43).read() == ("second" to 43))
        val derived: (DerivedSelectionOuter, Int) -> SelectionReferenceOuter<String>.Child =
            DerivedSelectionOuter::Child
        check(derived(DerivedSelectionOuter("derived"), 45).read() == ("derived" to 45))
        check(nestedUnboundInnerFactory<String>()(SelectionReferenceOuter("nested"), 47).read() == ("nested" to 47))
    }

    private fun checkImportedInnerConstructorReferences() {
        var accesses = 0
        fun getOuter(): DerivedSelectionOuter {
            accesses++
            return DerivedSelectionOuter("captured")
        }
        val make: (Int) -> SelectionReferenceOuter<String>.Child = getOuter()::Child
        check(accesses == 1)
        check(make(17).read() == ("captured" to 17))
        check(make(19).read() == ("captured" to 19))
        check(accesses == 1)

        val generic = importedInnerFactory<String, Int>(SelectionReferenceOuter("generic"))
        check(generic(23).read() == ("generic" to 23))
        checkInnerOverloads(SelectionOuter(29), 31)

        @Suppress("UNCHECKED_CAST")
        val deferred = deferredInnerFactory<Int>(SelectionReferenceOuter("deferred"))() as
            (Int) -> SelectionReferenceOuter<String>.GenericChild<Int>
        check(deferred(37).read() == ("deferred" to 37))
    }
}
