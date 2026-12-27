/*
 * CLR ref/runtime split: default implementations for Collection/List members that have NO equivalent on the substituted
 * BCL types (IReadOnlyCollection<T> / IReadOnlyList<T> only expose Count / this[i] / GetEnumerator). The backend routes a
 * member call `recv.isEmpty()` / `recv.contains(e)` / ... to these statics (mirrors the iterator() bridge). Supplemental
 * Kotlin slots preserve authored overrides. Native defaults use BCL-bound members (size->Count, get->get_Item,
 * iterator->GetEnumerator) rather than reentering a routed member.
 * See docs/design-clr-collection-binding.md.
 */
@file:Suppress("NOTHING_TO_INLINE", "UNCHECKED_CAST")

package kotlin.collections

import DotKt.Runtime.CompilerServices.KotlinMutableCollectionSlots
import DotKt.Runtime.CompilerServices.FunctionDelegate
import DotKt.Runtime.CompilerServices.StarProjectionType
import DotKt.Runtime.CompilerServices.starProjectionRuntimeType
import DotKt.Runtime.CompilerServices.isArrayListStorage
import DotKt.Runtime.CompilerServices.mayNeedArrayPublication
import DotKt.Runtime.CompilerServices.kotlinEnumBox
import DotKt.Runtime.CompilerServices.callableEqualityKey
import DotKt.Runtime.CompilerServices.MembershipParent
import DotKt.Runtime.CompilerServices.indexedMutationView
import DotKt.Runtime.CompilerServices.mutationSelection
import DotKt.Runtime.CompilerServices.mutationToken
import DotKt.Runtime.CompilerServices.mutationParent
import DotKt.Runtime.CompilerServices.selectedViewIterator
import DotKt.Runtime.CompilerServices.addToView
import DotKt.Runtime.CompilerServices.removeFromView
import DotKt.Runtime.CompilerServices.KotlinIteratorValueSlot
import DotKt.Runtime.CompilerServices.KotlinListIteratorValueSlot
import DotKt.Runtime.CompilerServices.KotlinMutableCollectionAddSlot
import DotKt.Runtime.CompilerServices.KotlinMutableIteratorSlots
import DotKt.Runtime.CompilerServices.KotlinMutableListSlots
import DotKt.Runtime.CompilerServices.KotlinMutableListSetSlot
import DotKt.Runtime.CompilerServices.KotlinMutableListRemoveAtSlot
import DotKt.Runtime.CompilerServices.KotlinCollectionDefaultSlots
import DotKt.Runtime.CompilerServices.KotlinListDefaultSlots
import DotKt.Runtime.CompilerServices.projectedViewSelection
import DotKt.Runtime.CompilerServices.ProjectedViewSelection
import DotKt.Runtime.CompilerServices.mutableParent
import DotKt.Runtime.CompilerServices.mutableCollectionReplaceErased
import DotKt.Runtime.CompilerServices.mutableListGetErased
import DotKt.Runtime.CompilerServices.mutableListSelection
import DotKt.Runtime.CompilerServices.selectedMutableListCount
import DotKt.Runtime.CompilerServices.selectedMutableListGet
import DotKt.Runtime.CompilerServices.selectedMutableListInsert
import DotKt.Runtime.CompilerServices.mutableListAddErased
import DotKt.Runtime.CompilerServices.selectedMutableListRemoveAt
import DotKt.Runtime.CompilerServices.selectedMutableListSet
import DotKt.Runtime.CompilerServices.projectedCollectionCountErased
import DotKt.Runtime.CompilerServices.projectedListCountErased
import DotKt.Runtime.CompilerServices.projectedMutableListCountErased
import DotKt.Runtime.CompilerServices.projectedSetCountErased
import DotKt.Runtime.CompilerServices.projectedMembershipContainsErased
import DotKt.Runtime.CompilerServices.projectedViewIterator
import DotKt.Runtime.CompilerServices.projectedViewCountErased
import DotKt.Runtime.CompilerServices.projectedMutableSetCountErased
import DotKt.Runtime.CompilerServices.projectedMutableCollectionCountErased
import DotKt.Runtime.CompilerServices.projectedListViewGetErased

/** Variance-independent mutable-list face used after `MutableIterable<out T>` has widened its element type. */
@kotlin.clr.ClrTypeAlias("System.Collections.IList")
private interface ClrRawMutableList {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Count") val count: Int
    @kotlin.clr.ClrIntrinsic("get_Item") fun get(index: Int): Any?
    @kotlin.clr.ClrIntrinsic("RemoveAt") fun removeAt(index: Int): Unit
}

// Only exact List<T> storage guarantees that this indexed sequence is the
// selected List/Collection view. Native operations on other receivers retain
// their own dispatch. Delegate needles need Kotlin's callable equality.
// An array needle needs publication only if a selected comparison observes it.
// Null means to use the ordinary operation.
internal fun arrayListKotlinIndex(source: Any, element: Any?, last: Boolean): Int? {
    if (element !is FunctionDelegate && callableEqualityKey(element) === null && !mayNeedArrayPublication(element)) return null
    if (!source.starProjectionRuntimeType().isArrayListStorage()) return null
    val list = source as ClrRawMutableList
    val count = list.count
    val step = if (last) -1 else 1
    var index = if (last) count - 1 else 0
    while (index >= 0 && index < count) {
        if (list.get(index) == element) return index
        index += step
    }
    return -1
}

internal fun arrayListRemoveByEquality(source: Any, element: Any?): Boolean? {
    val index = arrayListKotlinIndex(source, element, last = false) ?: return null
    if (index < 0) return false
    (source as ClrRawMutableList).removeAt(index)
    return true
}

private class ClrErasedMutableIteratorAdapter<T>(source: Any) : MutableIterator<T>, KotlinIteratorValueSlot {
    private val iterator = source as MutableIterator<*>
    override fun hasNext(): Boolean = iterator.hasNext()
    override fun next(): T = dotktNextValue() as T
    override fun dotktNextValue(): Any? = if (iterator is KotlinIteratorValueSlot) iterator.dotktNextValue() else iterator.next()
    override fun remove() = iterator.remove()
}

private class ClrProjectedIterator<T>(private val iterator: Iterator<Any?>) : Iterator<T>, KotlinIteratorValueSlot {
    override fun hasNext(): Boolean = iterator.hasNext()
    override fun next(): T = iterator.next() as T
    override fun dotktNextValue(): Any? = iterator.next()
}

public fun <T> clrProjectedIterator(iterable: Any): Iterator<T> =
    ClrProjectedIterator(iteratorOverRawEnumerable(iterable))

