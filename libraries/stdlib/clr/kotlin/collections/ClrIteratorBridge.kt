@file:Suppress("ACTUAL_WITHOUT_EXPECT", "NO_ACTUAL_FOR_EXPECT", "NOTHING_TO_INLINE")

// The iterator bridge between Kotlin's collection protocol (Iterator.hasNext()/next()) and the BCL's
// (IEnumerator.MoveNext()/Current). Design: docs/design-clr-collection-binding.md. NEVER bind Kotlin Iterator -> CLR
// IEnumerator directly (the semantics differ); bind Iterable -> IEnumerable and bridge here. Proven working (a @Clr List
// iterated via this adapter yields its elements). The REVERSE direction — a Kotlin Iterable implementor owing the CLR a
// GetEnumerator — cannot be written in Kotlin at all (IEnumerator<T> and the non-generic IEnumerator declare two
// `Current` slots differing only in return type), so bir2cir authors it as CIR: the compiler-owned
// `dotkt$EnumeratorOverKotlinIterator<T>` adapter plus both GetEnumerator halves on each implementer.

package kotlin.collections

import DotKt.Runtime.CompilerServices.KotlinErasedEnumerator
import DotKt.Runtime.CompilerServices.StarProjectionType
import DotKt.Runtime.CompilerServices.kotlinEnumBox
import DotKt.Runtime.CompilerServices.starProjectionRuntimeType

/** The BCL `IEnumerator<T>` surface, for the adapter below. (@ClrTypeAlias -> not emitted; resolves to the real BCL type.) */
@kotlin.clr.ClrTypeAlias("System.Collections.Generic.IEnumerator")
public interface ClrEnumerator<out T> {
    fun MoveNext(): Boolean
    @kotlin.clr.ClrProperty(kotlin.clr.READ, "Current") fun current(): T
}

/** The BCL `IEnumerable<T>` surface — its `GetEnumerator()` returns the INTERFACE `IEnumerator<T>` (a `List<T>` value's
 *  own `GetEnumerator` returns the struct `List<T>.Enumerator` instead, so always go through this interface). */
@kotlin.clr.ClrTypeAlias("System.Collections.Generic.IEnumerable")
public interface ClrEnumerable<out T> {
    fun GetEnumerator(): ClrEnumerator<T>
}

/** All CLR cursors share movement. Only the selected protocol determines
 *  which Current slot owns the value. Buffer advancement, never Current. */
internal abstract class BufferedClrIterator<out T>(protected val e: ClrRawEnumerator) : Iterator<T>, DotKt.Runtime.CompilerServices.KotlinIteratorValueSlot {
    private var state: Int = 0   // 0 = unknown, 1 = has current buffered, 2 = done
    final override fun hasNext(): Boolean {
        if (state == 1) return true
        if (state == 2) return false
        val advanced = try { e.MoveNext() } catch (failure: IllegalStateException) {
            // Only the BCL List cursor promises this failure means invalidation.
            // Never relabel an arbitrary CLR user's MoveNext failure.
            val type = (e as Any).starProjectionRuntimeType()
            if (kotlinView && type.isGenericType &&
                type.getGenericTypeDefinition() == System.Collections.Generic.List.Enumerator::class as StarProjectionType)
                throw ConcurrentModificationException(failure.message, failure)
            throw failure
        }
        return if (advanced) { state = 1; true } else { state = 2; false }
    }
    protected open val kotlinView: Boolean get() = false
    @Suppress("UNCHECKED_CAST")
    final override fun next(): T = dotktNextValue() as T

    final override fun dotktNextValue(): Any? {
        if (!hasNext()) throw NoSuchElementException()
        state = 0
        return current()
    }
    protected abstract fun current(): Any?
}

// A covariant alias can be widened over a value-type element, so there
// is no proof here that the cursor implements the requested CLR closure.
internal class KotlinIteratorOverEnumerator<out T>(e: ClrEnumerator<T>) :
    BufferedClrIterator<T>(e as ClrRawEnumerator) {
    @Suppress("UNCHECKED_CAST")
    override fun current(): Any? = (e as ClrEnumerator<T>).current()
}

/** Wrap a BCL enumerable as a Kotlin `Iterator<T>`. `Iterable<T>.iterator()` (CLR-bound to IEnumerable) delegates here;
 *  because the default body is Kotlin, rule 3 hoists it to a static helper automatically. */
