import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals

// A call through an interface that only inherits an abstract member denotes that member's declaration. Same-name
// overloads and a second inheriting interface make the selected declaration observable.
interface AbstractViewRoot {
    val size: Int
    var label: String
    fun measure(): Int
    fun measure(scale: Int): Int
}
interface AbstractViewMiddle : AbstractViewRoot
interface AbstractViewLeaf : AbstractViewMiddle
class AbstractViewImpl : AbstractViewLeaf {
    override val size: Int = 3
    override var label: String = "initial"
    override fun measure(): Int = 10
    override fun measure(scale: Int): Int = 10 * scale
}

private fun abstractViewMiddle(view: AbstractViewMiddle): String {
    view.label = "middle"
    return "${view.size}:${view.label}:${view.measure()}:${view.measure(2)}"
}
private fun abstractViewLeaf(view: AbstractViewLeaf): String {
    view.label = "leaf"
    return "${view.size}:${view.label}:${view.measure()}:${view.measure(3)}"
}

class InheritedAbstractInterfaceViewTests {
    @TestAttribute
    fun inheritedAbstractInterfaceViewsCallTheirDeclarations() {
        assertEquals("3:middle:10:20", abstractViewMiddle(AbstractViewImpl()))
        assertEquals("3:leaf:10:30", abstractViewLeaf(AbstractViewImpl()))
    }
}