public fun <T> clrProjectedViewIterator(source: Any, preferredView: Any?, family: Int): Iterator<T> {
    val iterator = projectedViewIterator(source, preferredView, family) ?: return clrProjectedIterator(source)
    return ClrProjectedIterator(iterator)
}

public fun <T> clrProjectedViewIsEmpty(source: Any, preferredView: Any?, family: Int): Boolean {
    val slots = source as? KotlinCollectionDefaultSlots
    return slots?.dotktIsEmpty() ?: (projectedViewCountErased(source, preferredView, family) == 0)
}

public fun <T> clrProjectedViewContains(source: Any, preferredView: Any?, family: Int, element: Any?): Boolean =
    viewContains<Any?>(source, preferredView, family, element, null)

// P is the physical argument of the static view, not the logical type of
// the needle. A missing token means there is no proven closed application.
private fun <P> queryIterator(source: Any, preferredView: Any?, family: Int, physical: Any?): Iterator<Any?> =
    if (physical == null) clrProjectedViewIterator<Any?>(source, preferredView, family)
    else iteratorOverExactView<P, Any?>(source, physical, family)

private fun queryToken(source: Any, preferredView: Any?, family: Int, physical: Any?): Any? =
    if (physical != null && DotKt.Runtime.CompilerServices.canUseExactView(source, preferredView, family)) physical else null

private fun <P> queryContains(source: Any, preferredView: Any?, family: Int, element: Any?, exact: Any?): Boolean {
    val native = if (exact == null) projectedMembershipContainsErased(source, preferredView, family, element)
        else DotKt.Runtime.CompilerServices.exactMembership<P>(source, family, element, exact)
    if (native != null) return native
    val iterator = queryIterator<P>(source, preferredView, family, exact)
    while (iterator.hasNext()) if (iterator.next() == element) return true
    return false
}

@PublishedApi
internal fun <P> viewContains(source: Any, preferredView: Any?, family: Int, element: Any?, physical: Any?): Boolean {
    val slots = source as? KotlinCollectionDefaultSlots
    if (slots != null) return slots.dotktContains(element)
    return queryContains<P>(source, preferredView, family, element, queryToken(source, preferredView, family, physical))
}

public fun <T> clrProjectedViewContainsAll(source: Any, preferredView: Any?, family: Int, elements: Collection<T>): Boolean =
    viewContainsAll<Any?, T>(source, preferredView, family, elements, null)

@PublishedApi
internal fun <P, T> viewContainsAll(source: Any, preferredView: Any?, family: Int, elements: Collection<T>, physical: Any?): Boolean {
    val slots = source as? KotlinCollectionDefaultSlots
    if (slots != null) return slots.dotktContainsAll(elements)
    val iterator = elements.iterator()
    if (!iterator.hasNext()) return true
    val exact = queryToken(source, preferredView, family, physical)
    do {
        if (!queryContains<P>(source, preferredView, family, iterator.next(), exact)) return false
    } while (iterator.hasNext())
    return true
}

public fun <T> clrProjectedViewRemove(source: Any, preferredView: Any?, family: Int, element: Any?): Boolean =
    viewRemove<Any?>(source, preferredView, family, element, null)

@PublishedApi
internal fun <P> viewRemove(source: Any, preferredView: Any?, family: Int, element: Any?, physical: Any?): Boolean {
    val exact = mutationToken<P>(source, preferredView, family, physical)
    val parent = if (exact == null) mutationParent(mutationSelection(source, preferredView, family)) else null
    return removeFromView<P>(source, parent, element, exact)
}

public fun <T> clrProjectedViewGet(source: Any, preferredView: Any?, family: Int, index: Int): T =
    (if (family == 6) mutableListGetErased(source, index, preferredView)
    else projectedListViewGetErased(source, preferredView, index)) as T

@PublishedApi
internal fun <P> viewFindIndex(source: Any, preferredView: Any?, family: Int, element: Any?, physical: Any?, last: Boolean): Int {
    val slots = source as? KotlinListDefaultSlots
    if (slots != null) return if (last) slots.dotktLastIndexOf(element) else slots.dotktIndexOf(element)
    var found = -1
    var index = 0
    val exact = queryToken(source, preferredView, family, physical)
    val iterator = queryIterator<P>(source, preferredView, family, exact)
    while (iterator.hasNext()) {
        if (iterator.next() == element) {
            if (!last) return index
            found = index
        }
        index++
    }
    return found
}

public fun <T> clrProjectedViewIndexOf(source: Any, preferredView: Any?, family: Int, element: Any?): Int =
    viewFindIndex<Any?>(source, preferredView, family, element, null, false)

public fun <T> clrProjectedViewLastIndexOf(source: Any, preferredView: Any?, family: Int, element: Any?): Int =
    viewFindIndex<Any?>(source, preferredView, family, element, null, true)

public fun <T> clrProjectedViewListIterator(source: Any, preferredView: Any?, family: Int): ListIterator<T> {
    val slots = source as? KotlinListDefaultSlots
    if (slots != null) return ClrErasedListIteratorAdapter(slots.dotktListIterator())
    return ClrProjectedListIterationView<T>(source, preferredView, family).listIterator()
}

public fun <T> clrProjectedViewListIteratorAt(source: Any, preferredView: Any?, family: Int, index: Int): ListIterator<T> {
    val slots = source as? KotlinListDefaultSlots
    if (slots != null) return ClrErasedListIteratorAdapter(slots.dotktListIteratorAt(index))
    return ClrProjectedListIterationView<T>(source, preferredView, family).listIterator(index)
}

public fun <T> clrProjectedViewSubList(source: Any, preferredView: Any?, family: Int, fromIndex: Int, toIndex: Int): List<T> {
    val slots = source as? KotlinListDefaultSlots
    if (slots != null) return slots.dotktSubList(fromIndex, toIndex) as List<T>
    return ClrProjectedListView(source, fromIndex, toIndex, preferredView)
}

public fun <T> clrCollIsEmpty(c: Collection<T>): Boolean = c.size == 0

/** Raw ICollection Add — VOID on the BCL (the Kotlin changed-Boolean wrapper is [clrCollAdd]). */
@kotlin.clr.ClrIntrinsic("Add")
public fun <T> MutableCollection<T>.clrCollNativeAdd(element: T): Unit = TODO("clr binding should be implemented")

/**
 * `MutableCollection.add`: preserve an authored Kotlin result. Only a native void `ICollection<T>.Add`
 * needs a size comparison (a native set silently ignores a duplicate).
 */
