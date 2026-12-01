import NUnit.Framework.TestAttribute
import CollectionFactoryWitness.SelectedBodies
import CollectionFactoryWitness.ExactCopySource
import CollectionFactoryWitness.SplitCopySource
import CollectionFactoryWitness.DualArrayCopySource
import CollectionFactoryWitness.BuilderNativeContracts
import ArrayListViews.NativeArrayWrites
import System.Collections.Generic.IReadOnlyList
import System.Collections.Generic.IList
import System.Collections.Generic.ISet

private fun <T> forwardedNativeArrayList(values: Array<T>): ArrayList<T> = arrayListOf(*values)
private inline fun <reified T> nullableViewChecked(value: Any?): T = value as T
private inline fun <reified T> nullableViewSafe(value: Any?): T? = value as? T
private fun <T> copiedSelectedCollection(values: Collection<T>): ArrayList<T> = ArrayList(values)
private fun <T> buildArrayListDirectly(value: Array<T>): List<Array<T>> = buildList { add(value) }
private fun <T> buildSingleElementList(value: T): List<T> = buildList { add(value) }
private fun <T> forwardBuilderArray(value: Array<T>): List<Array<T>> = buildSingleElementList(value)
private interface ConstructionReader<T> { fun label(): String }
private object ConstructionTextReader : ConstructionReader<String> { override fun label() = "text" }

@Suppress("UNCHECKED_CAST")
private fun constructionReader(): ConstructionReader<Any?> = ConstructionTextReader as ConstructionReader<Any?>

class CollectionFactoryNativeTests {
    @TestAttribute fun completedBuildersKeepReadOnlyNativeStorageAndViews() {
        val list = buildList<String> { add("a"); add("b") }
        BuilderNativeContracts.List(list, list as IReadOnlyList<String>)
        val element = arrayOf(1, 2)
        val direct = buildArrayListDirectly(element)
        val forwarded = forwardBuilderArray(element)
        check(direct[0] === element && forwarded[0] === element)
        val expected = listOf(element)
        check(forwarded == expected && expected == forwarded && forwarded.hashCode() == expected.hashCode())
        BuilderNativeContracts.ArrayElement(direct, direct as IReadOnlyList<Array<Int>>, element)
        BuilderNativeContracts.ArrayElement(forwarded, forwarded as IReadOnlyList<Array<Int>>, element)
        val set = buildSet<String> { add("a"); add("a"); add("b") }
        BuilderNativeContracts.Set(set, set as System.Collections.Generic.IReadOnlyCollection<String>)
        val map = buildMap<String, String> { put("a", "1"); put("b", "2") }
        BuilderNativeContracts.Map(map, map as System.Collections.Generic.IReadOnlyDictionary<String, String>)
    }

