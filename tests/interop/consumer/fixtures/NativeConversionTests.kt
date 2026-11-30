import NativeConversions.Source
import NativeConversions.TargetDeclared
import NativeConversions.GenericSource
import NativeConversions.GenericTarget
import NativeConversions.CollisionSource
import NativeConversions.ConversionFailure
import NativeConversions.Container
import NativeConversions.ValueSource
import NativeConversions.ValueTarget
import NativeConversions.Alpha.Target as AlphaTarget
import NativeConversions.Beta.Target as BetaTarget
import System.Collections.Generic.List as NativeList
import kotlin.clr.ClrConversionTarget
import kotlin.clr.conversionTarget
import NUnit.Framework.TestAttribute

class NativeConversionTests {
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
    }

    @TestAttribute fun nativeMemberCollisionsAndKotlinCastsAreNotReinterpreted() {
        val source = CollisionSource(29)
        check(CollisionSource.op_Explicit(source, "ordinary") == -991)
        check(CollisionSource.op_ExplicitTo_Type_System_Ns_Int32_From_Type_NativeConversions_Ns_CollisionSource_Declaration2(
            source, conversionTarget<Int>()) == 29)
        val value: Any = Source(1)
        check(value !is AlphaTarget)
        var cast = false
        try { value as AlphaTarget } catch (_: ClassCastException) { cast = true }
        check(cast)
    }
}