public fun <T> clrCollAdd(c: MutableCollection<T>, element: T): Boolean {
    val slots = c as? KotlinMutableCollectionAddSlot
    if (slots != null) return slots.dotktAdd(element)
    val before = c.size
    c.clrCollNativeAdd(element)
    return c.size != before
}

public fun <T> clrProjectedCollAdd(c: Any, view: Any?, family: Int, element: Any?): Boolean =
    viewAdd<Any?>(c, view, family, element, null)

@PublishedApi
internal fun <P> viewAdd(c: Any, view: Any?, family: Int, element: Any?, physical: Any?): Boolean {
    val slots = c as? KotlinMutableCollectionAddSlot
    if (slots != null) return slots.dotktAdd(element)
    val exact = mutationToken<P>(c, view, family, physical)
    val parent = if (exact == null) mutationParent(mutationSelection(c, view, family)) else null
    return addToView<P>(c, parent, element, exact)
}

public fun <T> clrProjectedListAdd(list: Any, sourceWitness: Any?, element: T): Boolean =
    mutableListAddErased(list, element, sourceWitness)

public fun <T> clrProjectedCollIsEmpty(c: Any): Boolean {
    val slots = c as? KotlinCollectionDefaultSlots
    return slots?.dotktIsEmpty() ?: (projectedCollectionCountErased(c) == 0)
}

public fun <T> clrProjectedListIsEmpty(c: Any): Boolean {
    val slots = c as? KotlinCollectionDefaultSlots
    return slots?.dotktIsEmpty() ?: (projectedListCountErased(c) == 0)
}

public fun <T> clrProjectedMutableListIsEmpty(c: Any): Boolean {
    val slots = c as? KotlinCollectionDefaultSlots
    return slots?.dotktIsEmpty() ?: (projectedMutableListCountErased(c) == 0)
}

public fun <T> clrProjectedSetIsEmpty(c: Any): Boolean {
    val slots = c as? KotlinCollectionDefaultSlots
    return slots?.dotktIsEmpty() ?: (projectedSetCountErased(c) == 0)
}

public fun <T> clrProjectedMutableSetIsEmpty(c: Any): Boolean {
    val slots = c as? KotlinCollectionDefaultSlots
    return slots?.dotktIsEmpty() ?: (projectedMutableSetCountErased(c) == 0)
}

public fun <T> clrProjectedMutableCollIsEmpty(c: Any): Boolean {
    val slots = c as? KotlinCollectionDefaultSlots
    return slots?.dotktIsEmpty() ?: (projectedMutableCollectionCountErased(c) == 0)
}

public fun <T> clrProjectedCollContains(c: Any, element: T): Boolean {
    val slots = c as? KotlinCollectionDefaultSlots
    if (slots != null) return slots.dotktContains(element)
    val native = projectedMembershipContainsErased(c, null, 1, element)
    if (native != null) return native
    val iterator = iteratorOverRawEnumerable(c)
    while (iterator.hasNext()) if (iterator.next() == element) return true
    return false
}

public fun <T> clrProjectedCollContainsAll(c: Any, elements: Collection<T>): Boolean {
    val slots = c as? KotlinCollectionDefaultSlots
    if (slots != null) return slots.dotktContainsAll(elements)
    for (element in elements) if (!clrProjectedCollContains(c, element)) return false
    return true
}

public fun <T> clrProjectedCollAddAll(c: Any, view: Any?, family: Int, elements: Collection<T>): Boolean =
    viewAddAll<Any?, T>(c, view, family, elements, null)

@PublishedApi
internal fun <P, T> viewAddAll(c: Any, view: Any?, family: Int, elements: Collection<T>, physical: Any?): Boolean {
    val slots = c as? KotlinMutableCollectionSlots
    if (slots != null) return slots.dotktAddAll(elements)
    val values = clrCollSnapshot(elements)
    if (values.isEmpty()) return false
    val authored = c as? KotlinMutableCollectionAddSlot
    val exact = mutationToken<P>(c, view, family, physical)
    val parent = if (authored == null && exact == null) mutationParent(mutationSelection(c, view, family)) else null
    var changed = false
    for (element in values) if (authored?.dotktAdd(element) ?: addToView<P>(c, parent, element, exact)) changed = true
    return changed
}

public fun <T> clrProjectedCollRemoveAll(c: Any, view: Any?, family: Int, elements: Collection<T>): Boolean =
    viewRemoveAll<Any?, T>(c, view, family, elements, null)

@PublishedApi
internal fun <P, T> viewRemoveAll(c: Any, view: Any?, family: Int, elements: Collection<T>, physical: Any?): Boolean {
    val slots = c as? KotlinMutableCollectionSlots
    if (slots != null) return slots.dotktRemoveAll(elements)
    val values = clrCollSnapshot(elements)
    if (values.isEmpty()) return false
    return filterView<P, T>(c, view, family, values, physical, retain = false)
}

public fun <T> clrProjectedCollRetainAll(c: Any, view: Any?, family: Int, elements: Collection<T>): Boolean =
    viewRetainAll<Any?, T>(c, view, family, elements, null)

@PublishedApi
internal fun <P, T> viewRetainAll(c: Any, view: Any?, family: Int, elements: Collection<T>, physical: Any?): Boolean {
    val slots = c as? KotlinMutableCollectionSlots
    if (slots != null) return slots.dotktRetainAll(elements)
    return filterView<P, T>(c, view, family, clrCollSnapshot(elements), physical, retain = true)
}

@kotlin.clr.ClrTypeAlias("System.Collections.Generic.IList")
private interface IndexedRemoval<P> {
    @kotlin.clr.ClrIntrinsic("get_Item") fun get(index: Int): P
    fun RemoveAt(index: Int)
}

