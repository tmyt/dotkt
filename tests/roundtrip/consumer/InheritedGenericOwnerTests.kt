package roundtriptests.inheritedowner

import NUnit.Framework.TestAttribute
import roundtrip.inheritedowner.*
import InheritedGenericOwners.Outer1.Contract as OwnContract
import InheritedGenericOwners.Outer.Contract as InheritedContract
import InheritedGenericOwners.OffsetBase
import InheritedGenericOwners.OffsetCalls
import InheritedGenericOwners.INestedOffsetView
import InheritedGenericOwners.NestedOffsetView

private class MixedOffsets : OffsetBase(), OwnContract<Int, String>, InheritedContract<Int, String> {
    override fun get_Offset(): Int = 19
}

private open class InheritedOffset : InheritedContract<Int, String> { override val Offset: Int get() = 7 }
private class OwnOffset : InheritedOffset(), OwnContract<Int, String> { override fun get_Offset() = 19 }
private fun nestedOffset(view: INestedOffsetView) = view.get_Offset()

private fun <T : Any> importedEcho(value: ImportedGenericOwner<T>, item: T): T = value.Echo(item)

internal open class ValueBase<T>(open var value: T)
internal open class Middle<A, B>(v: B) : ValueBase<B>(v)
internal class Leaf<X>(v: X) : Middle<Int, X>(v) {
    internal inline fun change(f: (X) -> X) { super.value = f(super.value) }
}
private class PropertyChild<A, B> : InheritedGenericOwners.Base<B>()

class InheritedGenericOwnerTests {
    @TestAttribute fun inheritedAccessorsUseTheDeclaringFrame() {
        val leaf = Leaf("a")
        leaf.change { it + "b" }
        check(leaf.value == "ab")

        val child = PropertyChild<Int, String>()
        val bound = child::Value
        val unbound = PropertyChild<Int, String>::Value
        bound.set("first")
        check(unbound.get(child) == "first")
        unbound.set(child, "second")
        check(bound.get() == "second")
    }

    @TestAttribute fun inheritedAbstractSlotDispatchesThroughCallsAndReferences() {
        val handle = ImportedHandle()
        disposeInProducer(handle)
        val dispose = ImportedDisposable::Dispose
        dispose(handle)
        check(handle.count == 2)
    }

    @TestAttribute fun sameFlattenedArityDoesNotMergeDistinctNestedInterfaceSlots() {
        val mixed = MixedOffsets()
        check(OffsetCalls.Own(mixed) == 19)
        check(OffsetCalls.Inherited(mixed) == 7)
        check(nestedOffset(NestedOffsetView()) == 37)
        val own = OwnOffset()
        check(OffsetCalls.Own(own) == 19 && OffsetCalls.Inherited(own) == 7)
        check(OffsetCalls.SharesInheritedSlot(InheritedOffset(), own))
    }

    @TestAttribute fun importedSubclassRetainsClosedOwnerAndMethodArguments() {
        val direct = nativeOwner()
        val scoped: InheritedGenericOwners.ScopedBox1<Int> = scopedBox()
        check(scoped.Echo(42) == 42)
        val element = InheritedGenericOwners.IntBridge()
        check(passNativeOwner(direct).Echo(element) === element)
        check(element.useNativeOwner(direct) === element)
        var visited = false
        visitNative({ visited = this === element }, element)
        check(visited)
        val value = ImportedIntOwner()
        check(value.Echo(7) == 7)
        check(value.Convert(9, "imported") == "imported")
        val echo = value::Echo
        check(echo(11) == 11)
    }

    @TestAttribute fun importedGenericSubclassRetainsItsOpenFrame() {
        val strings = ImportedGenericOwner<String>()
        val integers = ImportedGenericOwner<Int>()
        check(importedEcho(strings, "value") == "value")
        check(importedEcho(integers, 9) == 9)
        check(strings.forward("self") == "self")
        check(integers.forward(11) == 11)
    }

    @TestAttribute fun importedNestedBaseRetainsBothOwnerArguments() {
        val value = ImportedNestedOwner()
        check(value.Outer("outer") == "outer")
        check(value.Inner(9) == 9)
    }
}
