/*
 * Copyright 2010-2024 JetBrains s.r.o. and Kotlin Programming Language contributors.
 * Use of this source code is governed by the Apache 2.0 license that can be found in the license/LICENSE.txt file.
 */

package DotKt.Runtime.CompilerServices

// NOMINAL identities for Kotlin collection classifiers whose operational @ClrTypeAlias faces overlap. They are
// compiler vocabulary: bir2cir attaches the most-specific identity while Kotlin's supertype graph is available.
// The BCL-backed implementations cannot carry these interfaces and are recognized from their real CLR collection
// faces by StarProjectionRuntime instead.
@PublishedApi
internal interface KotlinIterableClassifier
@PublishedApi
internal interface KotlinMutableIterableClassifier : KotlinIterableClassifier
@PublishedApi
internal interface KotlinCollectionClassifier : KotlinIterableClassifier
@PublishedApi
internal interface KotlinMutableCollectionClassifier : KotlinCollectionClassifier, KotlinMutableIterableClassifier
@PublishedApi
internal interface KotlinListClassifier : KotlinCollectionClassifier
@PublishedApi
internal interface KotlinMutableListClassifier : KotlinListClassifier, KotlinMutableCollectionClassifier
@PublishedApi
internal interface KotlinSetClassifier : KotlinCollectionClassifier
@PublishedApi
internal interface KotlinMutableSetClassifier : KotlinSetClassifier, KotlinMutableCollectionClassifier

// A declaration-owned non-null bottom element permits a new closed read-only
// native face. These do not describe runtime emptiness or mutable storage.
@PublishedApi
internal interface KotlinBottomCollectionClassifier : KotlinCollectionClassifier
@PublishedApi
internal interface KotlinBottomListClassifier : KotlinBottomCollectionClassifier, KotlinListClassifier

/** Kotlin map behavior is independent of the native dictionary's signatures and missing-key conventions. */
@PublishedApi
internal interface KotlinMapDefaultSlots {
    fun dotktMapSize(): Int
    fun dotktMapIsEmpty(): Boolean
    fun dotktMapContainsKey(key: Any?): Boolean
    fun dotktMapContainsValue(value: Any?): Boolean
    fun dotktMapGet(key: Any?): Any?
    fun dotktMapKeys(): Any
    fun dotktMapValues(): Any
    fun dotktMapEntries(): Any

    fun dotktMapGetOrDefault(key: Any?, defaultValue: Any?): Any? {
        val value = dotktMapGet(key)
        return if (value != null || dotktMapContainsKey(key)) value else defaultValue
    }
}

@PublishedApi
internal interface KotlinMutableMapSlots {
    fun dotktMapPut(key: Any?, value: Any?): Any?
    fun dotktMapRemove(key: Any?): Any?
    fun dotktMapPutAll(from: Any)
    fun dotktMapClear()
    fun dotktMapMutableKeys(): Any
    fun dotktMapMutableValues(): Any
    fun dotktMapMutableEntries(): Any

    fun dotktMapRemoveEntry(key: Any?, value: Any?): Boolean {
        val read = this as KotlinMapDefaultSlots
        if (!read.dotktMapContainsKey(key) || read.dotktMapGet(key) != value) return false
        dotktMapRemove(key)
        return true
    }

    fun dotktMapPutIfAbsent(key: Any?, value: Any?): Any? {
        val oldValue = (this as KotlinMapDefaultSlots).dotktMapGet(key)
        return if (oldValue == null) dotktMapPut(key, value) else oldValue
    }

    fun dotktMapReplace(key: Any?, value: Any?): Any? =
        if ((this as KotlinMapDefaultSlots).dotktMapContainsKey(key)) dotktMapPut(key, value) else null

    fun dotktMapReplaceEntry(key: Any?, oldValue: Any?, newValue: Any?): Boolean {
        val read = this as KotlinMapDefaultSlots
        if (!read.dotktMapContainsKey(key) || read.dotktMapGet(key) != oldValue) return false
        dotktMapPut(key, newValue)
        return true
    }

    fun dotktMapMerge(key: Any?, value: Any?, remapping: (Any?, Any?) -> Any?): Any? {
        val oldValue = (this as KotlinMapDefaultSlots).dotktMapGet(key)
        val newValue = if (oldValue == null) value else remapping(oldValue, value)
        if (newValue == null) dotktMapRemove(key) else dotktMapPut(key, newValue)
        return newValue
    }
}

