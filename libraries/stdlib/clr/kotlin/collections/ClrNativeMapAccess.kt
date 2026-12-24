@file:Suppress("UNCHECKED_CAST")

package kotlin.collections

import System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute
import System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes
import DotKt.Runtime.CompilerServices.StarProjectionType
import DotKt.Runtime.CompilerServices.StarProjectionMethod
import DotKt.Runtime.CompilerServices.StarProjectionInvocationException
import DotKt.Runtime.CompilerServices.starProjectionRuntimeType
import DotKt.Runtime.CompilerServices.starProjectionTypeAcceptsNull
import DotKt.Runtime.CompilerServices.equalityEntryAccess
import DotKt.Runtime.CompilerServices.ProjectedEnumeratorCurrent
import DotKt.Runtime.CompilerServices.projectedEnumeratorCurrent
import DotKt.Runtime.CompilerServices.erasedProjectedMethod
import DotKt.Runtime.CompilerServices.kotlinFunctionSlot
import DotKt.Runtime.CompilerServices.kotlinFunctionObject
import DotKt.Runtime.CompilerServices.projectedFamilyEnumeratorMethod
import DotKt.Runtime.CompilerServices.projectedParentCollectionCount
import kotlin.clr.byref
import kotlin.clr.ClrRef

@kotlin.clr.ClrTypeAlias("System.IDisposable")
private interface ClrMapDisposable {
    @kotlin.clr.ClrIntrinsic("Dispose") fun dispose()
}

private class ClrNativeMapViewPreference(val key: StarProjectionType?, val keyVariance: Int,
    val value: StarProjectionType?, val valueVariance: Int) {
    fun exact(arguments: Array<StarProjectionType>): Boolean = key == arguments[0] && value == arguments[1]
    private fun compatible(bound: StarProjectionType?, variance: Int, actual: StarProjectionType): Boolean =
        bound == null || when (variance) {
            1 -> bound.isAssignableFrom(actual)
            -1 -> actual.isAssignableFrom(bound)
            else -> bound == actual
        }
    fun compatible(arguments: Array<StarProjectionType>): Boolean =
        compatible(key, keyVariance, arguments[0]) && compatible(value, valueVariance, arguments[1])
}

// CLR representation vocabulary supplied by bir2cir. A null argument is a star/unknown
// position; it is not System.Object. Variance is invariant=0, out=1, in=-1.
@PublishedApi
internal fun clrMapViewPreference(key: Any?, keyVariance: Int, value: Any?, valueVariance: Int): Any =
    ClrNativeMapViewPreference(key as StarProjectionType?, keyVariance, value as StarProjectionType?, valueVariance)

// A view is a preference, not an invariant cast. Preserve partial source constraints and
// choose an exact or uniquely compatible implemented face; a sole actual face remains usable
// through Kotlin's erased views. Argument values and reflection order never choose a face.
@DynamicDependencyAttribute(DynamicallyAccessedMemberTypes.PublicMethods, "System.Collections.Generic.IDictionary`2", "System.Runtime")
private fun nativeMapView(source: Any, preferred: ClrNativeMapViewPreference?, failOnAmbiguity: Boolean = true): StarProjectionType? {
    var match: StarProjectionType? = null
    var ambiguous = false
    var compatible: StarProjectionType? = null
    var compatibleAmbiguous = false
    for (face in source.starProjectionRuntimeType().getInterfaces()) {
        if (!face.isGenericType || face.getGenericTypeDefinition() != System.Collections.Generic.IDictionary::class as StarProjectionType) continue
        val arguments = face.getGenericArguments()
        if (preferred != null && preferred.exact(arguments)) return face
        if (match != null && match != face) ambiguous = true
        match = face
        if (preferred == null || preferred.compatible(arguments)) {
            if (compatible != null && compatible != face) compatibleAmbiguous = true
            compatible = face
        }
    }
    if (compatibleAmbiguous) {
        if (failOnAmbiguity) throw IllegalStateException("Ambiguous projected dictionary view")
        return null
    }
    if (compatible != null) return compatible
    if (ambiguous) {
        if (failOnAmbiguity) throw IllegalStateException("Ambiguous projected dictionary view")
        return null
    }
    return match ?: if (source is ClrRawDictionary) ClrRawDictionary::class as StarProjectionType else null
}

