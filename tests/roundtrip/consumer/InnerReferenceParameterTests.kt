import NUnit.Framework.TestAttribute
import GenericValueInterop.GenericFrameApi
import kotlin.clr.ClrRef
import kotlin.clr.byref
import roundtrip.clrrefparameters.*

private class InnerReferenceEvaluation {
    var calls = 0
    fun next(): ReferenceBox<String> { calls += 1; return ReferenceBox("unwritten") }
}

private fun <A, T> selectedInnerReferenceOverload(outer: InnerReferenceOwner<A, T>, slot: ClrRef<ReferenceBox<T>>,
                                               replacement: ReferenceBox<T>): Int =
    outer.Overloaded(slot, replacement).selection

class InnerReferenceParameterTests {
    @TestAttribute
    fun constructorFactoriesPreserveNativeAliasesAndExceptionalWrites() {
        check(sameModuleInnerReferences())
        val outer: InnerReferenceOwner<Any, String> = InnerReferenceOwner<Int, String>()
        var value = ReferenceBox("before")
        var first by byref(GenericFrameApi.Reference(byref(value)))
        var second by byref(GenericFrameApi.Reference(byref(value)))
        val replacement = ReferenceBox("after")
        val writer = outer.Writer(byref(first), byref(second), replacement)
        check(value === replacement && first === replacement && second === replacement)
        check(writer.observed === replacement)
        val next = ReferenceBox("exceptional")
        try {
            outer.Writer(byref(first), byref(second), next, true)
            error("expected constructor exception")
        } catch (expected: IllegalStateException) {
            check(value === next && first === next && second === next)
        }
        check(innerReferenceForward(outer, byref(first), replacement) === replacement)
        check(first === replacement)

        val projected = ProjectedReferenceOwner<ProjectedReferenceItem<*>, ProjectedReferenceItem<*>>()
        val projectedOuter = ProjectedReferenceOuter<ProjectedReferenceItem<*>>()
        checkProjectedReferenceApplication(projected, projectedOuter, ProjectedReferenceItem<Int>(), ProjectedReferenceItem<String>())
    }

    private fun checkProjectedReferenceApplication(
        owner: ProjectedReferenceOwner<ProjectedReferenceItem<*>, ProjectedReferenceItem<*>>,
        outer: ProjectedReferenceOuter<ProjectedReferenceItem<*>>,
        before: ProjectedReferenceItem<*>, after: ProjectedReferenceItem<*>,
    ) {
        var slot: ProjectedReferenceItem<*> = before
        check(outer.Reader(byref(slot)).value === before)
        check(owner.replace(byref(slot), byref(slot), after) && slot === after)
        check(outer.Reader(byref(slot)).value === after)
        val exact = ProjectedReferenceOwner<ProjectedReferenceItem<*>, ProjectedReferenceItem<Int>>()
        check(exact.Writer(byref(slot), byref(slot), before).observed === before && slot === before)
        check(owner.Writer(byref(slot), byref(slot), after).observed === after && slot === after)
        val inherited = InheritedReferenceDerived<ProjectedReferenceItem<*>, ProjectedReferenceItem<Int>>()
        check(inherited.replace(byref(slot), byref(slot), before) && slot === before)
        check(inherited.Writer<ProjectedReferenceItem<*>>(byref(slot), byref(slot), after).observed === after && slot === after)
        check(sameModuleInheritedReference())
    }

    @TestAttribute
    fun constructorReferenceContractsIgnoreUnrelatedArgumentsAndEvaluateOperandsFirst() {
        val original = InnerReferenceOwner<Int, String>()
        @Suppress("UNCHECKED_CAST")
        val outer = original as InnerReferenceOwner<String, String>
        var value = ReferenceBox("before")
        val replacement = ReferenceBox("after")
        outer.Writer(byref(value), byref(value), replacement)
        check(value === replacement)
        @Suppress("UNCHECKED_CAST")
        val wrong = InnerReferenceOwner<Int, Int>() as InnerReferenceOwner<Any, String>
        val evaluation = InnerReferenceEvaluation()
        try {
            wrong.Writer(byref(value), byref(value), evaluation.next())
            error("expected pointee mismatch")
        } catch (expected: ClassCastException) {
            check(evaluation.calls == 1 && value === replacement)
        }
        val variant: VariantInnerReferenceOwner<Any> = VariantInnerReferenceOwner<String>()
        var widened: Any = "before"
        try {
            variant.Writer(byref(widened), "unwritten")
            error("expected variance pointee mismatch")
        } catch (expected: ClassCastException) {
            check(widened == "before")
        }
    }

    @TestAttribute
    fun constructorReferenceFactoriesRetainMethodPrimitiveAndConstraintFrames() {
        val outer: InnerReferenceOwner<Any, String> = InnerReferenceOwner<Int, String>()
        var value = ReferenceBox("before")
        var other = ReferenceBox(7)
        val replacement = ReferenceBox("after")
        val otherReplacement = ReferenceBox(42)
        outer.GenericWriter<Int>(byref(value), byref(other), replacement, otherReplacement)
        check(value === replacement && other === otherReplacement)
        check(selectedInnerReferenceOverload(outer, byref(value), replacement) == 1)
        check(sameModuleInnerReferenceOverload(outer, byref(value), replacement) == 1)
        val scalar: InnerReferenceOwner<Any, Int> = InnerReferenceOwner<String, Int>()
        var number = 7
        scalar.ScalarWriter(byref(number), 42)
        check(number == 42)
        var stream: ProjectedReferenceItem<*> = ProjectedReferenceItem<Int>()
        val next = ProjectedReferenceItem<String>()
        scalar.replaceBoth<ProjectedReferenceItem<*>>(byref(number), byref(stream), 43, next)
        check(number == 43 && stream === next)
        var text = ReferenceBox("concrete")
        check(scalar.Overloaded(byref(text), replacement).selection == 2)
        check(text === replacement)
        val bounded: BoundedInnerReferenceOwner<Any, ReferenceBoundLeaf> =
            BoundedInnerReferenceOwner<Int, ReferenceBoundLeaf>()
        var constrained = ConstrainedReferenceBox(ReferenceBoundLeaf())
        val constrainedReplacement = ConstrainedReferenceBox(ReferenceBoundLeaf())
        bounded.Writer(byref(constrained), constrainedReplacement)
        check(constrained === constrainedReplacement)
    }
}
