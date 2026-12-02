import NUnit.Framework.TestAttribute
import roundtrip.mutablepolicy.PortableMutableList
import roundtrip.mutablepolicy.PortableMutableSet
import roundtrip.mutablepolicy.PortableMutableCollection
import roundtrip.mutablepolicy.PortableRenderingElement
import roundtrip.mutablepolicy.PortableAuthoredRenderList
import roundtrip.mutablepolicy.renderMutableThroughAny
import roundtrip.mutablepolicy.renderMutableGeneric
import roundtrip.mutablepolicy.renderMutableInline
import roundtrip.mutablepolicy.renderMutableDefault
import roundtrip.mutablepolicy.PortableSuperRenderList
import roundtrip.mutablepolicy.portableReadOnlyBase
import roundtrip.mutablepolicy.portableMutableBase
import roundtrip.mutablepolicy.PortableSelected
import roundtrip.mutablepolicy.PortableNarrowValue
import roundtrip.mutablepolicy.PortableInheritedSelection
import roundtrip.mutablepolicy.print as foreignPrint

private fun print(value: Any?): Any? = value

private class ConsumerSelected<T>(private val value: PortableNarrowValue<T>) : PortableInheritedSelection<T>() {
    override fun selected(): PortableNarrowValue<T> = value
}

private fun checkPortableMutableRendering(value: Any, expected: String) {
    val actual = value.toString()
    check(actual == expected) { "Expected $expected; actual $actual" }
}

private fun renderAbstractMutableList(value: AbstractMutableList<Any?>): String = value.toString()
private fun renderAbstractMutableSet(value: AbstractMutableSet<Any?>): String = value.toString()
private fun renderAbstractMutableCollection(value: AbstractMutableCollection<Any?>): String = value.toString()

class CrossModulePortableMutableRenderingTests {
    @TestAttribute fun opaqueDefaultsRenderEmptyNullableAndValueElements() {
        val selected = PortableSelected(PortableNarrowValue(7))
        check(selected.readSelected() === selected.value && selected.readSelected().element == 7)
        val inherited: PortableInheritedSelection<Int> = ConsumerSelected(selected.value)
        check(inherited.selected() === selected.value && inherited.readSelected() === selected.value)
        val nullableSelected = PortableSelected(PortableNarrowValue<String?>(null))
        check(nullableSelected.readSelected() === nullableSelected.value && nullableSelected.readSelected().element == null)
        check(portableReadOnlyBase(PortableMutableCollection(mutableListOf(1))).contains(1))
        check(portableReadOnlyBase(portableMutableBase(PortableMutableList(mutableListOf("x")))).contains("x"))
        check(portableReadOnlyBase(portableMutableBase(PortableMutableSet(mutableListOf<String?>(null)))).contains(null))
        checkPortableMutableRendering(PortableMutableCollection(mutableListOf<Int>()), "[]")
        checkPortableMutableRendering(PortableMutableList(mutableListOf<Int>()), "[]")
        checkPortableMutableRendering(PortableMutableSet(mutableListOf<Int>()), "[]")
        checkPortableMutableRendering(PortableMutableCollection(mutableListOf<Int?>(1, null, 2)), "[1, null, 2]")
        checkPortableMutableRendering(PortableMutableList(mutableListOf<Int?>(1, null, 2)), "[1, null, 2]")
        checkPortableMutableRendering(PortableMutableSet(mutableListOf<Int?>(1, null, 2)), "[1, null, 2]")
        checkPortableMutableRendering(PortableMutableList(mutableListOf("first", "last")), "[first, last]")
    }