public fun <T> iteratorOverEnumerable(self: ClrEnumerable<T>): Iterator<T> =
    iteratorOverEnumerator(self.GetEnumerator())

/** Adapt the enumerator returned by a CLR enumeration pattern without switching interface slots. */
public fun <T> iteratorOverEnumerator(enumerator: ClrEnumerator<T>): Iterator<T> =
    KotlinIteratorOverEnumerator(enumerator)

/** Unknown constructions retain the selected generic Current when present.
 *  A purely raw CLR enumerable has only IEnumerator.Current. */
internal class KotlinIteratorOverRawEnumerator(
    e: ClrRawEnumerator,
    private val selected: DotKt.Runtime.CompilerServices.ProjectedEnumeratorCurrent? = null
) : BufferedClrIterator<Any?>(e) {
    override val kotlinView: Boolean get() = selected != null
    override fun current(): Any? = if (selected == null) e.current() else selected.current()
}

// Invariant aliases are used only after proving the actual constructed
// interface. The ordinary covariant aliases must still allow widening.
@kotlin.clr.ClrTypeAlias("System.Collections.Generic.IEnumerable")
private interface ExactEnumerable<T> {
    fun GetEnumerator(): ExactEnumerator<T>?
}

@kotlin.clr.ClrTypeAlias("System.Collections.Generic.IEnumerator")
private interface ExactEnumerator<T> {
    @kotlin.clr.ClrProperty(kotlin.clr.READ, "Current") fun current(): T
}

// This is a CLR slot transfer, not a Kotlin T -> Any? conversion. The
// consumer of the iterator owns the Kotlin function view, if one is needed.
@kotlin.clr.ClrIntrinsic("dotkt.boxPhysical")
private fun <P> boxPhysical(value: P): Any? = error("compiler intrinsic")

private class ExactViewIterator<P, T>(cursor: ExactEnumerator<P>, private val element: StarProjectionType,
    private val logicalValues: Boolean) :
    BufferedClrIterator<T>(cursor as ClrRawEnumerator) {
    override val kotlinView: Boolean get() = logicalValues
    @Suppress("UNCHECKED_CAST")
    override fun current(): Any? {
        val cursor = e
        if (logicalValues && cursor is KotlinErasedEnumerator) return cursor.dotktCurrentValue()
        return kotlinEnumBox(boxPhysical((cursor as ExactEnumerator<P>).current()), element)
    }
}

@PublishedApi
@Suppress("UNCHECKED_CAST")
internal fun <P, T> iteratorOverExactView(source: Any, element: Any, family: Int): Iterator<T> {
    val cursor = (source as ExactEnumerable<P>).GetEnumerator()
        ?: DotKt.Runtime.CompilerServices.missingProjectedEnumerator(family)
    return ExactViewIterator<P, T>(cursor, element as StarProjectionType, logicalValues = true)
}

@PublishedApi
@Suppress("UNCHECKED_CAST")
internal fun <T> iteratorOverSelectedEnumerator(cursor: Any, element: Any): Iterator<T> {
    return ExactViewIterator<T, T>(cursor as ExactEnumerator<T>, element as StarProjectionType, logicalValues = false)
}

/** Wrap a RAW (non-generic) BCL enumerable as a Kotlin `Iterator<Any?>` — the star-projected/erased-collection
 *  `.iterator()` target (#74b(ii)). Every substituted collection implements the non-generic `System.Collections
 *  .IEnumerable` facade regardless of its erased element type; `self` is typed `Any` (not the `internal
 *  ClrRawEnumerable` alias directly — a PUBLIC function may not expose an internal parameter type, the same
 *  reason erased collection operations take an ordinary object and select their native facade internally). */
public fun iteratorOverRawEnumerable(self: Any): Iterator<Any?> =
    KotlinIteratorOverRawEnumerator((self as ClrRawEnumerable).GetEnumerator())

/** Adapt a previously selected enumerator without dispatching GetEnumerator a second time. */
public fun iteratorOverRawEnumerator(enumerator: Any): Iterator<Any?> =
    KotlinIteratorOverRawEnumerator(enumerator as ClrRawEnumerator)
