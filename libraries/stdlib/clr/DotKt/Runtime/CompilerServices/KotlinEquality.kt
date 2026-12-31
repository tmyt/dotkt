@file:Suppress("UNCHECKED_CAST")

package DotKt.Runtime.CompilerServices

import System.Diagnostics.CodeAnalysis.DynamicDependencyMemberTypesTypeNameAssemblyName as DynamicDependencyByName
import kotlin.collections.ClrRawEnumerator

@kotlin.clr.ClrTypeAlias("System.IDisposable")
private interface EqualityDisposable {
    @kotlin.clr.ClrIntrinsic("Dispose")
    fun dispose()
}

private fun disposeEnumerator(enumerator: ClrRawEnumerator) {
    if (enumerator is EqualityDisposable) enumerator.dispose()
}

// Only trusted class-alias declarations supply a structural default. Merely
// implementing a List/Set/Map interface does not override Any.equals.
@kotlin.clr.ClrIntrinsic("dotkt.equalityStorage.List")
private fun listEqualityStorageTypes(): Array<StarProjectionType> = error("compiler intrinsic")
@kotlin.clr.ClrIntrinsic("dotkt.equalityStorage.Set")
private fun setEqualityStorageTypes(): Array<StarProjectionType> = error("compiler intrinsic")
@kotlin.clr.ClrIntrinsic("dotkt.equalityStorage.Map")
private fun mapEqualityStorageTypes(): Array<StarProjectionType> = error("compiler intrinsic")

private val listEqualityStorage = listEqualityStorageTypes()
private val setEqualityStorage = setEqualityStorageTypes()
private val mapEqualityStorage = mapEqualityStorageTypes()

@kotlin.clr.ClrTypeAlias("System.Object")
private interface NativeEqualityObject {
    @kotlin.clr.ClrVirtualArrayPublication
    @kotlin.clr.ClrIntrinsic("Equals")
    fun nativeEquals(other: Any?): Boolean

    @kotlin.clr.ClrIntrinsic("GetHashCode")
    fun nativeHashCode(): Int
}

private fun Any.nativeObjectEquals(other: Any?): Boolean = (this as NativeEqualityObject).nativeEquals(other)

@kotlin.clr.ClrIntrinsic("System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode")
internal fun equalityIdentityHash(value: Any): Int = error("CLR binding")

@PublishedApi
internal fun kotlinHashCode(value: Any?): Int {
    if (value === null) return 0
    if (value is String || value.starProjectionRuntimeType().isValueType)
        return (value as NativeEqualityObject).nativeHashCode()
    callableEqualityKey(value)?.let { return (it as NativeEqualityObject).nativeHashCode() }
    val plan = equalityTypePlan(value, value.starProjectionRuntimeType())
    return if (plan.nativeHash) (value as NativeEqualityObject).nativeHashCode()
        else structuralHash(value, plan.family, plan.storage)
}

@PublishedApi
internal fun kotlinInstanceHashCode(value: Any?): Int = kotlinHashCode(value!!)

@PublishedApi
internal fun structuralHash(value: Any, family: Int, storage: StarProjectionType? = null): Int {
    val view = equalityView(value, family, storage) ?: return equalityIdentityHash(value)
    val enumerate = projectedFamilyEnumeratorMethod(view)
    val elements = openEqualityEnumerator(value, enumerate)
    var hash = if (family == 0) 1 else 0
    try {
        val current = projectedEnumeratorCurrent(elements, enumerate)
        while (elements.MoveNext()) {
            val element = current.current()
            if (family == 2) {
                val entry = element!!
                val access = equalityEntryAccess(entry.starProjectionRuntimeType())
                hash += kotlinHashCode(invokeEquality(access.key, entry, equalityNoArguments)) xor
                    kotlinHashCode(invokeEquality(access.value, entry, equalityNoArguments))
            } else {
                val elementHash = kotlinHashCode(element)
                hash = if (family == 0) 31 * hash + elementHash else hash + elementHash
            }
        }
        return hash
    } finally { disposeEnumerator(elements) }
}

private val objectType = Any::class as System.Type
private val objectEqualsSlot = (Any::class as System.Type).GetMethod("Equals", 0, arrayOf(objectType))!!
private val objectHashSlot = (Any::class as System.Type).GetMethod("GetHashCode", 0, System.Type.EmptyTypes)!!
private val equalsDelegateType = (System.Func2<Any?, Boolean> { false } as System.Object).GetType()
private val hashDelegateType = (System.Func1<Int> { 0 } as System.Object).GetType()