    @TestAttribute fun authoredElementAndCollectionOverridesRemainVirtual() {
        val element = PortableRenderingElement(7)
        checkPortableMutableRendering(PortableMutableList(mutableListOf(element)), "[value:7]")
        check(element.calls == 1)
        checkPortableMutableRendering(PortableMutableCollection(mutableListOf(element)), "[value:7]")
        check(element.calls == 2)
        checkPortableMutableRendering(PortableMutableSet(mutableListOf(element)), "[value:7]")
        check(element.calls == 3)
        element.failRendering = true
        try {
            renderMutableThroughAny(PortableMutableList(mutableListOf(element)))
            error("must throw")
        } catch (failure: IllegalArgumentException) {
            check(failure.message == "element")
        }
        check(element.calls == 4)
        val authored = PortableAuthoredRenderList(mutableListOf(1, 2))
        checkPortableMutableRendering(authored, "authored")
        check(renderMutableThroughAny(authored) == "authored")
        check(renderMutableGeneric(authored) == "authored")
        check(renderMutableInline(authored) { it } == "authored")
        check(renderMutableDefault(authored) == "authored")
        val inherited = PortableSuperRenderList(mutableListOf(1, 2))
        check(renderMutableInline(inherited) { it } == "super:[1, 2]")
        check(renderMutableDefault(inherited) == "super:[1, 2]")
    }

    @TestAttribute fun recursiveDefaultsUseActivePathIdentity() {
        val listValues = mutableListOf<Any?>()
        val list = PortableMutableList(listValues)
        listValues.add(list)
        checkPortableMutableRendering(list, "[(this Collection)]")
        val collectionValues = mutableListOf<Any?>()
        val collection = PortableMutableCollection(collectionValues)
        collectionValues.add(collection)
        checkPortableMutableRendering(collection, "[(this Collection)]")
        val setValues = mutableListOf<Any?>()
        val set = PortableMutableSet(setValues)
        setValues.add(set)
        checkPortableMutableRendering(set, "[(this Collection)]")

        val childValues = mutableListOf<Any?>()
        val child = PortableMutableList(childValues)
        listValues.clear()
        listValues.add(child)
        childValues.add(list)
        checkPortableMutableRendering(list, "[[(this Collection)]]")
        childValues.clear()
        childValues.add(42)
        check(renderMutableGeneric(listOf(child, child)) == "[[42], [42]]")
    }

    @TestAttribute fun authoredIterationAndItsFailureArePreserved() {
        val collection = PortableMutableCollection(mutableListOf(1, 2))
        check(collection.iterations == 0)
        check(renderMutableThroughAny(collection) == "[1, 2]")
        check(collection.iterations == 1)
        collection.failIteration = true
        try {
            renderMutableThroughAny(collection)
            error("must throw")
        } catch (failure: IllegalStateException) {
            check(failure.message == "iteration")
        }
        check(collection.iterations == 2)
    }

    @TestAttribute fun staticNativeAndNestedViewsDoNotRegress() {
        val native = System.Collections.Generic.List<Int>()
        native.Add(1); native.Add(2)
        val nativeView = native as List<Int>
        check(nativeView.toString() == "[1, 2]") { nativeView.toString() }
        val values = mutableListOf<Any?>(native)
        val list: List<*> = PortableMutableList(values)
        check(list.toString() == "[[1, 2]]") { list.toString() }
        val collection: Collection<*> = PortableMutableCollection(values)
        check(collection.toString() == "[[1, 2]]") { collection.toString() }
        val set: Set<*> = PortableMutableSet(values)
        check(set.toString() == "[[1, 2]]") { set.toString() }
        check(renderAbstractMutableList(PortableMutableList(values)) == "[[1, 2]]")
        check(renderAbstractMutableCollection(PortableMutableCollection(values)) == "[[1, 2]]")
        check(renderAbstractMutableSet(PortableMutableSet(values)) == "[[1, 2]]")
    }

    @TestAttribute fun callableAndProducerGenericCallsUseDefaultPolicy() {
        check(print(7) == 7 && foreignPrint(7) == 7)
        val value: Any = PortableMutableList(mutableListOf<Int?>(1, null, 2))
        val render: () -> String = value::toString
        check(render() == "[1, null, 2]")
        check(renderMutableThroughAny(value) == "[1, null, 2]")
        check(renderMutableGeneric(value) == "[1, null, 2]")
        val collection: Any = PortableMutableCollection(mutableListOf(3, 4))
        val set: Any = PortableMutableSet(mutableListOf(5, 6))
        check(renderMutableThroughAny(collection) == "[3, 4]")
        check(renderMutableGeneric(set) == "[5, 6]")
    }
}
