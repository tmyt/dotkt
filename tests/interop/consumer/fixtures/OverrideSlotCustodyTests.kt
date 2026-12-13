import NUnit.Framework.TestAttribute
import OverrideSlotCustody.*
import kotlin.clr.ClrName

private class OverloadedChild : OverloadedBase() {
    override fun Accept(value: String): String = "child-string"
}

private class HidingChild : HidingMiddle() {
    override fun Describe(): String = "child"
}

private class NullableChild : NullableOverloads<String>() {
    override fun Take(value: Int?): String = "child-int?"
}

private interface DiamondRoot { fun pick(): String = "root" }
private interface DiamondLeft : DiamondRoot { override fun pick(): String = "left" }
private interface DiamondRight : DiamondRoot
private class Diamond : DiamondLeft, DiamondRight

private class RepeatedDefaultChild : RepeatedDefaults() {
    @ClrName("Read")
    fun ordinary(): Int = 99
}

private class RepeatedAuthoredChild : RepeatedDefaults() {
    override var Value: Int = 0
}

private class PublicHandlerChild : PublicHandlers()
private class ClosedHandlerChild : GenericHandlers<Int>() {
    override fun Read(): Int = 73
}
private class ClosedDefaultChild : GenericDefaults<String>() {
    override fun Read(): Int = 89
}

private class StaticIteratorCounter {
    companion { fun iterator(): Int = 42 }
}

private abstract class KotlinOverloads<T> {
    open fun take(value: T): String = "base-T"
    open fun take(value: T?, marker: Int): String = "base-T?"
}
private class KotlinNullableChild : KotlinOverloads<String>() {
    override fun take(value: String?, marker: Int): String = "child-T?"
}

class OverrideSlotCustodyTests {
    @TestAttribute fun overrideBindsTheSelectedOverloadOnly() {
        val child = OverloadedChild()
        check(child.CallString("x") == "child-string") { child.CallString("x") }
        check(child.CallObject("x") == "base-object") { child.CallObject("x") }
    }

    @TestAttribute fun overrideBindsTheRedeclaredSlotNotTheHiddenRoot() {
        val child = HidingChild()
        check(child.CallMiddle() == "child") { child.CallMiddle() }
        check(child.CallRoot() == "root") { child.CallRoot() }
        check((child as HiddenRoot).Describe() == "root")
    }

    @TestAttribute fun overrideBindsTheNullabilitySelectedGenericOverload() {
        val child = NullableChild()
        check(child.CallNullable(1) == "child-int?") { child.CallNullable(1) }
        check(child.CallInt(1) == "base-int") { child.CallInt(1) }
        check(child.CallT("s") == "base-T") { child.CallT("s") }
    }

    @TestAttribute fun diamondInheritsTheMostSpecificDefault() {
        val value = Diamond()
        check(value.pick() == "left")
        check((value as DiamondRoot).pick() == "left")
        check((value as DiamondRight).pick() == "left")
    }

    @TestAttribute fun inheritedViewsRetainEverySelectedInterfaceConstruction() {
        val value = RepeatedDefaultChild()
        check(value.InvokeDefaults() == "11:22:31:32")
        check(value.ordinary() == 99)
        val authored = RepeatedAuthoredChild()
        check(authored.InvokeValuesInOrder() == "41:41:42:42" && authored.Value == 42)
    }

    @TestAttribute fun publicImplementationsKeepTheirConstructedInterfaceSlots() {
        check(PublicHandlerChild().InvokeHandlers() == 1122)
    }

    @TestAttribute fun genericIntermediatesRetainAllSelectedInterfaceSlots() {
        check(ClosedHandlerChild().InvokeReaders() == 7373)
        check(ClosedDefaultChild().InvokeReaders() == 8989)
    }

    @TestAttribute fun staticIteratorIsNotAnInstanceSlot() {
        check(StaticIteratorCounter.iterator() == 42)
    }

    @TestAttribute fun kotlinOverrideBindsTheNullableOverloadOnly() {
        val child = KotlinNullableChild()
        val base: KotlinOverloads<String> = child
        check(base.take(null, 0) == "child-T?") { base.take(null, 0) }
        check(base.take("s") == "base-T") { base.take("s") }
    }
}
