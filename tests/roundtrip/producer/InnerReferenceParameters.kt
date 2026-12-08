package roundtrip.clrrefparameters

import kotlin.clr.ClrRef
import kotlin.clr.byref
import System.IO.MemoryStream
import System.IO.Stream

class InnerReferenceOwner<out Unrelated, T> {
    fun <U : MemoryStream> replaceBoth(owner: ClrRef<T>, method: ClrRef<U>, ownerValue: T, methodValue: U) {
        owner.value = ownerValue
        method.value = methodValue
    }

    inner class Writer(first: ClrRef<ReferenceBox<T>>, second: ClrRef<ReferenceBox<T>>,
                       replacement: ReferenceBox<T>, fail: Boolean = false) {
        val observed: ReferenceBox<T>
        init {
            first.value = replacement
            observed = second.value
            if (fail) throw IllegalStateException("written")
        }
    }
    inner class GenericWriter<U>(first: ClrRef<ReferenceBox<T>>, second: ClrRef<ReferenceBox<U>>,
                                 value: ReferenceBox<T>, other: ReferenceBox<U>) {
        init { first.value = value; second.value = other }
    }
    inner class ScalarWriter(slot: ClrRef<T>, replacement: T) {
        init { slot.value = replacement }
    }
    inner class Overloaded {
        val selection: Int
        constructor(slot: ClrRef<ReferenceBox<T>>, replacement: ReferenceBox<T>) {
            slot.value = replacement
            selection = 1
        }
        constructor(slot: ClrRef<ReferenceBox<String>>, replacement: ReferenceBox<String>) {
            slot.value = replacement
            selection = 2
        }
    }
}

fun sameModuleInnerReferences(): Boolean {
    val outer: InnerReferenceOwner<Any, String> = InnerReferenceOwner<Int, String>()
    var value = ReferenceBox("before")
    val replacement = ReferenceBox("after")
    val writer = outer.Writer(byref(value), byref(value), replacement)
    var other = ReferenceBox(7)
    val otherReplacement = ReferenceBox(42)
    outer.GenericWriter<Int>(byref(value), byref(other), replacement, otherReplacement)
    val scalar: InnerReferenceOwner<Any, Int> = InnerReferenceOwner<String, Int>()
    var number = 7
    scalar.ScalarWriter(byref(number), 42)
    var stream: ProjectedReferenceItem<*> = ProjectedReferenceItem<Int>()
    val next = ProjectedReferenceItem<String>()
    scalar.replaceBoth<ProjectedReferenceItem<*>>(byref(number), byref(stream), 43, next)
    val bounded: BoundedInnerReferenceOwner<Any, ReferenceBoundLeaf> =
        BoundedInnerReferenceOwner<Int, ReferenceBoundLeaf>()
    var constrained = ConstrainedReferenceBox(ReferenceBoundLeaf())
    val constrainedReplacement = ConstrainedReferenceBox(ReferenceBoundLeaf())
    bounded.Writer(byref(constrained), constrainedReplacement)
    return value === replacement && writer.observed === replacement && other === otherReplacement
        && number == 43 && stream === next && constrained === constrainedReplacement
}

fun <A, T> innerReferenceForward(outer: InnerReferenceOwner<A, T>, slot: ClrRef<ReferenceBox<T>>,
                               replacement: ReferenceBox<T>): ReferenceBox<T> =
    outer.Writer(slot, slot, replacement).observed

fun <A, T> sameModuleInnerReferenceOverload(outer: InnerReferenceOwner<A, T>, slot: ClrRef<ReferenceBox<T>>,
                                          replacement: ReferenceBox<T>): Int =
    outer.Overloaded(slot, replacement).selection

class BoundedInnerReferenceOwner<out Unrelated, T : ReferenceBoundBase> {
    inner class Writer(slot: ClrRef<ConstrainedReferenceBox<T>>, replacement: ConstrainedReferenceBox<T>) {
        init { slot.value = replacement }
    }
}

class VariantInnerReferenceOwner<out T> {
    inner class Writer(slot: ClrRef<T>, replacement: T) {
        init { slot.value = replacement }
    }
}

interface ProjectedReferenceTag
class ProjectedReferenceItem<T> : MemoryStream(), ProjectedReferenceTag
class ProjectedReferenceOwner<T : MemoryStream, Other>
    where Other : MemoryStream, Other : ProjectedReferenceTag {
    fun replace(first: ClrRef<T>, second: ClrRef<T>, replacement: T): Boolean {
        first.value = replacement
        return second.value === replacement
    }
    inner class Writer(first: ClrRef<T>, second: ClrRef<T>, replacement: T) {
        init { first.value = replacement }
        val observed = second.value
    }
}

class ProjectedReferenceOuter<T : MemoryStream> {
    inner class Reader(slot: ClrRef<T>) {
        val value = slot.value
    }
}

open class InheritedReferenceBase<A : Stream, Other> where Other : MemoryStream, Other : ProjectedReferenceTag {
    fun replace(first: ClrRef<A>, second: ClrRef<A>, replacement: A): Boolean {
        first.value = replacement
        return second.value === replacement
    }
    inner class Writer<B>(first: ClrRef<A>, second: ClrRef<A>, replacement: A)
        where B : MemoryStream, B : ProjectedReferenceTag {
        init { first.value = replacement }
        val observed = second.value
    }
}

class InheritedReferenceDerived<A : MemoryStream, Other> : InheritedReferenceBase<A, Other>()
    where Other : MemoryStream, Other : ProjectedReferenceTag

fun sameModuleInheritedReference(): Boolean {
    val receiver = InheritedReferenceDerived<ProjectedReferenceItem<*>, ProjectedReferenceItem<Int>>()
    val previous = ProjectedReferenceItem<Int>()
    var slot: ProjectedReferenceItem<*> = previous
    val next = ProjectedReferenceItem<String>()
    check(receiver.replace(byref(slot), byref(slot), next) && slot === next)
    return receiver.Writer<ProjectedReferenceItem<*>>(byref(slot), byref(slot), previous).observed === previous
        && slot === previous
}