// Keep the chosen List's positions: its native Remove(value) may equate
// elements Kotlin distinguishes (for example, opposite signed zeros).
private fun <P, T> filterView(c: Any, view: Any?, family: Int, values: ArrayList<T>, physical: Any?, retain: Boolean): Boolean {
    val exact = mutationToken<P>(c, view, family, physical)
    val selected = if (exact == null) mutationSelection(c, view, family) else null
    val list = if (selected == null && family != 4) c as? IndexedRemoval<P> else null
    val indexed = if (selected != null) indexedMutationView(c, selected) else null
    val parent = if (selected == null || indexed != null) null else mutationParent(selected)
    var changed = false
    if (list == null && indexed == null && !retain) {
        for (element in values) while (removeFromView<P>(c, parent, element, exact)) changed = true
        return changed
    }
    val current = ArrayList<Any?>()
    if (list != null) {
        val size = (c as MembershipParent<P>).count
        for (i in 0 until size) current.add(kotlinEnumBox(boxPhysical(list.get(i)), exact as StarProjectionType))
    } else if (indexed != null) {
        val size = selectedMutableListCount(c, indexed)
        for (i in 0 until size) current.add(selectedMutableListGet(c, i, indexed))
    } else {
        val iterator = if (selected != null) selectedViewIterator(c, selected) else iteratorOverExactView<P, Any?>(c, exact!!, family)
        while (iterator.hasNext()) current.add(iterator.next())
    }
    var index = 0
    for (element in current) {
        if (clrProjectedCollContains(values, element) == retain) {
            index++
        } else if (indexed != null || list != null) {
            if (list != null) list.RemoveAt(index) else selectedMutableListRemoveAt(c, index, indexed!!)
            changed = true
        } else if (removeFromView<P>(c, parent, element, exact)) changed = true
    }
    return changed
}

public fun <T> clrProjectedListAddAllAt(list: Any, sourceWitness: Any?, index: Int, elements: Collection<T>): Boolean {
    val slots = list as? KotlinMutableListSlots
    if (slots != null) return slots.dotktAddAllAt(index, elements)
    return insertAllAt(list, sourceWitness, index, elements, null)
}

private fun <T> insertAllAt(list: Any, sourceWitness: Any?, index: Int, elements: Collection<T>, slice: ClrProjectedMutableSubList<T>?): Boolean {
    val selection = mutableListSelection(list, sourceWitness)
    val size = selectedMutableListCount(list, selection)
    if (index < 0 || index > size) throw IndexOutOfBoundsException()
    var at = index
    var changed = false
    for (element in clrCollSnapshot(elements)) {
        selectedMutableListInsert(list, at, element, selection)
        slice?.resized(1)
        at++
        changed = true
    }
    return changed
}

public fun <T> clrProjectedListSet(list: Any, sourceWitness: Any?, index: Int, element: T): Any? {
    val slots = list as? KotlinMutableListSetSlot
    if (slots != null) return slots.dotktSet(index, element)
    val selection = mutableListSelection(list, sourceWitness)
    val old = selectedMutableListGet(list, index, selection)
    selectedMutableListSet(list, index, element, selection)
    return old
}

public fun <T> clrProjectedListAddAt(list: Any, sourceWitness: Any?, index: Int, element: T) {
    selectedMutableListInsert(list, index, element, mutableListSelection(list, sourceWitness))
}

public fun <T> clrProjectedListRemoveAt(list: Any, sourceWitness: Any?, index: Int): Any? {
    val slots = list as? KotlinMutableListRemoveAtSlot
    if (slots != null) return slots.dotktRemoveAt(index)
    val selection = mutableListSelection(list, sourceWitness)
    val old = selectedMutableListGet(list, index, selection)
    selectedMutableListRemoveAt(list, index, selection)
    return old
}

public fun <T> clrProjectedListIndexOf(list: Any, element: T): Int {
    val slots = list as? KotlinListDefaultSlots
    if (slots != null) return slots.dotktIndexOf(element)
    var index = 0
    val iterator = iteratorOverRawEnumerable(list)
    while (iterator.hasNext()) {
        if (iterator.next() == element) return index
        index++
    }
    return -1
}

public fun <T> clrProjectedListLastIndexOf(list: Any, element: T): Int {
    val slots = list as? KotlinListDefaultSlots
    if (slots != null) return slots.dotktLastIndexOf(element)
    var found = -1
    var index = 0
    val iterator = iteratorOverRawEnumerable(list)
    while (iterator.hasNext()) {
        if (iterator.next() == element) found = index
        index++
    }
    return found
}

// ---- Kotlin-only mutation members: capability dispatch, then the BCL default -----------------------------------
//
// Mutable `iterator` / `addAll` / `removeAll` / `retainAll` / `addAll(index, …)` are VIRTUAL Kotlin members of
// `MutableIterable` / `MutableCollection` / `MutableList` with no matching slot on their BCL operational faces.
// Interface dispatchers and the concrete alias defaults below share the following contract:
//
//   * a Kotlin implementer carries the matching compiler-authored [KotlinMutableIteratorSlots] /
//     [KotlinMutableCollectionSlots] / [KotlinMutableListSlots] interface, so its (possibly overridden) member is
//     reached through a real virtual slot;
//   * a BCL-backed receiver has no Kotlin body. Its selected view supplies the operations that have a
//     physical slot (`Remove`, `Insert`, `GetEnumerator`) plus the already-routed [clrCollAdd] / [clrCollContains].
//
// The capability test is on a NON-generic interface on purpose — see the notes on the slot interfaces:
// a constructed test would be defeated by an element type erased to `System.Object` at the call site and would then
// silently skip a user override.
//
// Every default SNAPSHOTS the collection it iterates before mutating, so the self-aliasing forms are defined rather
// than throwing a concurrent-modification error out of a BCL enumerator: `c.removeAll(c)` empties `c`,
// `c.retainAll(c)` leaves it unchanged, and `c.addAll(c)` appends the original contents once.

/** Snapshot any Kotlin collection into a private list, so a mutation of the receiver cannot invalidate iteration. */
private fun <T> clrCollSnapshot(source: Collection<T>): ArrayList<T> {
    val out = ArrayList<T>()
    for (e in source) out.add(e)
    return out
}

/** `MutableCollection.addAll`: Kotlin slot if the receiver has one, else element-wise [clrCollAdd]. */
public fun <T> clrCollAddAll(c: MutableCollection<T>, elements: Collection<T>): Boolean {
    val slots = c as? KotlinMutableCollectionSlots
    if (slots != null) return slots.dotktAddAll(elements)
    var changed = false
    for (e in clrCollSnapshot(elements)) if (clrCollAdd(c, e)) changed = true
    return changed
}

/**
 * `MutableCollection.removeAll`: Kotlin slot if the receiver has one, else remove EVERY occurrence of each named
 * element (Kotlin's contract is "removes all of this collection's elements that are also contained in [elements]",
 * so a duplicate in the receiver must not survive).
 */
public fun <T> clrCollRemoveAll(c: MutableCollection<T>, elements: Collection<T>): Boolean {
    val slots = c as? KotlinMutableCollectionSlots
    if (slots != null) return slots.dotktRemoveAll(elements)
    var changed = false
    for (e in clrCollSnapshot(elements)) while (c.remove(e)) changed = true
    return changed
}

