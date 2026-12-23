// Collection types in an invariant member signature must round-trip from the
// producer DLL without conflating read-only and mutable applications.
package nestedlist

import System.Collections.Generic.List as ClrList

fun <A> appendToRow(value: A, rows: ClrList<ClrList<A>>) { rows[0].Add(value) }
fun <A> appendInArray(value: A, rows: Array<ClrList<A>>) { rows[0].Add(value) }
fun <A> appendNative(value: A, list: ClrList<A>) { list.Add(value) }

class Crate<X>(val v: X)
class Store<S>(val value: S)

// nested read-only List inside a user generic — the headline #29 slot (param + return).
fun <T> useNested(s: Crate<List<T>>): Int = s.v.size
fun <T> boxOfList(items: List<T>): Crate<List<T>> = Crate(items)

// a DEEPER user-generic nest (Store) — same read-only identity must round-trip.
fun <T> stateOfList(items: List<T>): Store<List<T>> = Store(items)

// A nested mutable list must still be writable to the consumer.
fun <T> boxOfMutable(items: MutableList<T>): Crate<MutableList<T>> = Crate(items)
fun <T> useNestedMutable(s: Crate<MutableList<T>>): Int { s.v.add(s.v[0]); return s.v.size }

// Each pair has the same CLR head but a different Kotlin classifier.
fun echoSet(items: Set<String>): Set<String> = items
fun echoCollection(items: Collection<String>): Collection<String> = items
fun echoMutableSet(items: MutableSet<String>): MutableSet<String> = items
fun echoMutableCollection(items: MutableCollection<String>): MutableCollection<String> = items

class NestedCollectionSlots(
    val set: Crate<Set<String>>,
    @kotlin.clr.ClrField val collection: Crate<Collection<String>>,
)

fun routeNested(items: Crate<Set<String>>): Int = 1
fun routeNested(items: Crate<Collection<String>>): Int = 2

// A member carrier cannot restore these positions: the Kotlin collection identity is part of the declaration edge
// itself. All three type-level positions share source hierarchy metadata with nullable-generic erasure.
open class CollectionEdge<T>(val value: T)
class ReadonlyCollectionBase : CollectionEdge<List<String>>(listOf("base edge"))

interface CollectionContract<T>
class ReadonlyCollectionInterface : CollectionContract<List<String>>

class CollectionBound<T : CollectionEdge<List<String>>>(val value: T)

// Both producers move this one edge. Nullable-generic recording runs first and owns the less-erased `T?`; the later
// collection producer must merge without overwriting that source truth with its already-erased view.
open class MixedCollectionEdge<T>
class MixedCollectionDerived<T> : MixedCollectionEdge<List<T?>>()

class NullableCollectionBase : CollectionEdge<List<String?>>(listOf<String?>(null))
class StarCollectionBase : CollectionEdge<List<*>>(listOf<Any?>("star edge"))

interface NullableEdge<T>
// T? adds a physical witness to the middle interface. Its second source
// argument is itself erased; neither rewrite creates another source edge.
interface NullableMiddle<T, B> : NullableEdge<T?>
interface NullablePropertyView<T> : kotlin.reflect.KProperty1<Any, T?>
interface ReadonlyEdge<T>
class MixedInterfaceEdges<T> : NullableMiddle<T, Int?>, ReadonlyEdge<List<T>>

interface VisibleRoot
interface AppliedParent<A, B> : VisibleRoot
interface NullableChild<T> : AppliedParent<Int?, T>

class CollectionOuter<A> {
    inner class BoundInner<B : CollectionEdge<List<String>>>(val value: B)
    open inner class ApplicationInner<B>(val value: B)
}

class InnerApplicationBound<T : CollectionOuter<List<String>>.ApplicationInner<Int>>(val value: T)
