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
    @TestAttribute fun sourceValuesAndNativeViewsKeepTheirSeparateIdentityAndLiveSlot() {
        val empty = NativeArrayWrites.SourceEmptyList() as List<Nothing>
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
        check((empty as Any) === NativeArrayWrites.SourceEmptyList())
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
}