/**
 * `MutableCollection.retainAll`: Kotlin slot if the receiver has one, else drop every element of the receiver that
 * is not contained in [elements]. Both sides are snapshotted first so `c.retainAll(c)` is a well-defined no-op.
 */
public fun <T> clrCollRetainAll(c: MutableCollection<T>, elements: Collection<T>): Boolean {
    val slots = c as? KotlinMutableCollectionSlots
    if (slots != null) return slots.dotktRetainAll(elements)
    val keep = clrCollSnapshot(elements)
    var changed = false
    for (e in clrCollSnapshot(c)) if (!clrCollContains(keep, e)) { c.remove(e); changed = true }
    return changed
}

/** `MutableList.addAll(index, elements)`: Kotlin slot if the receiver has one, else element-wise `Insert`. */
public fun <T> clrListAddAllAt(list: MutableList<T>, index: Int, elements: Collection<T>): Boolean {
    val slots = list as? KotlinMutableListSlots
    if (slots != null) return slots.dotktAddAllAt(index, elements)
    var at = index
    var changed = false
    for (e in clrCollSnapshot(elements)) { list.add(at, e); at++; changed = true }
    return changed
}

/** Native storage queries honor authored slots; default bodies retain their non-dispatching search below. */
public fun <T> clrCollStorageContains(c: Collection<T>, element: T): Boolean {
    val slots = c as? KotlinCollectionDefaultSlots
    if (slots != null) return slots.dotktContains(element)
    return clrCollContains(c, element)
}

public fun <T> clrCollContains(c: Collection<T>, element: T): Boolean {
    // Keep the generic Collection operation's own static preference for foreign
    // values; authored default bodies must not recurse through their own slots.
    if (c !is KotlinCollectionDefaultSlots) return c.contains(element)
    for (x in c) if (x == element) return true
    return false
}

public fun <T> clrCollContainsAll(c: Collection<T>, elements: Collection<T>): Boolean {
    for (e in elements) if (!clrCollContains(c, e)) return false
    return true
}

// `MutableList.set(i,e)` / `removeAt(i)` RETURN the previous/removed element in Kotlin, but `IList<T>.set_Item` /
// `RemoveAt` are VOID on the BCL — binding the calls directly to the void slots underflows the stack when the return is
// consumed (`val old = list.set(i,e)` -> InvalidProgramException). Kotlin implementers have their own value-returning
// slots. Only foreign native lists need the previous-value emulation: read, perform the void mutation, then return.
/** Raw IList set_Item — VOID on the BCL (the value-returning wrapper is [clrListSet]). */
@kotlin.clr.ClrIntrinsic("set_Item")
public fun <T> MutableList<T>.clrListNativeSet(index: Int, element: T): Unit = TODO("clr binding should be implemented")

/** Raw IList RemoveAt — VOID on the BCL (the value-returning wrapper is [clrListRemoveAt]). */
@kotlin.clr.ClrIntrinsic("RemoveAt")
public fun <T> MutableList<T>.clrListNativeRemoveAt(index: Int): Unit = TODO("clr binding should be implemented")

public fun <T> clrListSet(list: MutableList<T>, index: Int, element: T): T {
    val slots = list as? KotlinMutableListSetSlot
    if (slots != null) return slots.dotktSet(index, element) as T
    val old = list[index]
    list.clrListNativeSet(index, element)
    return old
}

public fun <T> clrListRemoveAt(list: MutableList<T>, index: Int): T {
    val slots = list as? KotlinMutableListRemoveAtSlot
    if (slots != null) return slots.dotktRemoveAt(index) as T
    val old = list[index]
    list.clrListNativeRemoveAt(index)
    return old
}

/** Native storage dispatch is separate from default search, so an authored default cannot reenter its slot. */
public fun <T> clrListStorageIndexOf(list: List<T>, element: T): Int {
    val slots = list as? KotlinListDefaultSlots
    if (slots != null) return slots.dotktIndexOf(element)
    return clrListIndexOf(list, element)
}

public fun <T> clrListIndexOf(list: List<T>, element: T): Int = list.indexOfFirst { it == element }

public fun <T> clrListLastIndexOf(list: List<T>, element: T): Int = list.indexOfLast { it == element }

// Native access stays here; the unchanged upstream AbstractList owns cursor policy.
private class ClrListIterationView<T>(private val backing: List<T>) : AbstractList<T>() {
    override val size: Int get() = backing.size
    override fun get(index: Int): T = backing[index]
}

public fun <T> clrListListIterator(list: List<T>, index: Int): ListIterator<T> =
    ClrListIterationView(list).listIterator(index)

// MutableList aliases IList<T>, whose IEnumerable<T>.GetEnumerator surface cannot represent Kotlin's
// remove/set/add iterator contract. Keep that semantic adapter here, beside the other Kotlin<->CLR list defaults,
// and build it only from MutableList operations that bir2cir already maps to IList<T>.
// CLR IList has no structural version. Check the observable size at each
// movement and edit, not just at hasNext: the caller can mutate in between.
// Same-size replacements remain visible. Only successful cursor edits change
// the expected size, without taking a new snapshot of unrelated changes.
internal abstract class ClrListCursor(start: Int, private var expectedSize: Int) {
    protected var cursor = start
        private set
    private var last = -1

    init {
        if (start < 0 || start > expectedSize) throw IndexOutOfBoundsException()
    }

    protected fun hasMore(size: Int): Boolean {
        checkSize(size)
        return cursor < expectedSize
    }

    protected fun checkSize(size: Int) {
        if (size != expectedSize) throw ConcurrentModificationException()
    }

    protected fun nextPosition(size: Int): Int {
        if (!hasMore(size)) throw NoSuchElementException()
        return cursor
    }

    protected fun previousPosition(size: Int): Int {
        checkSize(size)
        if (cursor == 0) throw NoSuchElementException()
        return cursor - 1
    }

    // Commit only after the indexer succeeds. An exception must not make an
    // unread element the target of remove/set or skip it on retry.
    protected fun moved(index: Int, next: Int) {
        last = index
        cursor = next
    }

    protected fun currentIndex(): Int {
        if (last < 0) throw IllegalStateException()
        return last
    }

    protected fun removed() {
        if (last < cursor) cursor--
        last = -1
        expectedSize--
    }

    protected fun inserted() {
        cursor++
        last = -1
        expectedSize++
    }
}