internal fun nativeMapDescriptionView(source: Any, preferred: Any?): StarProjectionType? =
    nativeMapView(source, preferred as ClrNativeMapViewPreference?, failOnAmbiguity = false)

private fun invokeMap(method: StarProjectionMethod, source: Any, arguments: Array<Any?>): Any? =
    try { method.invoke(source, arguments) }
    catch (failure: StarProjectionInvocationException) { throw (failure.innerException ?: failure) }

// Exact closed CLR calls use the actual interface, not the Kotlin Map alias (which is erased).
@kotlin.clr.ClrTypeAlias("System.Collections.Generic.IDictionary")
private interface DictionarySlots<K, V> {
    fun ContainsKey(key: K): Boolean
    fun TryGetValue(key: K, value: ClrRef<V>): Boolean
    @kotlin.clr.ClrIntrinsic("set_Item") fun set(key: K, value: V)
    fun Remove(key: K): Boolean
}

@kotlin.clr.ClrTypeAlias("System.Collections.Generic.ICollection")
private interface DictionaryCollection<E> {
    @kotlin.clr.ClrProperty(kotlin.clr.READ, "Count") fun count(): Int
    fun Clear()
}

/** One operation and all its retained views use the same native dictionary contract. */
internal class ClrNativeMapAccess<K, V>(private val source: Any, preferred: Any?, exact: Boolean = true) {
    private val preference = preferred as ClrNativeMapViewPreference?
    // K/V are the helper's physical arguments. Never treat a star as System.Object or use
    // the destination's K/V for the source of putAll.
    private val direct = if (exact && preference?.key != null && preference.value != null)
        source as? DictionarySlots<K, V> else null
    private val view = if (direct == null) nativeMapView(source, preference) else null
    private val raw = if (view != null && !view.isGenericType) source as ClrRawDictionary else null
    private val arguments = if (raw == null) view?.getGenericArguments() else null
    private val keyType = if (direct != null) preference!!.key else arguments?.get(0)
    private val valueType = if (direct != null) preference!!.value else arguments?.get(1)

    fun count(): Int = when {
        direct != null -> (source as DictionaryCollection<ClrAuthoredMapPair<K, V>>).count()
        raw != null -> (source as ClrRawCollection).count()
        else -> projectedParentCollectionCount(source, view!!, "System.Collections.Generic.ICollection`1")
    }

    private fun accepts(type: StarProjectionType, value: Any?): Boolean =
        if (value == null) starProjectionTypeAcceptsNull(type)
        else type.isAssignableFrom(value.starProjectionRuntimeType())

    fun Contains(key: Any?): Boolean {
        if (raw != null) return raw.Contains(key)
        val k = kotlinFunctionSlot(key, keyType!!)
        if (!accepts(keyType, k)) return false
        if (direct != null) return direct.ContainsKey(k as K)
        return invokeMap(erasedProjectedMethod(view!!, "ContainsKey", 1), source, arrayOf(k)) as Boolean
    }

    fun rawGet(key: Any?, missing: Any? = null): Any? {
        if (raw != null) return if (raw.Contains(key)) raw.rawGet(key) else missing
        val k = kotlinFunctionSlot(key, keyType!!)
        if (!accepts(keyType, k)) return missing
        if (direct != null) {
            // Initialize an out slot with default(V), not null unboxed to a value type.
            val slot = System.Runtime.CompilerServices.StrongBox<V>()
            return if (direct.TryGetValue(k as K, byref(slot.Value))) slot.Value else missing
        }
        val args = arrayOf<Any?>(k, null)
        return if (invokeMap(erasedProjectedMethod(view!!, "TryGetValue", 2), source, args) as Boolean)
            kotlinFunctionObject(args[1]) else missing
    }

