@file:OptIn(kotlin.ExperimentalUnsignedTypes::class)

package roundtriptests.arraysource

import NUnit.Framework.TestAttribute
import System.Collections.Generic.List as NativeList
import roundtrip.arraysource.*
import kotlin.clr.byref
import kotlin.coroutines.*

private inline fun <reified T> pickImportedJagged(value: Any?): NativeList<Array<Array<T>>> =
    pickNativeList<Array<Array<T>>>(value)

private fun <T> countImportedArrayEntries(values: NativeList<Array<T>>): Int =
    countNativeList<Array<T>>(values)

private fun <T> countImportedBoundArrayEntries(values: NativeList<Array<T>>): Int = countNativeListBound(values)

private fun <T> openImportedArraySet(values: Array<T>): HashSet<Array<T>> = singletonArraySet(values)

private fun <T> replaceOpaqueArray(values: Array<T>, replacement: Array<T>): Array<T> {
    var slot = values
    replaceWithMarker<Array<T>>(null, byref(slot), replacement)
    return readArrayLocation<Array<T>>(byref(slot))
}

class ArraySourceSignatureTests {
    @TestAttribute
    fun localStarArraysKeepRuntimeComponents() {
        checkLocalStarArraySources()
    }

    @TestAttribute
    fun importedStarArraysKeepRuntimeComponents() {
        check(openInlineArray("s").edit { it + "!" } == "s!")
        check(hasNumberArray<Int> { arrayOf(1L) } && !hasNumberArray<Int> { arrayOf("not a number") })
        val wideAllocation: Any = arrayOf<Any?>("not a string array")
        check(!hasExactArray<String> { wideAllocation } && hasExactArray<String> { arrayOf("s") })
        check(readOpenElement<Int>(arrayOfNulls<Any>(1), wideAllocation) { true } == null)
        val addressed = arrayOf("old")
        replaceInlineElement(addressed) { "new" }
        check(addressed[0] == "new")
        val values = arrayOf(29, 31)
        check(firstStarArray(values) == 29)
        val projected: Array<*> = relayStarArray(values)
        check(projected === values && genericStarArray(values) === values)
        values[0] = 37
        check(projected[0] == 37 && projected.iterator().next() == 37)
        val source: GenericArraySource<*> = GenericArraySource(values)
        check(source.values === values && source.values.size == 2 && source.values[0] == 37)
        check(projectedStarArray(values) === values)
        writeProjectedArray(values, 39)
        check(projected[0] == 39 && source.values[0] == 39)
        check(nullableStarArray(values) === values && nullableStarArray(null) == null)
        check(castStarArray(values) === values)
        check(castStarArray(null) == null && castStarArray("not an array") == null)
        check(isStarArray(values) && !isStarArray(null) && !isStarArray("not an array"))
        check(isNullableStarArray(values) && isNullableStarArray(null) && !isNullableStarArray("not an array"))
        val nullable = arrayOf<Int?>(null, 41)
        check(relayStarArray(nullable) === nullable && firstStarArray(nullable) == null)
        nullable[0] = 43
        check(relayStarArray(nullable)[0] == 43)
        val references = arrayOf("a", "b")
        check(genericStarArray(references) === references && firstStarArray(references) == "a")
        references[0] = "changed"
        check(relayStarArray(references)[0] == "changed")
        check(castWritableIntArray(references) === references)
        val objects = arrayOf<Any?>(null)
        writeProjectedArray(objects, 53)
        check(objects[0] == 53)
        val nested = arrayOf(arrayOf(47))
        check(relayStarArray(nested) === nested)
        check((firstStarArray(nested) as Array<*>)[0] == 47)
        val openNested: Any = arrayOf<Array<*>>(arrayOf(59), arrayOf("nested"))
        check(castNestedStarArray(openNested) === openNested)
        check((openNested as Array<Array<*>>)[0][0] == 59)
        check(castNestedStarArray(arrayOf("not nested")) == null)
    }

    @TestAttribute
    fun localArraySignaturesKeepSourceClassifiers() {
        checkLocalArraySources()
    }

    @TestAttribute
    fun nativeGenericArgumentsKeepOpenArrayShapeAcrossDlls() {
        val boxes = arrayOf(ArraySourceBox(42))
        val native = pickNativeArrays<ArraySourceBox<Int>>(boxes)
        check(native.Contains(boxes) && countImportedArrayEntries(native) == 1)
        check(countImportedBoundArrayEntries(native) == 1)
        val jagged = arrayOf(arrayOf(47))
        val nested = pickImportedJagged<Int>(jagged)
        check(nested.Count == 1 && nested.Contains(jagged))
        check(genericStarArray(boxes) === boxes)
    }