// SUPPLEMENTAL KOTLIN SLOTS FOR @ClrTypeAlias'd COLLECTION INTERFACES.
//
// `kotlin.collections.MutableCollection<E>` IS `System.Collections.Generic.ICollection<E>` and
// `MutableList<E>` IS `IList<E>`. The substituted BCL interfaces carry no slot for Kotlin-only defaults such as
// `isEmpty`, `containsAll`, `listIterator`, `subList`, `removeAll`, `retainAll` and `addAll`, so a call through the
// Kotlin interface has no physical member to dispatch on. Two receiver categories must both work, and they need
// opposite treatments:
//
//   * a BCL-backed value (`mutableListOf()` -> `List<T>`, `HashSet()`) has no Kotlin body at all and needs a
//     default written over the slots that DO exist (`Remove`/`Add`/`Insert`/`GetEnumerator`);
//   * a Kotlin implementer may OVERRIDE the member, and Kotlin virtual dispatch must reach that override.
//
// These interfaces are the physical carrier of the second category. bir2cir attaches one to every emitted Kotlin
// class that implements such an alias and authors an exact MethodImpl per slot (a private `dotkt$slot$…` bridge
// forwarding to the class's own virtual member), so the override is reachable through a real CLR interface slot.
// The reconciliation itself lives in ONE place, `kotlin.collections.ClrCollectionDefaults`, which tests for these
// interfaces and otherwise runs the BCL default.
//
// WHY THE ELEMENT SURFACE IS ERASED TO `Any`. These interfaces are deliberately NON-generic. Collection arguments
// and the iterator carrier return use `Any` (`System.Object`), so the capability test is independent of the
// instantiation the dispatcher was called at. A generic `…Slots<E>` would instead be correct only as long as a
// separate argument holds:
// that a dispatcher instantiated at `<X>` can only ever receive a receiver whose Kotlin element type is `X`. That is
// true for a dispatcher's direct invariant path — it takes an `ICollection<T>`/`IList<T>` receiver, so a `<System.Object>`
// instantiation can only be handed an `ICollection<object>` — but projected receivers deliberately use erased adapters
// because no such closed interface is statically nameable. The premise is therefore a property of an individual helper
// signature, not of the slot design. bir2cir also erases collection element types to `System.Object` elsewhere, so a
// constructed capability test would have to be re-argued from scratch after any change to a dispatcher's parameter
// typing, and getting it wrong is fail-OPEN: the override is skipped with no diagnostic. The erased test
// cannot be defeated that way and costs strictly less (one non-generic `isinst`). A collection-argument bridge
// forwards the original opaque collection value unchanged. The iterator dispatcher instead adapts the returned
// exact `MutableIterator<E>` at an erased/star call site; it cannot rely on CLR covariance because value-type generic
// arguments do not participate in variance.
//
// NOTE, so the claim is not overstated: no witness of a constructed test actually missing exists, precisely because
// of the invariance argument above. This is a robustness choice, not a reproduced bug fix.
//
// These are compiler vocabulary, not a user-facing API. They are `internal`, which makes them UNNAMEABLE from a
// user module's Kotlin source. They are `@PublishedApi` because bir2cir authors `InterfaceImpl` rows referencing them
// from OTHER assemblies, which requires CLR-public TypeDefs; this is an explicit physical-public contract rather than
// an accidental consequence of interface emission. dll2klib additionally drops the compiler's reserved
// `DotKt.Runtime.CompilerServices` namespace from a projected type's Kotlin supertype list, so a consumer never sees
// one either. `kotlin.collections.ClrCollectionDefaults` is in this same module and resolves them normally.

/** An adapter can preserve its erased payload independently of its native typed Iterator result. */
@PublishedApi
internal interface KotlinIteratorValueSlot {
    fun dotktNextValue(): Any?
}

/** The current Kotlin payload, without advancing or publishing a native typed value. */
@PublishedApi
internal interface KotlinErasedEnumerator {
    fun dotktCurrentValue(): Any?
}

/** The reverse-direction value slot is independent of forward iteration. */
@PublishedApi
internal interface KotlinListIteratorValueSlot {
    fun dotktPreviousValue(): Any?
}

