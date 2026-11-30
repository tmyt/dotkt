import NativeConversions.Source
import NativeConversions.TargetDeclared
import NativeConversions.GenericSource
import NativeConversions.GenericTarget
import NativeConversions.CollisionSource
import NativeConversions.ConversionFailure
import NativeConversions.Container
import NativeConversions.ValueSource
import NativeConversions.ValueTarget
import NativeConversions.PairSource
import NativeConversions.ClosingChoice
import NativeConversions.NamedSource
import NativeConversions.ReferenceSource
import NativeConversions.PointerSource
import NativeConversions.SpanSource
import NativeConversions.StackChoice
import NativeConversions.Alpha.Target as AlphaTarget
import NativeConversions.Beta.Target as BetaTarget
import System.Collections.Generic.List as NativeList
import kotlin.clr.ClrConversionTarget
import kotlin.clr.conversionTarget
import kotlin.clr.byref
import NUnit.Framework.TestAttribute

class NativeConversionTests {
    private fun <Unused, B> throughReference(source: PairSource<Int, B>, target: ClrConversionTarget<B>): B {
        val conversion: (PairSource<Int, B>, ClrConversionTarget<B>) -> B = PairSource::op_Implicit
        return conversion(source, target)
    }

    @TestAttribute fun exactConstructedTargetsAndDeclaringOwnersRemainSelectable() {
        val source = Source(7)
        val strings = Source.op_Implicit(source, conversionTarget<NativeList<String>>())
        val integers = Source.op_Implicit(source, conversionTarget<NativeList<Int>>())
        check(strings[0] == "value:7" && integers[0] == 7)
        check(Source.op_Explicit(source, conversionTarget<AlphaTarget>()).Value == 8)
        check(Source.op_Explicit(source, conversionTarget<BetaTarget>()).Value == 9)
        check(Source.op_Explicit(source, conversionTarget<Container.Nested>()).Value == 10)
        check(Source.op_Explicit(source, conversionTarget<IntArray>()).contentEquals(intArrayOf(7)))
        check(TargetDeclared.op_Implicit(source, conversionTarget<TargetDeclared>()).Value == 11)
        check(Source.op_Implicit(source, conversionTarget<TargetDeclared>()).Value == 47)
        check(Source.op_Implicit(source, conversionTarget<ValueTarget>()).Value == 12)
        check(ValueSource.op_Explicit(ValueSource(31), conversionTarget<Int>()) == 31)
        check(Source.op_Explicit(Source(0), conversionTarget<Int?>()) == null)
        check(Source.op_Explicit(source, conversionTarget<Int?>()) == 7)
        val generic = GenericSource<Int>(19)
        check(GenericSource.op_Implicit(generic, conversionTarget<GenericTarget<Int>>()).Value == 19)
        check(source.ToInt32() == 10007)
        val integerConversion: (Source, ClrConversionTarget<Int>) -> Int = Source::op_Explicit
        check(integerConversion(source, conversionTarget<Int>()) == 7)
        check(throughReference<String, String>(PairSource<Int, String>("selected"), conversionTarget<String>()) == "selected")
        PointerSource.op_ExplicitTo_Pointer_Of_Type_System_Ns_Int32_End_From_Type_NativeConversions_Ns_PointerSource(PointerSource())
        val span = SpanSource.op_ImplicitTo_Type_System_Ns_ReadOnlySpan_Arity_1_Of_Type_System_Ns_Int32_End_From_Type_NativeConversions_Ns_SpanSource(SpanSource())
        check(SpanSource.Total(span) == 15)
        val empty = StackChoice.op_ImplicitTo_OwnerParameter0_From_Type_NativeConversions_Ns_StackChoice_Arity_1_Of_OwnerParameter0_End<System.ReadOnlySpan<Int>>(
            StackChoice<System.ReadOnlySpan<Int>>())
        check(SpanSource.Total(empty) == 0)
    }

    @TestAttribute fun checkedExceptionsAndArgumentEvaluationKeepTheirOwnMeaning() {
        val events = mutableListOf<String>()
        fun operand(): Source { events.add("source"); return Source(5) }
        fun target(): ClrConversionTarget<Int> { events.add("target"); return conversionTarget() }
        Source.Calls = 0
        check(Source.op_Explicit(operand(), target()) == 5)
        check(events == listOf("source", "target") && Source.Calls == 1)
        events.clear()
        check(Source.op_Explicit(target = target(), source = operand()) == 5)
        check(events == listOf("target", "source") && Source.Calls == 2)
        check(Source.op_CheckedExplicit(Source(5), conversionTarget<Int>()) == 105)
        check(Source.op_Explicit(Source(-1), conversionTarget<Int>()) == -1)
        var checked = false
        try { Source.op_CheckedExplicit(Source(-1), conversionTarget<Int>()) }
        catch (_: ConversionFailure) { checked = true }
        var defined = false
        try { Source.op_Explicit(Source(-1), conversionTarget<AlphaTarget>()) }
        catch (_: ConversionFailure) { defined = true }
        check(checked && defined)
        fun throwingTarget(): ClrConversionTarget<Int> { throw IllegalStateException("selector") }
        var selector = false
        try { Source.op_Explicit(Source(3), throwingTarget()) }
        catch (_: IllegalStateException) { selector = true }
        check(selector && Source.Calls == 3)
        var location = ReferenceSource(3)
        fun replacingTarget(): ClrConversionTarget<Int> {
            location = ReferenceSource(9)
            return conversionTarget()
        }
        check(ReferenceSource.op_Explicit(byref(location), replacingTarget()) == 9)
    }

    @TestAttribute fun nativeMemberCollisionsAndKotlinCastsAreNotReinterpreted() {
        val source = CollisionSource(29)
        check(CollisionSource.op_Explicit(source, "ordinary") == -991)
        check(CollisionSource.op_ExplicitTo_Type_System_Ns_Int32_From_Type_NativeConversions_Ns_CollisionSource_Declaration2(
            source, conversionTarget<Int>()) == 29)
        val first = ClosingChoice.op_ImplicitTo_Type_NativeConversions_Ns_ClosingChoice_Arity_2_Of_OwnerParameter0_And_OwnerParameter1_End_From_OwnerParameter0<Int, Int>(
            42, conversionTarget<ClosingChoice<Int, Int>>())
        val second = ClosingChoice.op_ImplicitTo_Type_NativeConversions_Ns_ClosingChoice_Arity_2_Of_OwnerParameter0_And_OwnerParameter1_End_From_OwnerParameter1<Int, Int>(
            42, conversionTarget<ClosingChoice<Int, Int>>())
        check(first.Tag == 1 && second.Tag == 2)
        val named: (NamedSource, ClrConversionTarget<Int>) -> Int = NamedSource::op_Explicit
        check(named(NamedSource(42), conversionTarget<Int>()) == 42)
        check(NamedSource.op_Explicit(target = NamedSource(43), conversionTarget = conversionTarget<Int>()) == 43)
        val value: Any = Source(1)
        check(value !is AlphaTarget)
        var cast = false
        try { value as AlphaTarget } catch (_: ClassCastException) { cast = true }
        check(cast)
    }
}