    fun rawSet(key: Any?, value: Any?) {
        if (raw != null) { raw.rawSet(key, value); return }
        val k = kotlinFunctionSlot(key, keyType!!)
        val v = kotlinFunctionSlot(value, valueType!!)
        if (!accepts(keyType, k) || !accepts(valueType, v))
            throw ClassCastException("Value does not fit the native dictionary contract")
        if (direct != null) direct.set(k as K, v as V)
        else invokeMap(erasedProjectedMethod(view!!, "set_Item", 2), source, arrayOf(k, v))
    }

    fun rawRemove(key: Any?) {
        if (raw != null) { raw.rawRemove(key); return }
        val k = kotlinFunctionSlot(key, keyType!!)
        if (!accepts(keyType, k)) return
        if (direct != null) direct.Remove(k as K)
        else invokeMap(erasedProjectedMethod(view!!, "Remove", 1), source, arrayOf(k))
    }

    @DynamicDependencyAttribute(DynamicallyAccessedMemberTypes.PublicMethods, "System.Collections.Generic.ICollection`1", "System.Runtime")
    fun rawClear() {
        if (raw != null) { raw.rawClear(); return }
        if (direct != null) { (source as DictionaryCollection<ClrAuthoredMapPair<K, V>>).Clear(); return }
        for (parent in view!!.getInterfaces()) {
            if (parent.isGenericType && parent.getGenericTypeDefinition() == System.Collections.Generic.ICollection::class as StarProjectionType) {
                invokeMap(erasedProjectedMethod(parent, "Clear", 0), source, emptyArray())
                return
            }
        }
        throw IllegalStateException("Dictionary has no collection parent")
    }

    fun GetEnumerator(): ClrNativeMapCursor {
        if (raw != null) return RawMapCursor(raw.GetEnumerator())
        if (direct != null)
            return ExactMapCursor((source as ClrEnumerable<ClrAuthoredMapPair<K, V>>).GetEnumerator())
        val selected = projectedFamilyEnumeratorMethod(view!!)
        val enumerator = invokeMap(selected, source, emptyArray())!!
        return ProjectedMapCursor(enumerator as ClrRawEnumerator, projectedEnumeratorCurrent(enumerator, selected))
    }
}

internal abstract class ClrNativeMapCursor(private val enumerator: Any) {
    fun MoveNext(): Boolean = (enumerator as ClrRawEnumerator).MoveNext()
    abstract fun key(): Any?
    abstract fun value(): Any?
    fun close() { if (enumerator is ClrMapDisposable) enumerator.dispose() }
}

internal class RawMapCursor(private val cursor: ClrRawDictionaryEnumerator) : ClrNativeMapCursor(cursor) {
    override fun key(): Any? = cursor.key()
    override fun value(): Any? = cursor.value()
}

private class ExactMapCursor<K, V>(private val cursor: ClrEnumerator<ClrAuthoredMapPair<K, V>>) : ClrNativeMapCursor(cursor) {
    override fun key(): Any? = cursor.current().key()
    override fun value(): Any? = cursor.current().value()
}

private class ProjectedMapCursor(cursor: ClrRawEnumerator, private val current: ProjectedEnumeratorCurrent) : ClrNativeMapCursor(cursor) {
    override fun key(): Any? {
        val entry = current.current()!!
        return kotlinFunctionObject(invokeMap(equalityEntryAccess(entry.starProjectionRuntimeType()).key, entry, emptyArray()))
    }
    override fun value(): Any? {
        val entry = current.current()!!
        return kotlinFunctionObject(invokeMap(equalityEntryAccess(entry.starProjectionRuntimeType()).value, entry, emptyArray()))
    }
}
