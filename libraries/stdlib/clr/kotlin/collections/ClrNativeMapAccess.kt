@file:Suppress("UNCHECKED_CAST")

package kotlin.collections

import kotlin.clr.ClrRetainMethodMetadata
import DotKt.Runtime.CompilerServices.StarProjectionType
import DotKt.Runtime.CompilerServices.StarProjectionMethod
import DotKt.Runtime.CompilerServices.StarProjectionInvocationException
import DotKt.Runtime.CompilerServices.starProjectionRuntimeType
import DotKt.Runtime.CompilerServices.starProjectionTypeAcceptsNull
import DotKt.Runtime.CompilerServices.KotlinFunctionSource
import DotKt.Runtime.CompilerServices.erasedProjectedMethod
import DotKt.Runtime.CompilerServices.kotlinFunctionSlot
import DotKt.Runtime.CompilerServices.projectedFamilyEnumerator
import DotKt.Runtime.CompilerServices.projectedParentCollectionCount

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
private fun nativeMapView(source: Any, preferred: ClrNativeMapViewPreference?, failOnAmbiguity: Boolean = true): StarProjectionType? {
    var match: StarProjectionType? = null
    var ambiguous = false
    var compatible: StarProjectionType? = null
    var compatibleAmbiguous = false
    for (face in source.starProjectionRuntimeType().getInterfaces()) {
        if (!face.isGenericType || face.getGenericTypeDefinition().fullName != "System.Collections.Generic.IDictionary`2") continue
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
    return match
}

internal fun nativeMapDescriptionView(source: Any, preferred: Any?): StarProjectionType? =
    nativeMapView(source, preferred as ClrNativeMapViewPreference?, failOnAmbiguity = false)

private fun invokeMap(method: StarProjectionMethod, source: Any, arguments: Array<Any?>): Any? =
    try { method.invoke(source, arguments) }
    catch (failure: StarProjectionInvocationException) { throw (failure.innerException ?: failure) }

// These implementations of IDictionary forward to the key and value slots of their own <K, V>.
// A subclass can put its type arguments in any order, or implement individual raw methods independently.
private fun forwardsToMapSlots(type: System.Type): Boolean = type.IsGenericType && when (type.GetGenericTypeDefinition()) {
    System.Collections.Generic.Dictionary::class as System.Type,
    System.Collections.Generic.OrderedDictionary::class as System.Type,
    System.Collections.Generic.SortedDictionary::class as System.Type,
    System.Collections.Generic.SortedList::class as System.Type,
    System.Collections.Concurrent.ConcurrentDictionary::class as System.Type,
    System.Collections.ObjectModel.ReadOnlyDictionary::class as System.Type,
    System.Collections.Frozen.FrozenDictionary2::class as System.Type,
    System.Collections.Immutable.ImmutableDictionary2::class as System.Type,
    System.Collections.Immutable.ImmutableDictionary2.Builder::class as System.Type,
    System.Collections.Immutable.ImmutableSortedDictionary2::class as System.Type,
    System.Collections.Immutable.ImmutableSortedDictionary2.Builder::class as System.Type -> true
    else -> false
}

// Binding the interface method selects its actual implementation without calling it. A class derived from Dictionary
// can inherit any subset of its explicit methods. Retain them, so NativeAOT can tell them from an implementation of
// the class itself, which it may keep without a MethodInfo. An implementation without one gets the object unchanged;
// that includes classes derived from the other types above, whose metadata would grow every program that uses a map.
@ClrRetainMethodMetadata("System#Collections#IDictionary#Contains(System.Object)", System.Collections.Generic.Dictionary::class)
@ClrRetainMethodMetadata("System#Collections#IDictionary#get_Item(System.Object)", System.Collections.Generic.Dictionary::class)
@ClrRetainMethodMetadata("System#Collections#IDictionary#set_Item(System.Object,System.Object)", System.Collections.Generic.Dictionary::class)
@ClrRetainMethodMetadata("System#Collections#IDictionary#Remove(System.Object)", System.Collections.Generic.Dictionary::class)
private fun rawMapImplementation(method: System.Reflection.MethodInfo, delegateType: System.Type, source: Any): System.Type? =
    try { method.CreateDelegate(delegateType, source).Method.DeclaringType }
    catch (_: UnsupportedOperationException) { null }

private class RawMapOperation(private val method: System.Reflection.MethodInfo, delegate: Any) {
    private val delegateType = (delegate as System.Object).GetType()

    /** The type of the key or value slot, or null for an implementation that takes the object itself. */
    fun slot(source: Any, position: Int): StarProjectionType? {
        val type = (source as System.Object).GetType()
        val owner = if (forwardsToMapSlots(type)) type else rawMapImplementation(method, delegateType, source) ?: return null
        return if (forwardsToMapSlots(owner)) (owner as StarProjectionType).getGenericArguments()[position] else null
    }
}

// Only a function object asks for these, so other maps don't initialize them.
private object RawMapOperations {
    val contains = RawMapOperation((System.Collections.IDictionary::class as System.Type).GetMethod("Contains")!!,
        System.Func2<Any?, Boolean> { false })
    val get = RawMapOperation((System.Collections.IDictionary::class as System.Type).GetMethod("get_Item")!!,
        System.Func2<Any?, Any?> { null })
    val set = RawMapOperation((System.Collections.IDictionary::class as System.Type).GetMethod("set_Item")!!,
        System.Action2<Any?, Any?> { _, _ -> })
    val remove = RawMapOperation((System.Collections.IDictionary::class as System.Type).GetMethod("Remove")!!,
        System.Action1<Any?> { })
}

/** Selected dictionary contract, also retained by its views. The map value itself is never wrapped. */
internal class ClrNativeMapAccess(private val source: Any, preferred: Any?) {
    // Retain the existing variance-independent raw dictionary path where it exists.
    // Only generic-only implementations need an existential interface dispatch plan.
    private val raw: ClrRawDictionary? = source as? ClrRawDictionary
    private val view: StarProjectionType? = if (raw != null) null
        else nativeMapView(source, preferred as ClrNativeMapViewPreference?)

    fun count(): Int = if (view == null) (source as ClrRawCollection).count()
        else projectedParentCollectionCount(source, view, "System.Collections.Generic.ICollection`1")

    private fun accepts(type: StarProjectionType, value: Any?): Boolean =
        if (value == null) starProjectionTypeAcceptsNull(type)
        else type.isAssignableFrom(value.starProjectionRuntimeType())

    // An object that implements a function type enters a delegate slot of the selected operation as its callable view.
    private inline fun stored(value: Any?, position: Int, operation: () -> RawMapOperation): Any? {
        if (value !is KotlinFunctionSource) return value
        val slot = if (view != null) view.getGenericArguments()[position] else operation().slot(source, position)
        return if (slot == null) value else kotlinFunctionSlot(value, slot)
    }

    fun Contains(key: Any?): Boolean {
        val key = stored(key, 0) { RawMapOperations.contains }
        if (view == null) return raw!!.Contains(key)
        if (!accepts(view.getGenericArguments()[0], key)) return false
        return invokeMap(erasedProjectedMethod(view, "ContainsKey", 1), source, arrayOf(key)) as Boolean
    }

    fun rawGet(key: Any?): Any? {
        val key = stored(key, 0) { RawMapOperations.get }
        if (view == null) return raw!!.rawGet(key)
        return invokeMap(erasedProjectedMethod(view, "get_Item", 1), source, arrayOf(key))
    }

    fun rawSet(key: Any?, value: Any?) {
        val key = stored(key, 0) { RawMapOperations.set }
        val value = stored(value, 1) { RawMapOperations.set }
        if (view == null) { raw!!.rawSet(key, value); return }
        val arguments = view.getGenericArguments()
        if (!accepts(arguments[0], key) || !accepts(arguments[1], value))
            throw ClassCastException("Value does not fit the native dictionary contract")
        invokeMap(erasedProjectedMethod(view, "set_Item", 2), source, arrayOf(key, value))
    }

    fun rawRemove(key: Any?) {
        val key = stored(key, 0) { RawMapOperations.remove }
        if (view == null) { raw!!.rawRemove(key); return }
        if (accepts(view.getGenericArguments()[0], key))
            invokeMap(erasedProjectedMethod(view, "Remove", 1), source, arrayOf(key))
    }

    fun rawClear() {
        if (view == null) { raw!!.rawClear(); return }
        // Clear/Count belong to ICollection<KeyValuePair<K,V>>, not to an unrelated
        // ICollection interface which the same receiver may also implement.
        for (parent in view.getInterfaces()) {
            if (parent.isGenericType && parent.getGenericTypeDefinition().fullName == "System.Collections.Generic.ICollection`1") {
                invokeMap(erasedProjectedMethod(parent, "Clear", 0), source, emptyArray())
                return
            }
        }
        throw IllegalStateException("Dictionary has no collection parent")
    }

    fun GetEnumerator(): ClrNativeMapCursor = if (view == null) ClrNativeMapCursor(raw!!.GetEnumerator(), false)
        else ClrNativeMapCursor(projectedFamilyEnumerator(source, view), true)
}

internal class ClrNativeMapCursor(private val enumerator: Any, private val generic: Boolean) {
    fun MoveNext(): Boolean = if (generic) (enumerator as ClrRawEnumerator).MoveNext()
        else (enumerator as ClrRawDictionaryEnumerator).MoveNext()
    private fun pair(): Any = (enumerator as ClrRawEnumerator).current()!!
    fun key(): Any? {
        if (!generic) return (enumerator as ClrRawDictionaryEnumerator).key()
        val entry = pair()
        return invokeMap(erasedProjectedMethod(entry.starProjectionRuntimeType(), "get_Key", 0), entry, emptyArray())
    }
    fun value(): Any? {
        if (!generic) return (enumerator as ClrRawDictionaryEnumerator).value()
        val entry = pair()
        return invokeMap(erasedProjectedMethod(entry.starProjectionRuntimeType(), "get_Value", 0), entry, emptyArray())
    }
    fun close() { if (enumerator is ClrMapDisposable) enumerator.dispose() }
}