    @TestAttribute fun bottomNullableNativeViewKeepsExactFaceIdentityAndSourceRecovery() {
        val singleton = NativeArrayWrites.SourceEmptySet() as Set<Nothing>
        val source: Set<Int?> = singleton
        val native = source as System.Collections.Generic.IReadOnlyCollection<Int?>
        check(native.Count == 0)
        check(NativeArrayWrites.EmptyNullableNativeEnumeration(native))
        check(NativeArrayWrites.SameNullableView(native, native))
        NativeArrayWrites.SaveNullableView(native)
        check(NativeArrayWrites.SameSavedNullableView(native))
        check(NativeArrayWrites.SameSavedNullableObject(native))
        check(NativeArrayWrites.SameSavedNullableObject(nullableViewChecked<Any>(native)))
        check(NativeArrayWrites.SameSavedNullableObject(nullableViewSafe<Any>(native)))
        check(NativeArrayWrites.SameSavedNullableObject(nullableViewChecked<Any?>(native)))
        check(NativeArrayWrites.SameSavedNullableObject(nullableViewSafe<Any?>(native)))
        val alias = native
        check(NativeArrayWrites.SameSavedNullableView(alias))
        val safe = native as? System.Collections.Generic.IReadOnlyCollection<Int?>
        check(safe != null && NativeArrayWrites.SameSavedNullableView(safe))
        check((NativeArrayWrites.EchoNullableCollection(native) as Set<Int?>) === source)
        check((NativeArrayWrites.EchoNullableCollection(native) as? Set<Int?>) === source)
        check((native as Set<Int?>) === source)
        val enumerable = source as System.Collections.Generic.IEnumerable<Int?>
        check(NativeArrayWrites.SameNullableEnumerable(enumerable, enumerable))
        check((enumerable as Set<Int?>) === source)
        val emptyList = NativeArrayWrites.SourceEmptyList() as List<Nothing>
        val nullableList: List<Int?> = emptyList
        val nativeList = nullableList as IReadOnlyList<Int?>
        check(NativeArrayWrites.EmptyNullableNativeEnumeration(nativeList))
        check(NativeArrayWrites.SameNullableView(nativeList, nativeList))
        check(try { NativeArrayWrites.FirstNullable(nativeList); false }
            catch (_: IndexOutOfBoundsException) { true })
        check((nativeList as List<Int?>) === nullableList)
        check(try { NativeArrayWrites.OtherNullableCollection(native) as Set<Int?>; false }
            catch (_: System.InvalidCastException) { true })
        check((NativeArrayWrites.OtherNullableCollection(native) as? Set<Int?>) == null)
        NativeArrayWrites.ResetNullableReads()
        check((NativeArrayWrites.ReadNullableCollection(native, true) as? Set<Int?>) === source)
        check(NativeArrayWrites.NullableReads() == 1)
        check((NativeArrayWrites.ReadNullableCollection(native, false) as? Set<Int?>) == null)
        check(NativeArrayWrites.NullableReads() == 2)
        check(try { NativeArrayWrites.ReadNullableCollection(native, false) as Set<Int?>; false }
            catch (_: System.InvalidCastException) { true })
        check(NativeArrayWrites.NullableReads() == 3)
        check((NativeArrayWrites.ReadNullableCollection(native, true) as Set<Int?>) === source)
        check(NativeArrayWrites.NullableReads() == 4)
        val safeSet = NativeArrayWrites.OtherNullableSet() as? Set<Int?>
        check(safeSet != null && safeSet.size == 1 && safeSet.contains(17) && !safeSet.contains(null) && safeSet.first() == 17)
        val checkedSet = NativeArrayWrites.OtherNullableSet() as Set<Int?>
        check(checkedSet.size == 1 && checkedSet.contains(17) && !checkedSet.contains(null) && checkedSet.first() == 17)
        NativeArrayWrites.ResetNullableReads()
        check((NativeArrayWrites.ReadMaybeNullableCollection(native, 0)!! as? Set<Int?>) === source)
        check(NativeArrayWrites.NullableReads() == 1)
        check((NativeArrayWrites.ReadMaybeNullableCollection(native, 1)!! as? Set<Int?>) == null)
        check(NativeArrayWrites.NullableReads() == 2)
        check(try { NativeArrayWrites.ReadMaybeNullableCollection(native, 2)!! as? Set<Int?>; false }
            catch (_: NullPointerException) { true })
        check(NativeArrayWrites.NullableReads() == 3)
        val nonBottom = setOf<Int?>(1, null)
        val canonical = nonBottom as System.Collections.Generic.IReadOnlyCollection<Int?>
        check((nonBottom as Any) === (canonical as Any) && canonical.Count == 2)
        check((nonBottom as? System.Collections.Generic.IReadOnlyCollection<Int?>) === canonical)
        check(try { NativeArrayWrites.SaveNullableView(canonical); false }
            catch (_: System.InvalidCastException) { true })
        val declared: System.Collections.Generic.IReadOnlyCollection<Int?> = System.Collections.Generic.List<Int?>()
        val unknown: Any = declared
        check((unknown as System.Collections.Generic.IReadOnlyCollection<Int?>) === declared)
        check((unknown as? System.Collections.Generic.IReadOnlyCollection<Int?>) === declared)
    }

