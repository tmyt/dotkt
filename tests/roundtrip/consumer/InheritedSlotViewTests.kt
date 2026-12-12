import NUnit.Framework.TestAttribute
import inheritedslotviews.*

class InheritedSlotViewTests {
    @TestAttribute
    fun clrSlotViewsOnKotlinClassesCallTheSelectedDeclarations() {
        val bag = SlotViewBag()
        val copy = Array(3) { 0 }
        bag.CopyTo(copy, 0)
        check(copy.joinToString() == "4, 5, 6")
        check(bag.Count == 3)
        check(bag.IsReadOnly)
        check(SlotViewList().IndexOf("second") == 1)
    }
}