// Object's own equality body compares reference identity without reading or
// retaining its operand. Overrides do not inherit that implementation fact.
internal fun isReferenceEqualityImplementation(method: StarProjectionMethod): Boolean =
    (method as System.Reflection.MethodInfo).Equals(objectEqualsSlot)

private fun System.Reflection.MethodInfo.isOverriddenOn(value: Any, delegateType: System.Type): Boolean {
    // Both Object MethodDefs are explicitly retained by the exact lookups.
    // The selected override can be callable but lack reflection metadata under AOT.
    val target = CreateDelegate(delegateType, value)
    val selected = try { target.Method } catch (_: UnsupportedOperationException) { return true }
    return !objectType.nativeObjectEquals(selected.DeclaringType)
}

/** Null-safe Kotlin structural equality. Arguments are evaluated once by the caller. */
@PublishedApi
internal fun kotlinEquals(left: Any?, right: Any?): Boolean =
    if (left === null) right === null else kotlinInstanceEquals(left, right)

/** An instance call differs from == only in its null-receiver behavior. */
@PublishedApi
internal fun kotlinInstanceEquals(left: Any?, right: Any?): Boolean {
    val receiver = left!!
    // Virtual dispatch precedes even the self/null shortcuts: authored equals
    // implementations may observe those calls or deliberately return false.
    if (receiver is String) return right is String && receiver.nativeObjectEquals(right)
    if (receiver is Double) return right is Double && kotlin.clrDoubleEquals(receiver, right)
    if (receiver is Float) return right is Float && kotlin.clrFloatEquals(receiver, right)
    val type = receiver.starProjectionRuntimeType()
    if (type.isValueType) {
        // CLR primitives and enums only compare with the same boxed type.
        // An arbitrary native struct override can still observe any operand.
        if ((type.isPrimitive || type.isEnum) &&
            (right === null || right.starProjectionRuntimeType() !== type)) return false
        return receiver.nativeObjectEquals(right)
    }
    // Kotlin may hold a published reference as either a nominal view or a
    // physical delegate. Compare its selected callable, not its execution carrier.
    callableEqualityKey(receiver)?.let { return it.nativeObjectEquals(callableEqualityKey(right)) }
    // A delegate with no published key must not compare equal by native target
    // and method to a delegate whose Kotlin equality and hash use its key.
    if (receiver is FunctionDelegate && (right !is FunctionDelegate || callableEqualityKey(right) !== null)) return false
    val plan = equalityTypePlan(receiver, type)
    return if (plan.nativeEquals) receiver.nativeObjectEquals(right)
        else structuralEquals(receiver, right, plan.family, plan.storage)
}

internal fun classifyEqualityType(value: Any, type: StarProjectionType): EqualityTypePlan {
    var storage: StarProjectionType? = type
    while (storage != null) {
        val definition = if (storage.isGenericType) storage.getGenericTypeDefinition() else storage
        val family = when {
            listEqualityStorage.any { definition.nativeObjectEquals(it) } -> 0
            setEqualityStorage.any { definition.nativeObjectEquals(it) } -> 1
            mapEqualityStorage.any { definition.nativeObjectEquals(it) } -> 2
            else -> -1
        }
        if (family >= 0) return EqualityTypePlan(family, storage,
            objectEqualsSlot.isOverriddenOn(value, equalsDelegateType),
            objectHashSlot.isOverriddenOn(value, hashDelegateType))
        storage = storage.baseType
    }
    return EqualityTypePlan(-1, null, true, true)
}

private fun equalityView(value: Any, family: Int, storage: StarProjectionType?, includeRawList: Boolean = false): StarProjectionType? {
    if (storage == null) {
        var base: StarProjectionType? = value.starProjectionRuntimeType()
        val definitions = when (family) { 0 -> listEqualityStorage; 1 -> setEqualityStorage; else -> mapEqualityStorage }
        while (base != null) {
            val definition = if (base.isGenericType) base.getGenericTypeDefinition() else base
            for (candidate in definitions)
                if (definition.nativeObjectEquals(candidate)) return equalityView(value, family, base)
            base = base.baseType
        }
    }
    if (family == 1 && storage == null) return projectedSetFamily(value, null, failOnAmbiguity = false)
    val preferred = when (family) {
        0 -> (System.Collections.Generic.IReadOnlyList::class as StarProjectionType)
        1 -> (System.Collections.Generic.IReadOnlySet::class as StarProjectionType)
        else -> (System.Collections.Generic.IReadOnlyDictionary::class as StarProjectionType)
    }
    val fallback = when (family) {
        0 -> (System.Collections.Generic.IList::class as StarProjectionType)
        1 -> (System.Collections.Generic.ISet::class as StarProjectionType)
        else -> (System.Collections.Generic.IDictionary::class as StarProjectionType)
    }
    if (storage == null) return findErasedProjectedView(value, preferred, fallback,
        failOnAmbiguity = false, includeRawList = includeRawList)
    // The bound base fixes the family and exact interface identity. Native
    // reimplementation of THAT interface remains virtual; unrelated faces do
    // not change the default. Do not reconstruct private native storage.
    var preferredView: StarProjectionType? = null
    var fallbackView: StarProjectionType? = null
    for (view in storage.getInterfaces()) {
        if (!view.isGenericType) continue
        val definition = view.getGenericTypeDefinition()
        if (definition == preferred) preferredView = view
        if (definition == fallback) fallbackView = view
    }
    return preferredView ?: fallbackView
}

