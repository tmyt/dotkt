import HidingAwaitable.BaseAwaitable
import HidingAwaitable.DerivedAwaitable
import HidingAwaitable.OverloadedConfigure
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import RivalAwaitable.Pending
import dotkt.support.blockOn
import RivalAwaitFirst.await as awaitFirst
import RivalAwaitSecond.await as awaitSecond

// Each `await` binds the GetAwaiter its resolved bridge was published for — never the first same-shaped provider
// found in the reference set, and never a base declaration a `new GetAwaiter()` hides.
class AwaitProtocolSelectionTests {
    @TestAttribute
    fun extensionProvidersInTwoAssembliesBindTheImportedOne() {
        assertEquals("first:6", blockOn { Pending<Int>(6).awaitFirst() })
        assertEquals("second:5", blockOn { Pending<Int>(5).awaitSecond() })
    }

    @TestAttribute
    fun hidingGetAwaiterBindsTheStaticTypesDeclaration() {
        assertEquals("derived", blockOn { DerivedAwaitable().await() })
        val base: BaseAwaitable = DerivedAwaitable()
        assertEquals("base", blockOn { base.await() })
    }

    @TestAttribute
    fun overloadedConfigureAwaitSelectsTheBooleanCaptureControl() {
        val capture = arrayOf(true)
        assertEquals("plain", blockOn { OverloadedConfigure().await() })
        assertEquals("flag:False", blockOn { OverloadedConfigure().await(captureContext = false) })
        assertEquals("flag:True", blockOn { OverloadedConfigure().await(captureContext = capture[0]) })
    }
}