    @TestAttribute fun factoryListsRetainTheirNativeClosedElementFaces() {
        val emptyListView = emptyList<Int>() as IReadOnlyList<Int>
        check(emptyListView.Count == 0)
        val emptySetView = emptySet<Int>() as System.Collections.Generic.IReadOnlyCollection<Int>
        check(emptySetView.Count == 0)
        val list = listOf(1, 2, 3)
        check(NativeArrayWrites.First(list as IReadOnlyList<Int>) == 1)
        check(NativeArrayWrites.Sum(list as IReadOnlyList<Int>) == 6)
        val mutable = mutableListOf(1, 2, 3)
        check(NativeArrayWrites.Sum(mutable as IReadOnlyList<Int>) == 6)
        (mutable as IList<Int>).Add(4)
        check(mutable.size == 4 && mutable[3] == 4)
        val arrayList = arrayListOf("first", "second")
        check(NativeArrayWrites.First(arrayList as IReadOnlyList<String>) == "first")
        (arrayList as IList<String>).Add("third")
        check(arrayList.size == 3 && arrayList[2] == "third")
        val singleton = listOf(System.TimeSpan.FromTicks(7))
        check(NativeArrayWrites.First(singleton as IReadOnlyList<System.TimeSpan>).Ticks == 7L)
        val copied = forwardedNativeArrayList(arrayOf(3, 4))
        check(NativeArrayWrites.First(copied as IReadOnlyList<Int>) == 3)
        (copied as IList<Int>).Add(5)
        check(copied.size == 3 && copied[2] == 5)
        val copiedNative = forwardedNativeArrayList(arrayOf(System.TimeSpan.FromTicks(11)))
        check(NativeArrayWrites.First(copiedNative as IReadOnlyList<System.TimeSpan>).Ticks == 11L)
        // Execute the selected bodies rather than marker substitutions. Their
        // copy constructors must enumerate into E, not the ordinary T face.
        for (factory in arrayOf("arrayListOf", "mutableListOf")) {
            val element = intArrayOf(7)
            check(SelectedBodies.First<System.Array, System.Array, IntArray>(factory, element) === element)
            check(SelectedBodies.First<Int, Int, Int>(factory, 8) == 8)
            check(SelectedBodies.First<Any?, Any?, Any?>(factory, null) == null)
            check(SelectedBodies.First<System.TimeSpan, System.TimeSpan, System.TimeSpan>(factory,
                System.TimeSpan.FromTicks(12)).Ticks == 12L)
            val reader = constructionReader()
            val selected = SelectedBodies.First<ConstructionReader<Any?>, ConstructionReader<*>, ConstructionReader<*>>(
                factory, reader)
            check(selected.label() == "text" && (selected as Any) === ConstructionTextReader)
        }
        // A native constructor and a caller's explicit cast are not licensed
        // source collection-copy conversions, even when every value fits E.
        val broad: Any = arrayOf<Any>(intArrayOf(7))
        var rejected = false
        try {
            System.Collections.Generic.List<IntArray>(broad as System.Collections.Generic.IEnumerable<IntArray>)
        } catch (failure: System.InvalidCastException) { rejected = true }
        check(rejected)
        val sourceNumbers: Collection<Any> = listOf(7, 8)
        val copiedNumbers = ArrayList<Any>(sourceNumbers)
        check(copiedNumbers[0] == 7 && copiedNumbers[1] == 8)
        copiedNumbers.add("copy")
        check(sourceNumbers.size == 2 && copiedNumbers[2] == "copy")
        val dual = ForeignStar.Factory.DualAliasListAsObject() as List<Int>
        check(ArrayList<Int>(dual)[0] == 73)
        val split = SplitCopySource()
        val splitCollection: Collection<Any> = split as Collection<Int>
        check(ArrayList<Any>(splitCollection)[0] == 73)
        check(split.Enumerations == 1 && split.Reads == 1 && split.Disposals == 1)
        check(split.RawEnumerations == 0 && split.RawReads == 0)
        val arraySource = DualArrayCopySource() as Collection<IntArray>
        val sourceElement = arraySource.first()
        check(copiedSelectedCollection(arraySource)[0] === sourceElement)
        var nullArgumentRejected = false
        try { ArrayList<Int>(SelectedBodies.NullValue<Collection<Int>>()) }
        catch (failure: System.ArgumentNullException) { nullArgumentRejected = true }
        check(nullArgumentRejected)
        val exact = ExactCopySource<Int>(9)
        val exactCopy = ArrayList<Int>(exact as Collection<Int>)
        check(exactCopy[0] == 9 && exact.Copies == 1 && exact.Enumerations == 0)
        val nativeSource = ExactCopySource<Int>(10)
        val nativeCopy = System.Collections.Generic.List<Int>(nativeSource)
        check(nativeCopy[0] == 10 && nativeSource.Copies == 1 && nativeSource.Enumerations == 0)
        val primitive = intArrayOf(1, 2, 3)
        check(C1Net.Util.Sum(*primitive) == 6)
        check(System.String.Concat(*arrayOf<Any?>("a", 2, null)) == "a2")
        val foreign = System.Collections.Generic.List<Int>()
        foreign.Add(5)
        foreign.Add(6)
        check((foreign as Collection<*>).indices.last == 1)
    }

    @TestAttribute fun factorySetsRetainNativeMutationAndKotlinComparer() {
        val copy = HashSet<Int>(listOf(1, 2))
        check(copy.size == 2 && copy.contains(1) && copy.contains(2))
        val values = hashSetOf(1, 2, 1)
        val native = values as ISet<Int>
        check(native.Contains(2))
        check(native.Add(3) && !native.Add(3))
        check(values.size == 3 && values.contains(3))
        val floating = hashSetOf(0.0, -0.0, Double.NaN)
        val nativeFloating = floating as ISet<Double>
        check(nativeFloating.Contains(0.0) && nativeFloating.Contains(-0.0))
        check(nativeFloating.Contains(Double.NaN))
        check(nativeFloating.Remove(-0.0))
        check(floating.contains(0.0) && !floating.contains(-0.0))
    }
}
