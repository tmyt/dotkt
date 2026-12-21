import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import inheritedcarrier.Middle
import inheritedcarrier.BaseAction
import inheritedcarrier.ChildAction
import inheritedcarrier.IntAction
import inheritedcarrier.localAction
import inheritedcarrier.TaggedLeaf
import inheritedcarrier.RunnableContract
import inheritedcarrier.NameContract
import inheritedcarrier.LabelReader
import inheritedcarrier.LabelBase
import inheritedcarrier.IntLabel
import inheritedcarrier.SharedLabel
import inheritedcarrier.SharedIntLabel
import inheritedcarrier.GenericBase
import inheritedcarrier.GenericMiddle
import inheritedcarrier.UnitMiddle
import inheritedcarrier.UnitContract
import inheritedcarrier.genericBaseName
import roundtrip.sourcemethodname.SourceMethodBox

class ReferencedCarrierTask<out T>(val value: T) : Middle()
class ReferencedCarrierRedeclared<out T>(val value: T) : Middle(), NameContract<String>
class ReferencedCarrierDirect<out T>(val value: T) : GenericBase<String>("direct")
class ReferencedCarrierIndirect<out T>(val value: T) : GenericMiddle()
class ReferencedCarrierUnit<out T>(val value: T) : UnitMiddle()
private fun referencedCarrierRun(value: RunnableContract): Int = value.run()
private fun referencedCarrierName(value: NameContract<String>): String = value.name()
private fun <T> referencedCarrierForward(value: ReferencedCarrierTask<T>): String =
    "${referencedCarrierRun(value)}:${referencedCarrierName(value)}"
private fun <T> referencedCarrierRedeclared(value: ReferencedCarrierRedeclared<T>): String = referencedCarrierName(value)
private fun <T> referencedCarrierDirect(value: ReferencedCarrierDirect<T>): String = referencedCarrierName(value)
private fun <T> referencedCarrierIndirect(value: ReferencedCarrierIndirect<T>): String =
    "${referencedCarrierName(value)}:${genericBaseName(value)}"
private fun referencedCarrierUnitStamp(value: UnitContract<Unit>): Int = value.stamp()
private fun <T> referencedCarrierUnit(value: ReferencedCarrierUnit<T>): Int = referencedCarrierUnitStamp(value)

private fun writeCarrierTags(projected: TaggedLeaf<*>, values: System.Collections.Generic.IEnumerable<Int>) {
    for (value in values) projected.tag = value
}

private fun <T> readLabel(value: LabelReader<T>): String =
    if (value is LabelBase<*>) value.label else "other"

class InheritedCarrierRoundtripTests {
    @TestAttribute
    fun inheritedAccessorsUseTheProjectedDeclaringInterface() {
        val value: LabelReader<Int> = IntLabel()
        assertEquals("initial", readLabel(value))
        if (value is LabelBase<*>) {
            value.label = "changed"
            assertEquals("changed", value.readLocally())
        }
        assertEquals("changed", value.label)
        val shared: LabelReader<Int> = SharedIntLabel()
        assertEquals("shared", if (shared is SharedLabel<*>) shared.label else "other")
    }

    @TestAttribute
    fun inheritedOverloadsKeepTheirDeclaringInterfaceVisibility() {
        val child: ChildAction<Int> = IntAction()
        val parent: BaseAction<Int> = child
        assertEquals(42, parent.perform())
        assertEquals(42, child.perform())
        assertEquals(42, localAction(child))
    }

    @TestAttribute
    fun genericBasesPreserveClosedInterfacesAndAncestorCarriers() {
        val exact = TaggedLeaf("item")
        val projected: TaggedLeaf<*> = exact
        assertEquals(42, projected.tag)
        writeCarrierTags(projected, System.Linq.Enumerable.Range(56, 2))
        assertEquals(57, exact.tag)
        val local: ReferencedCarrierTask<*> = ReferencedCarrierTask(1)
        local.tag = 63
        assertEquals(63, local.tag)
        val direct: ReferencedCarrierDirect<Any> = ReferencedCarrierDirect(7)
        val indirect: ReferencedCarrierIndirect<Any> = ReferencedCarrierIndirect("text")
        assertEquals("direct", referencedCarrierDirect(direct))
        assertEquals("indirect:indirect", referencedCarrierIndirect(indirect))
        assertEquals("referenced", referencedCarrierRedeclared(ReferencedCarrierRedeclared(7)))
    }

    @TestAttribute
    fun unitRemainsAValueTypeArgumentInInheritedInterfaces() {
        assertEquals(45, referencedCarrierUnit(ReferencedCarrierUnit(7)))
    }

    @TestAttribute
    fun invokesSameAndRenamedMethodsOnAReferencedStarCarrier() {
        val box: SourceMethodBox<*> = SourceMethodBox("source method")
        assertEquals("source method", box.same())
        assertEquals("source method", box.aliased())
    }

    @TestAttribute
    fun referencedBaseInterfacesRemainContractsOfVariantValues() {
        assertEquals("43:referenced", referencedCarrierForward(ReferencedCarrierTask(7)))
        val widened: ReferencedCarrierTask<Any> = ReferencedCarrierTask("text")
        assertEquals("43:referenced", referencedCarrierForward(widened))
    }
}