// BCL List invalidates its enumerator even on replacement. Its exact type
// guarantees that the indexed view is the same sequence. Never substitute
// an indexer for a derived class's own enumeration implementation.
internal fun <T> arrayListReadCursor(source: Any): Iterator<T>? {
    val type = source.starProjectionRuntimeType()
    if (!type.isArrayListStorage()) return null
    return ArrayListReadCursor<T>(source as ClrRawMutableList, type.getGenericArguments()[0])
}

private class ArrayListReadCursor<T>(private val source: ClrRawMutableList, private val element: StarProjectionType) :
    ClrListCursor(0, source.count), Iterator<T>, KotlinIteratorValueSlot {
    override fun hasNext(): Boolean = hasMore(source.count)
    override fun next(): T = dotktNextValue() as T
    override fun dotktNextValue(): Any? {
        val i = nextPosition(source.count)
        val value = kotlinEnumBox(source.get(i), element)
        moved(i, i + 1)
        return value
    }
}

private class ClrMutableListIterator<T>(private val list: MutableList<T>, index: Int) :
    ClrListCursor(index, if (index < 0) 0 else list.size), MutableListIterator<T> {
    override fun hasNext(): Boolean = hasMore(list.size)
    override fun next(): T {
        val i = nextPosition(list.size)
        val value = list[i]
        moved(i, i + 1)
        return value
    }
    override fun hasPrevious(): Boolean = cursor > 0
    override fun previous(): T {
        val i = previousPosition(list.size)
        val value = list[i]
        moved(i, i)
        return value
    }
    override fun nextIndex(): Int = cursor
    override fun previousIndex(): Int = cursor - 1
    override fun remove() {
        val i = currentIndex()
        checkSize(list.size)
        list.removeAt(i)
        removed()
    }
    override fun set(element: T) {
        val i = currentIndex()
        checkSize(list.size)
        list[i] = element
    }
    override fun add(element: T) {
        checkSize(list.size)
        list.add(cursor, element)
        inserted()
    }
}

private class ClrRawMutableListIterator<T>(private val list: ClrRawMutableList) :
    ClrListCursor(0, list.count), MutableIterator<T>, KotlinIteratorValueSlot {
    override fun hasNext(): Boolean = hasMore(list.count)
    override fun next(): T = dotktNextValue() as T
    override fun dotktNextValue(): Any? {
        val i = nextPosition(list.count)
        val value = list.get(i)
        moved(i, i + 1)
        return value
    }
    override fun remove() {
        val i = currentIndex()
        checkSize(list.count)
        list.removeAt(i)
        removed()
    }
}

// MutableIterable aliases covariant IEnumerable<T>, whose GetEnumerator return cannot represent Kotlin's
// remove-capable MutableIterator<T>. Kotlin implementers carry a compiler-authored non-generic slot preserving their
// exact override. Use the selected indexed face, not an unrelated raw list. Other BCL
// mutable collections snapshot enumeration; ordinary removals invoke their exact closed ICollection<T> view. If an
// earlier equal occurrence would make Remove(value) target the wrong element, rebuild the collection from the snapshot
// without the exact last-returned occurrence.
private class ClrErasedMutableCollectionIterator<T>(
    private val collection: Any,
    private val parent: StarProjectionType?,
    private val snapshot: MutableList<Any?>,
) : MutableIterator<T>, KotlinIteratorValueSlot {
    private var index = 0
    private var lastIndex = -1

    override fun hasNext(): Boolean = index < snapshot.size
    override fun next(): T = dotktNextValue() as T
    override fun dotktNextValue(): Any? {
        if (!hasNext()) throw NoSuchElementException()
        val value = snapshot[index]
        lastIndex = index
        index++
        return value
    }
    override fun remove() {
        if (lastIndex < 0) throw IllegalStateException("next() has not been called")
        val selected = parent ?: throw UnsupportedOperationException("MutableIterable has no mutable CLR collection surface")
        val value = snapshot[lastIndex]
        var earlierEqual = false
        var at = 0
        while (at < lastIndex) {
            if (snapshot[at] == value) { earlierEqual = true; break }
            at++
        }
        snapshot.removeAt(lastIndex)
        index--
        if (earlierEqual) {
            val replacement = arrayOfNulls<Any?>(snapshot.size)
            at = 0
            while (at < snapshot.size) { replacement[at] = snapshot[at]; at++ }
            mutableCollectionReplaceErased(collection, selected, replacement)
        } else {
            removeFromView<Any?>(collection, selected, value, null)
        }
        lastIndex = -1
    }
}

public fun <T> clrMutableViewIterator(iterable: Any, preferred: Any?, family: Int): MutableIterator<T> {
    val slots = iterable as? KotlinMutableIteratorSlots
    if (slots != null) return ClrErasedMutableIteratorAdapter(slots.dotktIterator())
    if (iterable.starProjectionRuntimeType().isArrayListStorage())
        return ClrRawMutableListIterator(iterable as ClrRawMutableList)
    // An actual invariant ICollection<T> argument is already the contract,
    // including an explicitly supplied dictionary pair view.
    val token = preferred as StarProjectionType?
    val supplied = when {
        family == 5 && token != null && token.isInstanceOfType(iterable) -> ProjectedViewSelection(family, token)
        family == 2 -> DotKt.Runtime.CompilerServices.mutableEnumerableParent(iterable, token, explicit = true)
        else -> null
    }
    val selected = supplied ?: projectedViewSelection(iterable, token, family)
    val view = selected.view
    if (view == null && iterable is ClrRawMutableList && !selected.rawListIsStorage(iterable))
        return ClrRawMutableListIterator(iterable)
    // An Enumerable does not imply a Collection. Only its own element
    // construction can provide indexed movement or a remove capability.
    val writable = if (selected.family == 2)
        DotKt.Runtime.CompilerServices.mutableEnumerableParent(iterable, view, explicit = false) else selected
    if (writable?.view != null) {
        val list = indexedMutationView(iterable, writable)
        if (list != null) return ClrProjectedMutableListIterator(iterable, list, 0)
    }
    val snapshot = ArrayList<Any?>()
    val source = selectedViewIterator(iterable, selected)
    while (source.hasNext()) snapshot.add(source.next())
    return ClrErasedMutableCollectionIterator<T>(iterable, writable?.view?.let { mutableParent(it) }, snapshot)
}

public fun <T> clrMutableListListIterator(list: MutableList<T>, index: Int): MutableListIterator<T> =
    ClrMutableListIterator(list, index)