private fun openEqualityEnumerator(value: Any, enumerate: StarProjectionMethod): ClrRawEnumerator =
    (invokeEquality(enumerate, value, equalityNoArguments)
        ?: throw IllegalStateException("Collection GetEnumerator returned null")) as ClrRawEnumerator

private val equalityNoArguments = emptyArray<Any?>()

private fun invokeEquality(method: StarProjectionMethod, receiver: Any, arguments: Array<Any?>): Any? =
    invokeObservedInterface(method, receiver, arguments)

// The selected closed face supplies these methods. Retain only the declaring
// interfaces' public methods, not every implementation's reflection metadata.
@DynamicDependencyByName(
    System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods, "System.Collections.Generic.IDictionary`2", "System.Runtime")
private fun mapLookupMethod(view: StarProjectionType, name: String): StarProjectionMethod =
    erasedProjectedMethod(view, name, 1)

@DynamicDependencyByName(
    System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods, "System.Collections.Generic.IReadOnlyDictionary`2", "System.Runtime")
private fun mapStructuralEquals(left: Any, leftView: StarProjectionType, right: Any, rightView: StarProjectionType): Boolean {
    // Common AbstractMap compares the peer's entries through this map's lookup,
    // preserving authored/native lookup semantics without a Cartesian scan.
    val contains = mapLookupMethod(leftView, "ContainsKey")
    val get = mapLookupMethod(leftView, "get_Item")
    val keyType = contains.getParameters()[0].parameterType
    val enumerateEntries = projectedFamilyEnumeratorMethod(rightView)
    val entries = openEqualityEnumerator(right, enumerateEntries)
    try {
        val currentEntry = projectedEnumeratorCurrent(entries, enumerateEntries)
        while (entries.MoveNext()) {
            val entry = currentEntry.current()!!
            val access = equalityEntryAccess(entry.starProjectionRuntimeType())
            val key = invokeEquality(access.key, entry, equalityNoArguments)
            if (!nativeSlotAccepts(keyType, key)) return false
            if (key === null) {
                // A nullable CLR key slot does not promise native null-key lookup.
                // Inspect the selected public entry contract for this one value;
                // authored Kotlin maps keep their own lookup/override semantics.
                if (left !is KotlinMapDefaultSlots) {
                    val enumerateOwn = projectedFamilyEnumeratorMethod(leftView)
                    val own = openEqualityEnumerator(left, enumerateOwn)
                    var found = false
                    try {
                        val currentOwn = projectedEnumeratorCurrent(own, enumerateOwn)
                        while (own.MoveNext()) {
                            val candidate = currentOwn.current()!!
                            val candidateAccess = equalityEntryAccess(candidate.starProjectionRuntimeType())
                            if (invokeEquality(candidateAccess.key, candidate, equalityNoArguments) === null) {
                                if (!kotlinEquals(invokeEquality(candidateAccess.value, candidate, equalityNoArguments),
                                        invokeEquality(access.value, entry, equalityNoArguments))) return false
                                found = true
                                break
                            }
                        }
                    } finally { disposeEnumerator(own) }
                    if (!found) return false
                    continue
                }
            }
            val arguments = arrayOf(key)
            if (!(invokeEquality(contains, left, arguments) as Boolean)) return false
            if (!kotlinEquals(invokeEquality(get, left, arguments),
                    invokeEquality(access.value, entry, equalityNoArguments))) return false
        }
        return true
    } finally { disposeEnumerator(entries) }
}

