package roundtrip.existentialcustody

import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals

class ExistentialMemberCustodyTests {
    @TestAttribute
    fun inheritedAbstractMembersOfAStarChildDispatchToTheirSelectedDeclaration() {
        val child: CustodyChild<*> = CustodyLeaf()
        assertEquals("leaf", child.self().name())
        assertEquals("leaf", child.name())
        assertEquals("child", child.child())
        assertEquals("tag", child.tag)
        val base: CustodyBase<*> = CustodyLeaf()
        assertEquals("leaf", base.self().name())
    }

    @TestAttribute
    fun nullabilityOverloadsKeepTheirSelectedSlots() {
        val box: CustodyOverloads<*> = CustodyOverloadLeaf()
        assertEquals("int:1", box.pick(1))
        assertEquals("nullable:null", box.pick(null))
        assertEquals("int:2", box.self().pick(2))
        box.label = "written"
        assertEquals("written", box.label)
        val holder: CustodyHolder<*> = CustodyHolder("value")
        assertEquals("value", holder.read())
        assertEquals("nullable:null", holder.read(null))
        assertEquals("int:3", holder.read(3))
    }
}
