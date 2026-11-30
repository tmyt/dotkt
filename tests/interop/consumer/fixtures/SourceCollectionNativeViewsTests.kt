import NUnit.Framework.TestAttribute
import ArrayListViews.NativeArrayWrites
import System.Collections.Generic.IReadOnlyList
import kotlin.clr.byref

private class SourceCollectionHolder(var value: List<Int>)
private interface BottomListContract : List<Nothing>
private class MutableBottomList : AbstractMutableList<Nothing>(), BottomListContract {
    override val size: Int get() = 0
    override fun get(index: Int): Nothing = throw IndexOutOfBoundsException()
    override fun add(index: Int, element: Nothing): Unit = error("unreachable element")
    override fun set(index: Int, element: Nothing): Nothing = error("unreachable element")
    override fun removeAt(index: Int): Nothing = throw IndexOutOfBoundsException()
}
private inline fun <reified T> nativeViewChecked(value: Any?): T = value as T
private inline fun <reified T> nativeViewSafe(value: Any?): T? = value as? T

class SourceCollectionNativeViewsTests {
    @TestAttribute fun bottomNullableNativeViewKeepsExactFaceIdentityAndSourceRecovery() {
        val singleton = emptySet<Nothing>()
        val source: Set<Int?> = singleton
        val native = source as System.Collections.Generic.IReadOnlyCollection<Int?>
        check(native.Count == 0)
        check(NativeArrayWrites.EmptyNullableNativeEnumeration(native))
        check(NativeArrayWrites.SameNullableView(native, native))
        NativeArrayWrites.SaveNullableView(native)
        check(NativeArrayWrites.SameSavedNullableView(native))
        check(NativeArrayWrites.SameSavedNullableObject(native))
        check(NativeArrayWrites.SameSavedNullableObject(nativeViewChecked<Any>(native)))
        check(NativeArrayWrites.SameSavedNullableObject(nativeViewSafe<Any>(native)))
        check(NativeArrayWrites.SameSavedNullableObject(nativeViewChecked<Any?>(native)))
        check(NativeArrayWrites.SameSavedNullableObject(nativeViewSafe<Any?>(native)))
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
        val emptyList = emptyList<Nothing>()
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

    @TestAttribute fun sourceValuesAndNativeViewsKeepTheirSeparateIdentityAndLiveSlot() {
        val empty = emptyList<Nothing>()
        val integers: List<Int> = empty
        val holder = SourceCollectionHolder(integers)
        check(holder.value === integers)
        holder.value = integers
        check(holder.value === integers)
        check((MutableBottomList() as? IReadOnlyList<Int>) == null)
        val mutableBottom = MutableBottomList()
        val canonicalNullable = mutableBottom as IReadOnlyList<Int?>
        check((mutableBottom as Any) === (canonicalNullable as Any))
        check(try { NativeArrayWrites.EmptyNullableNativeEnumeration(canonicalNullable); false }
            catch (_: System.InvalidCastException) { true })
        check(empty === emptyList<String>())
        val nativeEmpty = integers as IReadOnlyList<Int>
        check(!NativeArrayWrites.Same(empty, nativeEmpty))
        check(NativeArrayWrites.Same(nativeEmpty, nativeViewChecked<Any>(nativeEmpty)))
        check(NativeArrayWrites.Same(nativeEmpty, nativeViewSafe<Any>(nativeEmpty)))
        check(NativeArrayWrites.Same(nativeEmpty, NativeArrayWrites.SourceViewForWitness(nativeEmpty, 0)))
        check(NativeArrayWrites.Same(empty, NativeArrayWrites.SourceViewForWitness(nativeEmpty, 6)))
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
        val bottomSet = emptySet<Nothing>()
        val integersSet: Set<Int> = bottomSet
        check(bottomSet === emptySet<String>())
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
}
