// #400 cross-module half: a Kotlin implementer of MutableCollection defined in a SEPARATE assembly.
//
// Its Kotlin-only members (removeAll/retainAll/addAll) have no slot on the BCL `ICollection<E>` face, so bir2cir
// gives this class the compiler-owned `DotKt.Runtime.CompilerServices.KotlinMutableCollectionSlots` interface plus an
// exact MethodImpl per member. That physical fact must survive into this assembly's metadata and be honoured by a
// CONSUMER compiled against the projected reference KLIB: the consumer emits only a call to the stdlib dispatcher,
// which tests for the interface at run time and reaches the override declared here.
package roundtrip.collslots

open class ReplacingResultList<T>(private val storage: MutableList<T>) : MutableList<T> by storage {
    var addCalls = 0
    override fun add(element: T): Boolean {
        addCalls++
        storage[0] = element
        return true
    }
}

fun <T> makeReplacingResultList(element: T): MutableList<T> = ReplacingResultList(mutableListOf(element))

open class ExternalAddProvider<T>(protected val addStorage: MutableList<T>) {
    var providerAddCalls = 0
    open fun add(element: T): Boolean {
        providerAddCalls++
        addStorage[0] = element
        return true
    }
}

interface ExternalDefaultAdd : MutableCollection<Int> {
    val defaultAddStorage: MutableList<Int>
    override fun add(element: Int): Boolean {
        defaultAddStorage[0] = element
        return true
    }
}

/** An `Iterable`-derived Kotlin interface an implementer in ANOTHER assembly can name (#400). Its CLR enumerable
 *  face is reachable only through this assembly's projected metadata, so the consumer's implementer is owed a
 *  `GetEnumerator` that nothing in its own module states. */
interface Feed<T> : Iterable<T>

open class NativeFeed<T>(private val source: ClrEnumerable<T>) : ClrEnumerable<T> {
    override fun GetEnumerator(): ClrEnumerator<T> = source.GetEnumerator()
}

private interface Words : Iterable<String>
abstract class MixedFeed : ClrEnumerable<Int>, Words
private interface PrivateNative<T> : ClrEnumerable<T>
abstract class ThroughPrivate<T> : PrivateNative<T>
interface BclFeed<T> : System.Collections.Generic.IEnumerable<T>
interface DeclaredMap<K, V> : MutableMap<K, V>

/** Iterator providers that are not themselves enumerable. A consumer can combine either one with [Feed], making
 *  the consumer class the first type that owes the CLR enumerable face. */
open class ExternalIteratorProvider<T>(private val items: List<T>) {
    open operator fun iterator(): Iterator<T> = items.iterator()
}

open class ExternalBoundIterator<E, I : Iterator<E>>(private val cursor: I) {
    operator fun iterator(): I = cursor
}
open class ExternalBottomIterator {
    open operator fun iterator(): Nothing = throw UnsupportedOperationException("inherited iterator")
}
interface ExternalDefaultIterator {
    operator fun iterator(): Iterator<Int> = listOf(4, 5, 6).iterator()
}

/** A collection default inherited by a class compiled in another assembly. The compiler-owned projected-call slot
 *  must live on this interface; a consumer cannot recover this Kotlin body from a physical BCL face. */
interface ExternalDefaultCollection : Collection<Int> {
    override fun isEmpty(): Boolean = true
}

class TrackedBag<E> : MutableCollection<E> {
    private val backing = ArrayList<E>()
    var removeAllCalls: Int = 0
    var retainAllCalls: Int = 0
    var addAllCalls: Int = 0

    override val size: Int get() = backing.size
    override fun isEmpty(): Boolean = backing.size == 0
    override fun contains(element: E): Boolean = backing.contains(element)
    override fun containsAll(elements: Collection<E>): Boolean {
        for (e in elements) if (!backing.contains(e)) return false
        return true
    }
    override fun iterator(): MutableIterator<E> = backing.iterator()
    override fun add(element: E): Boolean { backing.add(element); return true }
    override fun remove(element: E): Boolean = backing.remove(element)
    override fun clear() { backing.clear() }

    override fun addAll(elements: Collection<E>): Boolean {
        addAllCalls++
        var changed = false
        for (e in elements) { backing.add(e); changed = true }
        return changed
    }
    override fun removeAll(elements: Collection<E>): Boolean {
        removeAllCalls++
        var changed = false
        for (e in elements) if (backing.remove(e)) changed = true
        return changed
    }
    override fun retainAll(elements: Collection<E>): Boolean {
        retainAllCalls++
        var changed = false
        var i = 0
        while (i < backing.size) {
            if (!elements.contains(backing[i])) { backing.removeAt(i); changed = true } else i++
        }
        return changed
    }

    fun render(): String {
        val sb = StringBuilder()
        sb.append("[")
        var first = true
        for (e in backing) { if (!first) sb.append(", "); sb.append(e.toString()); first = false }
        sb.append("]")
        return sb.toString()
    }
}

fun makeTrackedBag(): TrackedBag<Int> {
    val b = TrackedBag<Int>()
    b.add(1); b.add(2); b.add(3); b.add(4)
    return b
}