/** The selected closed native getter must still be the compiler's source forwarder. */
@PublishedApi
internal interface KotlinListGetSource {
    fun dotktListUsesSourceGet(nativeFace: Any): Boolean
    fun dotktListGetValue(index: Int): Any?
}

/** Source insertion transports the actual Kotlin element, not the native IList parameter. */
@PublishedApi
internal interface KotlinListInsertSource {
    fun dotktTrySourceInsert(nativeFace: Any, index: Int, element: Any?): Boolean
}

/** Declared Kotlin list reads, independent of additional unrelated native list faces. */
@PublishedApi
internal interface KotlinListReadSlots {
    fun dotktSourceIterator(): Any
    fun dotktSourceSize(): Int
}

/** The Kotlin mutable-iterator slot that `System.Collections.Generic.IEnumerable<E>` cannot represent. */
@PublishedApi
internal interface KotlinMutableIteratorSlots {
    /** Returns the implementer's exact `MutableIterator<E>` erased only at this compiler-owned carrier boundary. */
    fun dotktIterator(): Any
}

/** Kotlin read-only collection members whose semantics are absent from the substituted BCL interfaces. */
@PublishedApi
internal interface KotlinCollectionDefaultSlots {
    fun dotktIsEmpty(): Boolean
    fun dotktContains(element: Any?): Boolean
    fun dotktContainsAll(elements: Any): Boolean
}

/** Kotlin list members whose BCL surface is absent or whose projected argument cannot name its closed slot. */
@PublishedApi
internal interface KotlinListDefaultSlots {
    fun dotktIndexOf(element: Any?): Int
    fun dotktLastIndexOf(element: Any?): Int
    fun dotktListIterator(): Any
    fun dotktListIteratorAt(index: Int): Any
    fun dotktSubList(fromIndex: Int, toIndex: Int): Any
}

/** Kotlin's `add` result is independent of native void `ICollection<E>.Add`. */
@PublishedApi
internal interface KotlinMutableCollectionAddSlot {
    fun dotktAdd(element: Any?): Boolean
}

/** A Kotlin remove query can miss before the typed ICollection<E>.Remove argument cast. */
@PublishedApi
internal interface KotlinMutableCollectionRemoveSlot {
    fun dotktRemove(element: Any?): Boolean
}

/** The Kotlin-only `MutableCollection` slots that `System.Collections.Generic.ICollection<E>` does not carry. */
@PublishedApi
internal interface KotlinMutableCollectionSlots {
    /** Physical carrier of `MutableCollection.removeAll`; [elements] is the receiver's own `Collection<E>`. */
    fun dotktRemoveAll(elements: Any): Boolean

    /** Physical carrier of `MutableCollection.retainAll`; [elements] is the receiver's own `Collection<E>`. */
    fun dotktRetainAll(elements: Any): Boolean

    /** Physical carrier of `MutableCollection.addAll`; [elements] is the receiver's own `Collection<E>`. */
    fun dotktAddAll(elements: Any): Boolean
}

/**
 * The Kotlin-only `MutableList` slots that `System.Collections.Generic.IList<E>` does not carry.
 *
 * Deliberately NOT derived from [KotlinMutableCollectionSlots]: the Kotlin frontend materializes inherited interface
 * members as fresh abstract declarations, so a derived interface would restate `dotktRemoveAll`/`dotktRetainAll`/
 * `dotktAddAll` as second declaration slots and an implementer that satisfied only the derived ones would fail to
 * load. A `MutableList` implementer carries BOTH interfaces, each with its own exact MethodImpl rows.
 */
@PublishedApi
internal interface KotlinMutableListSlots {
    /** Physical carrier of `MutableList.addAll(index, elements)`; [elements] is the receiver's own `Collection<E>`. */
    fun dotktAddAllAt(index: Int, elements: Any): Boolean
}

/** Kotlin's `set` result is independent of native void `set_Item` and other list operations. */
@PublishedApi
internal interface KotlinMutableListSetSlot {
    fun dotktSet(index: Int, element: Any?): Any?
}

/** Kotlin's `removeAt` result is independent of native void `RemoveAt` and other list operations. */
@PublishedApi
internal interface KotlinMutableListRemoveAtSlot {
    fun dotktRemoveAt(index: Int): Any?
}