// Real emitted stdlib implementations call this from their virtual equals slot.
// Arbitrary Kotlin implementers keep their own inherited/authored Any contract.
@PublishedApi
internal fun structuralEquals(left: Any, right: Any?, family: Int, storage: StarProjectionType? = null): Boolean {
    if (left === right) return true
    if (right === null || right.starProjectionRuntimeType().isArray) return false
    val leftView = equalityView(left, family, storage) ?: return false
    val rightView = equalityView(right, family, null)
    if (rightView == null) {
        if (family == 0 && right is KotlinListReadSlots) return nativeListEqualsSourceList(left, leftView, right)
        return false
    }
    if (projectedParentCollectionCount(left, leftView) != projectedParentCollectionCount(right, rightView)) return false
    if (family == 2) return mapStructuralEquals(left, leftView, right, rightView)
    val enumerateFirst = projectedFamilyEnumeratorMethod(leftView)
    val first = openEqualityEnumerator(left, enumerateFirst)
    try {
        if (family == 0) {
            val enumerateSecond = projectedFamilyEnumeratorMethod(rightView)
            val leftCurrent = projectedEnumeratorCurrent(first, enumerateFirst)
            val second = openEqualityEnumerator(right, enumerateSecond)
            try {
                val rightCurrent = projectedEnumeratorCurrent(second, enumerateSecond)
                while (first.MoveNext()) {
                    if (!second.MoveNext() || !kotlinEquals(leftCurrent.current(), rightCurrent.current())) return false
                }
                return !second.MoveNext()
            } finally { disposeEnumerator(second) }
        }
        val leftCurrent = projectedEnumeratorCurrent(first, enumerateFirst)
        val enumerateSecond = projectedFamilyEnumeratorMethod(rightView)
        while (first.MoveNext()) {
            val element = leftCurrent.current()
            val second = openEqualityEnumerator(right, enumerateSecond)
            var found = false
            try {
                val rightCurrent = projectedEnumeratorCurrent(second, enumerateSecond)
                while (second.MoveNext()) {
                    val candidate = rightCurrent.current()
                    if (kotlinEquals(element, candidate)) { found = true; break }
                }
            } finally { disposeEnumerator(second) }
            if (!found) return false
        }
        return true
    } finally {
        disposeEnumerator(first)
    }
}

private fun nativeListEqualsSourceList(left: Any, leftView: StarProjectionType,
    right: KotlinListReadSlots): Boolean {
    if (projectedParentCollectionCount(left, leftView) != right.dotktSourceSize()) return false
    val selected = projectedFamilyEnumeratorMethod(leftView)
    val own = (invokeEquality(selected, left, equalityNoArguments)
        ?: throw IllegalStateException("Collection GetEnumerator returned null")) as ClrRawEnumerator
    try {
        val current = projectedEnumeratorCurrent(own, selected)
        val peer = right.dotktSourceIterator() as Iterator<*>
        while (own.MoveNext()) if (!kotlinEquals(current.current(), peer.next())) return false
        return true
    } finally { disposeEnumerator(own) }
}

internal fun <E> skeletalOrderedEquals(left: AbstractCollection<E>, right: List<*>): Boolean {
    val count = left.size
    if (right is KotlinListClassifier) {
        val skeletal = right as? AbstractCollection<*>
        val source: KotlinListReadSlots? =
            if (skeletal == null && right is KotlinListReadSlots && equalityView(right, 0, null) == null) right else null
        val size = when {
            skeletal != null -> skeletal.size
            source != null -> source.dotktSourceSize()
            else -> right.size
        }
        if (count != size) return false
        val peer = when {
            skeletal != null -> skeletal.iterator()
            source != null -> source.dotktSourceIterator() as Iterator<*>
            else -> right.iterator()
        }
        val own = left.iterator()
        while (own.hasNext()) if (!kotlinEquals(own.next(), peer.next())) return false
        return true
    }
    val view = equalityView(right, 0, null, includeRawList = true) ?: return false
    if (count != (if (view.isGenericType) projectedParentCollectionCount(right, view)
        else (right as kotlin.collections.ClrRawCollection).count())) return false
    val get = if (view.isGenericType) projectedFamilyEnumeratorMethod(view) else null
    val peer = if (get == null) (right as kotlin.collections.ClrRawEnumerable).GetEnumerator()
        else openEqualityEnumerator(right, get)
    try {
        val current = if (get == null) null else projectedEnumeratorCurrent(peer, get)
        val own = left.iterator()
        while (own.hasNext()) {
            val value = own.next()
            if (!peer.MoveNext()) throw NoSuchElementException()
            val other = if (current == null) peer.current() else current.current()
            if (!kotlinEquals(value, other)) return false
        }
        return true
    } finally { disposeEnumerator(peer) }
}
