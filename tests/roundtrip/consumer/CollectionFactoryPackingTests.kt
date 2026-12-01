package roundtriptests.factorypacking

import NUnit.Framework.TestAttribute
import ProjectedConstructionInterop.ObliviousBox
import roundtrip.factorypacking.*
import ProjectedConstructionInterop.NativeListShape

class CollectionFactoryPackingTests {
    @TestAttribute
    fun kotlinListPreservesErasedElementsAndNativeArrayIdentity() {
        val readers = packElement(reader(true))
        readers.add(reader(false))
        check((readers[0] as Any) === NumberReader && (readers[1] as Any) === TextReader)
        check(listOf(true, false).map { reader(it) }.map { it.label() }.joinToString() == "number, text")
        check(mutableListOf(reader(false))[0].label() == "text")
        check(literalElement(reader(true))[0].label() == "number")
        val typed = roundtrip.arrayconversion.importedTypedArray(listOf(reader(true), reader(false)))
        check((typed[0] as Any) === NumberReader && typed[1].label() == "text")
        check(labels(*typed) == "number,text")
        check(labels(*listOf(reader(true), reader(false)).packByIteration()) == "number,text")
        setSelected(false, typed, typed, reader(false))
        check(typed[0].label() == "text")
        check(labels(reader(true), reader(false)) == "number,text")
        check(arrayOf(reader(false))[0].label() == "text")
        check(NativeListShape.IsExact<Reader<Any?>>(System.Collections.Generic.List<Reader<Any?>>()))
        check(!NativeListShape.IsExact<Reader<Any?>>(readers))
        val ints = arrayOf(1)
        check(NativeListShape.IsExact<Array<Int>>(packElement(ints)))
        check(NativeListShape.IsExact<Array<Int>>(forwardArray(ints)))
        check(NativeListShape.IsExact<Array<Int>>(ArrayList<Array<Int>>()))
        val virtual: ListPacker = VirtualListPacker
        check(NativeListShape.IsExact<Array<Int>>(virtual.pack(ints)))
        check(NativeListShape.IsExact<Int>(virtual.pack(1)))
        @Suppress("UNCHECKED_CAST")
        val fromVirtual = virtual.pack(reader(true)) as ArrayList<Reader<Any?>>
        check(fromVirtual[0].label() == "number")
    }
    @TestAttribute
    fun importedProducerKeepsFactoryPacking() {
        verifyCollectionFactoryPacking()
        verifyComposedArrayStorage()
    }

    @TestAttribute
    fun consumerUsesSelectedFactoryOverload() {
        val numbers: Collection<Any> = listOf(7, 8)
        check(copyWithConstructorDefault(numbers)[0] == 7)
        val value = ObliviousBox<MutableList<out Any>>(mutableListOf<String>("consumer"))
        check(value.Value.size == 1)
        check(value.Value[0] == "consumer")
        val source = arrayOf("array element")
        check(listOf(source)[0] === source)
        val forwarded = ObliviousBox<MutableList<out String>>(mutableListOf(*source))
        check(forwarded.Value[0] == "array element")
        val nullable = arrayOf<Int?>(null, 7)
        val copied = copyForwardedArrayList(nullable)
        nullable[1] = 99
        check(copied.size == 2 && copied[0] == null && copied[1] == 7)
        copied.add(8)
        copied[0] = 5
        check(copied[2] == 8 && nullable[0] == null && nullable[1] == 99)
        val native = copyForwardedArrayList(arrayOf(System.TimeSpan.FromTicks(9)))
        check(native.single().Ticks == 9L)
    }
}

private fun <T> forwardPlanes(values: ArrayList<Array<Array<T>>>): ComposedArrayPlanes<T> = packComposedPlanes(values)

@Suppress("UNCHECKED_CAST")
private fun verifyComposedArrayStorage() {
    val leaf: Array<*> = arrayOf(7)
    val row: Array<Array<*>> = arrayOf(leaf)
    // The same Kotlin list type can use two different closed CLR backings.
    val direct = arrayListOf(row)
    val forwarded = packComposedRow(row)
    check((direct as System.Object).GetType() != (forwarded as System.Object).GetType())
    val rows = ComposedArrayRows<Array<*>>(direct, forwarded)
    check(rows.direct === direct && rows.forwarded === forwarded)
    check(rows.direct[0] === row && rows.forwarded[0][0] === leaf)
    val empty = arrayListOf<Array<Array<*>>>()
    rows.direct = empty
    check(rows.direct === empty && rows.direct.isEmpty())
    rows.direct = forwarded
    check(rows.direct === forwarded && rows.direct[0] === row)

    val plane: Array<Array<Array<*>>> = arrayOf(row)
    val planes = arrayListOf(plane)
    val projected = forwardPlanes(planes)
    check(projected.values === planes && projected.values[0] === plane && projected.values[0][0] === row)
    val broadRow = arrayOf<Any?>(leaf)
    val broadPlane = (arrayOf<Array<*>>(broadRow) as Any) as Array<Array<Array<*>>>
    val broadPlanes = arrayListOf(broadPlane)
    val broad = forwardPlanes(broadPlanes)
    check(broad.values === broadPlanes && (broad.values[0][0] as Any) === broadRow && broad.values[0][0][0] === leaf)

    val exactValues = arrayListOf(arrayOf(arrayOf(42)))
    val exact = forwardPlanes(exactValues)
    check(exact.values === exactValues && exact.values[0][0][0] == 42)
    check(NativeListShape.IsExact<Array<Array<Int>>>(exact.values))
    val native = (exact.values as Any) as System.Collections.Generic.List<Array<Array<Int>>>
    check(NativeListShape.FirstPlane(native) === exactValues[0])

    val lists = arrayOf(arrayListOf(42))
    check(((lists as Any) as? Array<ArrayList<Int>>) === lists)
    check(((arrayOf("decoy") as Any) as? Array<ArrayList<Int>>) == null)
    check(((arrayOf(arrayOf("decoy")) as Any) as? Array<Array<ArrayList<Int>>>) == null)
}
