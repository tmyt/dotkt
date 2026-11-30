import NUnit.Framework.TestAttribute
import ArrayListViews.NativeArrayWrites
import System.Collections.Generic.IReadOnlyList
import System.Collections.Generic.IList
import System.Collections.Generic.ISet
import kotlin.clr.byref

private fun <T> forwardedNativeArrayList(values: Array<T>): ArrayList<T> = arrayListOf(*values)

class CollectionFactoryNativeTests {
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
        val nonBottom = setOf<Int?>(1, null)
        check((nonBottom as? System.Collections.Generic.IReadOnlyCollection<Int?>) == null)
        check(try { nonBottom as System.Collections.Generic.IReadOnlyCollection<Int?>; false }
            catch (_: System.InvalidCastException) { true })
    }

    @TestAttribute fun sourceValuesAndNativeViewsKeepTheirSeparateIdentityAndLiveSlot() {
        val empty = NativeArrayWrites.SourceEmptyList() as List<Nothing>
        val integers: List<Int> = empty
        check((empty as Any) === NativeArrayWrites.SourceEmptyList())
        val nativeEmpty = integers as IReadOnlyList<Int>
        check(!NativeArrayWrites.Same(empty, nativeEmpty))
        check(nativeEmpty.Count == 0)
        check(try { NativeArrayWrites.First(nativeEmpty); false } catch (_: IndexOutOfBoundsException) { true })
        check((integers as? IReadOnlyList<Int>)!!.Count == 0)
        check(NativeArrayWrites.EmptyNativeEnumeration(nativeEmpty))
        check(NativeArrayWrites.SameList(nativeEmpty, NativeArrayWrites.EchoList(nativeEmpty)))
        check((NativeArrayWrites.EchoList(nativeEmpty) as List<Int>) === integers)
        check((NativeArrayWrites.EchoList(nativeEmpty) as? List<Int>) === integers)
        val transported = NativeArrayWrites.Identity<Any>(nativeEmpty)
        check(NativeArrayWrites.Same(nativeEmpty, transported))
        check((transported as List<Int>) === integers)
        check((nativeEmpty as Any) !is MutableList<*>)
        val strings: List<String> = empty
        val nativeStrings = strings as IReadOnlyList<String>
        check((NativeArrayWrites.EchoList(nativeStrings) as List<String>) === strings)
        val emptySet = NativeArrayWrites.SourceEmptySet() as Set<Nothing>
        val integersSet: Set<Int> = emptySet
        val nativeSet = integersSet as System.Collections.Generic.IReadOnlyCollection<Int>
        check(nativeSet.Count == 0)
        check(NativeArrayWrites.EmptyNativeEnumeration(nativeSet))
        check((NativeArrayWrites.EchoCollection(nativeSet) as Set<Int>) === integersSet)
        check((nativeSet as Any) is Set<*> && (nativeSet as Any) !is List<*>)

        val original = listOf(1, 2)
        val compatible = original as IReadOnlyList<Int>
        check(NativeArrayWrites.Same(original, compatible))

        var slot = nativeEmpty
        val first = listOf(3)
        val second = listOf(4)
        var callbackObservedReplacement = false
        val unchanged = NativeArrayWrites.ReplaceListAndObserve(byref(slot), first as IReadOnlyList<Int>, System.Action {
            callbackObservedReplacement = ((slot as List<Int>) === first)
            slot = second as IReadOnlyList<Int>
        })
        check(callbackObservedReplacement && !unchanged)
        check((slot as List<Int>) === second)
        val unchangedOut = NativeArrayWrites.InitializeListAndObserve(byref(slot), first as IReadOnlyList<Int>, System.Action {
            slot = second as IReadOnlyList<Int>
        })
        check(!unchangedOut && (slot as List<Int>) === second)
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
        val primitive = intArrayOf(1, 2, 3)
        check(C1Net.Util.Sum(*primitive) == 6)
        check(System.String.Concat(*arrayOf<Any?>("a", 2, null)) == "a2")
        val foreign = System.Collections.Generic.List<Int>()
        foreign.Add(5)
        foreign.Add(6)
        check((foreign as Collection<*>).indices.last == 1)
    }

    @TestAttribute fun factorySetsRetainNativeMutationAndKotlinComparer() {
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