private class ClrProjectedMutableListIterator<T>(
    private val list: Any,
    private val selection: ProjectedViewSelection,
    index: Int,
) : ClrListCursor(index, selectedMutableListCount(list, selection)),
    MutableListIterator<T>, KotlinIteratorValueSlot, KotlinListIteratorValueSlot {
    override fun hasNext(): Boolean = hasMore(selectedMutableListCount(list, selection))
    override fun next(): T = dotktNextValue() as T
    override fun dotktNextValue(): Any? {
        val i = nextPosition(selectedMutableListCount(list, selection))
        val value = selectedMutableListGet(list, i, selection)
        moved(i, i + 1)
        return value
    }
    override fun hasPrevious(): Boolean = cursor > 0
    override fun previous(): T = dotktPreviousValue() as T
    override fun dotktPreviousValue(): Any? {
        val i = previousPosition(selectedMutableListCount(list, selection))
        val value = selectedMutableListGet(list, i, selection)
        moved(i, i)
        return value
    }
    override fun nextIndex(): Int = cursor
    override fun previousIndex(): Int = cursor - 1
    override fun remove() {
        val i = currentIndex()
        checkSize(selectedMutableListCount(list, selection))
        selectedMutableListRemoveAt(list, i, selection)
        removed()
    }
    override fun set(element: T) {
        val i = currentIndex()
        checkSize(selectedMutableListCount(list, selection))
        selectedMutableListSet(list, i, element, selection)
    }
    override fun add(element: T) {
        checkSize(selectedMutableListCount(list, selection))
        selectedMutableListInsert(list, cursor, element, selection)
        inserted()
    }
}

private class ClrErasedListIteratorAdapter<T>(source: Any) : ListIterator<T>, KotlinIteratorValueSlot, KotlinListIteratorValueSlot {
    private val iterator = source as ListIterator<*>
    override fun hasNext(): Boolean = iterator.hasNext()
    override fun next(): T = dotktNextValue() as T
    override fun dotktNextValue(): Any? = if (iterator is KotlinIteratorValueSlot) iterator.dotktNextValue() else iterator.next()
    override fun hasPrevious(): Boolean = iterator.hasPrevious()
    override fun previous(): T = dotktPreviousValue() as T
    override fun dotktPreviousValue(): Any? = if (iterator is KotlinListIteratorValueSlot) iterator.dotktPreviousValue() else iterator.previous()
    override fun nextIndex(): Int = iterator.nextIndex()
    override fun previousIndex(): Int = iterator.previousIndex()
}

private class ClrErasedMutableListIteratorAdapter<T>(source: Any) : MutableListIterator<T>, KotlinIteratorValueSlot, KotlinListIteratorValueSlot {
    private val iterator = source as MutableListIterator<T>
    override fun hasNext(): Boolean = iterator.hasNext()
    override fun next(): T = dotktNextValue() as T
    override fun dotktNextValue(): Any? = if (iterator is KotlinIteratorValueSlot) iterator.dotktNextValue() else iterator.next()
    override fun hasPrevious(): Boolean = iterator.hasPrevious()
    override fun previous(): T = dotktPreviousValue() as T
    override fun dotktPreviousValue(): Any? = if (iterator is KotlinListIteratorValueSlot) iterator.dotktPreviousValue() else iterator.previous()
    override fun nextIndex(): Int = iterator.nextIndex()
    override fun previousIndex(): Int = iterator.previousIndex()
    override fun remove() = iterator.remove()
    override fun set(element: T) = iterator.set(element)
    override fun add(element: T) = iterator.add(element)
}

public fun <T> clrProjectedMutableListIterator(list: Any, preferredView: Any?): MutableListIterator<T> {
    val slots = list as? KotlinListDefaultSlots
    if (slots != null) return ClrErasedMutableListIteratorAdapter(slots.dotktListIterator())
    return ClrProjectedMutableListIterator(list, mutableListSelection(list, preferredView), 0)
}

public fun <T> clrProjectedMutableListListIterator(list: Any, preferredView: Any?, index: Int): MutableListIterator<T> {
    val slots = list as? KotlinListDefaultSlots
    if (slots != null) return ClrErasedMutableListIteratorAdapter(slots.dotktListIteratorAt(index))
    if (index < 0) throw IndexOutOfBoundsException()
    return ClrProjectedMutableListIterator(list, mutableListSelection(list, preferredView), index)
}

public fun <T> clrProjectedListIterator(list: Any): ListIterator<T> {
    val slots = list as? KotlinListDefaultSlots
    if (slots != null) return ClrErasedListIteratorAdapter(slots.dotktListIterator())
    return ClrProjectedListIterationView<T>(list, null, 3).listIterator()
}

public fun <T> clrProjectedListListIterator(list: Any, index: Int): ListIterator<T> {
    val slots = list as? KotlinListDefaultSlots
    if (slots != null) return ClrErasedListIteratorAdapter(slots.dotktListIteratorAt(index))
    return ClrProjectedListIterationView<T>(list, null, 3).listIterator(index)
}

private class ClrProjectedListIterationView<T>(
    private val backing: Any,
    private val preferredView: Any?,
    private val family: Int,
) : AbstractList<T>() {
    override val size: Int get() = projectedViewCountErased(backing, preferredView, family)
    override fun get(index: Int): T = projectedListViewGetErased(backing, preferredView, index) as T
}

// The native boundary supplies only backing storage; the unchanged upstream skeleton supplies Kotlin policy.
private class ClrSubList<T>(private val backing: List<T>, private val fromIndex: Int, private val toIndex: Int) : AbstractList<T>() {
    init { clrCheckSubListBounds(backing.size, fromIndex, toIndex) }

    override val size: Int get() = toIndex - fromIndex
    override fun get(index: Int): T {
        AbstractList.checkElementIndex(index, size)
        return backing[fromIndex + index]
    }
}

public fun <T> clrListSubList(list: List<T>, fromIndex: Int, toIndex: Int): List<T> = ClrSubList(list, fromIndex, toIndex)

private fun clrCheckSubListBounds(size: Int, fromIndex: Int, toIndex: Int) {
    AbstractList.checkRangeIndexes(fromIndex, toIndex, size)
}

private class ClrProjectedListView<T>(
    private val backing: Any,
    private val fromIndex: Int,
    private val toIndex: Int,
    private val preferredView: Any?,
) : AbstractList<T>() {
    init { clrCheckSubListBounds(projectedViewCountErased(backing, preferredView, 3), fromIndex, toIndex) }

    override val size: Int get() = toIndex - fromIndex
    override fun get(index: Int): T {
        AbstractList.checkElementIndex(index, size)
        return projectedListViewGetErased(backing, preferredView, fromIndex + index) as T
    }
    override fun subList(fromIndex: Int, toIndex: Int): List<T> {
        clrCheckSubListBounds(size, fromIndex, toIndex)
        return ClrProjectedListView(backing, this.fromIndex + fromIndex, this.fromIndex + toIndex, preferredView)
    }
}