    @TestAttribute
    fun importedAliasKeepsArrayShapeWithoutSelectingNativeElementStorage() {
        val boxes = arrayOf(ArraySourceBox(42))
        val set: HashSet<Array<ArraySourceBox<Int>>> = singletonArraySet(boxes)
        check(set.contains(boxes) && openImportedArraySet(boxes).contains(boxes))
    }

    @TestAttribute
    fun erasedMarkerDoesNotChangeImportedRefSlot() {
        val boxes = arrayOf(ArraySourceBox(42))
        val replacement = arrayOf(ArraySourceBox(47))
        check(replaceOpaqueArray(boxes, replacement) === replacement)
    }

    @TestAttribute
    fun importedArraySignaturesKeepSourceClassifiers() {
        check(keyGroup("a", "b", value = "ok") == "strings:2:ok")
        check(keyGroup(3, value = "ok") == "ints:1:ok")
        val edge: ArraySourceEdge<Array<Int>> = IntArraySourceEdge(arrayOf(59))
        check(edge.value()[0] == 59 && readArraySourceEdge(edge)[0] == 59)
        val generic = arrayOf(29, 31)
        val primitive = intArrayOf(37, 41)
        val surface = ArraySourceSurface(generic, primitive, null, arrayOf(generic),
            arrayOf(primitive), arrayOf(43, null))
        val imported: Array<Int> = surface.generic
        val importedPrimitive: IntArray = surface.specialized
        val nested: Array<Array<Int>> = surface.nested
        val mixed: Array<IntArray> = surface.mixed
        val nullableElements: Array<Int?> = surface.nullableElements
        check(imported === generic && importedPrimitive === primitive)
        check(nested[0][1] == 31 && mixed[0][1] == 41)
        check(nullableElements[0] == 43 && nullableElements[1] == null)
        check(surface.echo(generic) === generic && surface.echoSpecialized(primitive) === primitive)
        check(surface.transform(generic) { it } === generic)
        check(surface.optional == null)
        surface.optional = generic
        val optional: Array<Int>? = surface.optional
        check(optional === generic)
        check(GenericArraySource(generic).values === generic)
        check(nestedArraySlot(ArraySourceBox(generic)).value === generic)
        check(charArraySlot(arrayOf('y'))[0] == 'y')
        check(booleanArraySlot(arrayOf(true))[0])
        check(doubleArraySlot(arrayOf(2.5))[0] == 2.5)
        val unsigned: Array<UInt> = unsignedArraySlot(arrayOf(71u))
        val unsignedPrimitive: UIntArray = unsignedSpecializedSlot(uintArrayOf(73u))
        check(unsigned[0] == 71u && unsignedPrimitive[0] == 73u)
        topLevelArray = generic
        val top: Array<Int> = topLevelArray
        check(top === generic && top.firstArraySource() == 29)
        val nestedEdge: ArraySourceEdge<Array<ArraySourceOuter.Nested>> = NestedArrayEdge()
        val innerEdge: ArraySourceEdge<Array<ArraySourceOuter<String>.Inner<Int>>> = InnerArrayEdge()
        check(nestedEdge.value().isEmpty() && innerEdge.value().isEmpty())
        check(ArrayBoundHolder(InnerArrayEdge()).source.value().isEmpty())
        check(keepArrayBound(InnerArrayEdge()).value().isEmpty())
        val inherited: ArraySourceOuter<String>.Inner<Array<Int>> = ArraySourceOuter<String>().Sub(generic)
        check(inherited.value[0] == 29)
        val star: GenericArraySource<*> = GenericArraySource(arrayOf("a", "b"))
        check(star.values.size == 2)
        var completed: Array<Int>? = null
        val suspendBlock: suspend () -> Array<Int> = { suspendArraySource() }
        suspendBlock.startCoroutine(object : Continuation<Array<Int>> {
            override val context: CoroutineContext = EmptyCoroutineContext
            override fun resumeWith(result: Result<Array<Int>>) { completed = result.getOrThrow() }
        })
        check(completed?.get(0) == 67)
        val relayed: suspend (Array<Int>) -> String? = relayArraySource<String> { null }
        var relayedCompleted = false
        val invokeRelayed: suspend () -> String? = { relayed(generic) }
        invokeRelayed.startCoroutine(object : Continuation<String?> {
            override val context: CoroutineContext = EmptyCoroutineContext
            override fun resumeWith(result: Result<String?>) {
                check(result.getOrThrow() == null)
                relayedCompleted = true
            }
        })
        check(relayedCompleted)
        val clrBytes: UByteArray = System.BitConverter.GetBytes(47)
        check(clrBytes.size == 4)
    }
}