public fun <T> clrProjectedListSubList(list: Any, fromIndex: Int, toIndex: Int): List<T> {
    val slots = list as? KotlinListDefaultSlots
    if (slots != null) {
        val result = slots.dotktSubList(fromIndex, toIndex)
        return (result as? List<T>)
            ?: ClrProjectedListView(result, 0, projectedListCountErased(result), null)
    }
    return ClrProjectedListView(list, fromIndex, toIndex, null)
}

private class ClrProjectedMutableSubList<T>(
    private val backing: Any,
    private val preferredView: Any?,
    private val start: Int,
    private var end: Int,
    private val parent: ClrProjectedMutableSubList<T>? = null,
) : MutableList<T> {
    override fun equals(other: Any?): Boolean = DotKt.Runtime.CompilerServices.structuralEquals(this, other, 0)
    override fun hashCode(): Int = DotKt.Runtime.CompilerServices.structuralHash(this, 0)
    override fun toString(): String = DotKt.Runtime.CompilerServices.defaultKotlinCollectionDescription(this)

    init { clrCheckSubListBounds(projectedViewCountErased(backing, preferredView, 6), start, end) }

    override val size: Int get() = end - start

    private fun checkElement(index: Int) {
        if (index < 0 || index >= size) throw IndexOutOfBoundsException()
    }

    private fun checkPosition(index: Int) {
        if (index < 0 || index > size) throw IndexOutOfBoundsException()
    }

    fun resized(delta: Int) {
        end += delta
        parent?.resized(delta)
    }

    override fun get(index: Int): T {
        checkElement(index)
        return mutableListGetErased(backing, start + index, preferredView) as T
    }
    override fun set(index: Int, element: T): T {
        checkElement(index)
        return clrProjectedListSet<T>(backing, preferredView, start + index, element) as T
    }
    override fun add(element: T): Boolean { add(size, element); return true }
    override fun add(index: Int, element: T) {
        checkPosition(index)
        selectedMutableListInsert(backing, start + index, element, mutableListSelection(backing, preferredView))
        resized(1)
    }
    override fun addAll(elements: Collection<T>): Boolean = addAll(size, elements)
    override fun addAll(index: Int, elements: Collection<T>): Boolean {
        checkPosition(index)
        if (backing is KotlinMutableListSlots) {
            val count = elements.size
            if (!backing.dotktAddAllAt(start + index, elements)) return false
            resized(count)
            return true
        }
        return insertAllAt(backing, preferredView, start + index, elements, this)
    }
    override fun removeAt(index: Int): T {
        checkElement(index)
        val removed = clrProjectedListRemoveAt<T>(backing, preferredView, start + index) as T
        resized(-1)
        return removed
    }
    override fun remove(element: T): Boolean {
        val index = indexOf(element)
        if (index < 0) return false
        removeAt(index)
        return true
    }
    override fun removeAll(elements: Collection<T>): Boolean {
        var changed = false
        var index = size - 1
        while (index >= 0) {
            if (elements.contains(get(index))) { removeAt(index); changed = true }
            index--
        }
        return changed
    }
    override fun retainAll(elements: Collection<T>): Boolean {
        var changed = false
        var index = size - 1
        while (index >= 0) {
            if (!elements.contains(get(index))) { removeAt(index); changed = true }
            index--
        }
        return changed
    }
    override fun clear() {
        var index = size - 1
        while (index >= 0) { removeAt(index); index-- }
    }
    override fun isEmpty(): Boolean = size == 0
    override fun contains(element: T): Boolean = indexOf(element) >= 0
    override fun containsAll(elements: Collection<T>): Boolean = clrCollContainsAll(this, elements)
    override fun indexOf(element: T): Int = clrListIndexOf(this, element)
    override fun lastIndexOf(element: T): Int = clrListLastIndexOf(this, element)
    override fun iterator(): MutableIterator<T> = listIterator()
    override fun listIterator(): MutableListIterator<T> = ClrMutableListIterator(this, 0)
    override fun listIterator(index: Int): MutableListIterator<T> = ClrMutableListIterator(this, index)
    override fun subList(fromIndex: Int, toIndex: Int): MutableList<T> {
        clrCheckSubListBounds(size, fromIndex, toIndex)
        return ClrProjectedMutableSubList(backing, preferredView, start + fromIndex, start + toIndex, this)
    }
}

private class ClrMutableSubList<T>(
    private val backing: MutableList<T>,
    private val fromIndex: Int,
    toIndex: Int,
) : AbstractMutableList<T>() {
    private var viewSize: Int = toIndex - fromIndex

    init { clrCheckSubListBounds(backing.size, fromIndex, toIndex) }

    override val size: Int get() = viewSize

    private fun checkElement(index: Int) {
        if (index < 0 || index >= size) throw IndexOutOfBoundsException()
    }

    private fun checkPosition(index: Int) {
        if (index < 0 || index > size) throw IndexOutOfBoundsException()
    }

    override fun get(index: Int): T {
        checkElement(index)
        return backing[fromIndex + index]
    }

    override fun set(index: Int, element: T): T {
        checkElement(index)
        return backing.set(fromIndex + index, element)
    }

    override fun add(index: Int, element: T) {
        checkPosition(index)
        backing.add(fromIndex + index, element)
        viewSize++
        modCount++
    }

    override fun removeAt(index: Int): T {
        checkElement(index)
        val removed = backing.removeAt(fromIndex + index)
        viewSize--
        modCount++
        return removed
    }
}

public fun <T> clrMutableListSubList(
    list: MutableList<T>,
    fromIndex: Int,
    toIndex: Int,
): MutableList<T> {
    val slots = list as? KotlinListDefaultSlots
    if (slots != null) {
        return slots.dotktSubList(fromIndex, toIndex) as MutableList<T>
    }
    return ClrMutableSubList(list, fromIndex, toIndex)
}

public fun <T> clrProjectedMutableListSubList(list: Any, preferredView: Any?, fromIndex: Int, toIndex: Int): MutableList<T> {
    val slots = list as? KotlinListDefaultSlots
    if (slots != null) {
        val result = slots.dotktSubList(fromIndex, toIndex)
        return (result as? MutableList<T>)
            ?: ClrProjectedMutableSubList(result, null, 0, projectedMutableListCountErased(result))
    }
    return ClrProjectedMutableSubList(list, preferredView, fromIndex, toIndex)
}
