import HidingAwaitable.BaseAwaitable
import HidingAwaitable.ConfigurablePair
import HidingAwaitable.ConfigurablePending
import HidingAwaitable.ConfiguredResult
import HidingAwaitable.ConstrainedConfiguredReceiver
import HidingAwaitable.DerivedAwaitable
import HidingAwaitable.ExplicitCompletionAwaitable
import HidingAwaitable.InheritedConfiguredAwaitable
import HidingAwaitable.OverloadedConfigure
import HidingAwaitable.RivalConfiguredReceiver
import HidingAwaitable.await as awaitConfigured
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import RivalAwaitable.Pending
import RivalAwaitFrames.Pending as FramedPending
import RivalAwaitFrames.ArrayPending
import RivalAwaitFrames.await as awaitFrame
import dotkt.support.blockOn
import RivalAwaitFirst.await as awaitFirst
import RivalAwaitSecond.await as awaitSecond

// Each `await` binds the GetAwaiter its resolved bridge was published for — never the first same-shaped provider
// found in the reference set, and never a base declaration a `new GetAwaiter()` hides.
private class AwaitReader<A, B> {
    suspend fun read(value: FramedPending<B, A>): A = value.awaitFrame()
}

class AwaitProtocolSelectionTests {
    @TestAttribute
    fun completionDispatchUsesTheInterfaceSlotOnTheStoredAwaiter() {
        assertEquals(42, blockOn { ExplicitCompletionAwaitable().await() })
    }

    @TestAttribute
    fun configuredAwaitKeepsTheInheritedInterfaceApplication() {
        assertEquals("ordinary", blockOn { InheritedConfiguredAwaitable().await() })
        assertEquals("inherited", blockOn { InheritedConfiguredAwaitable().await(captureContext = false) })
    }

    @TestAttribute
    fun extensionProvidersInTwoAssembliesBindTheImportedOne() {
        assertEquals("first:6", blockOn { Pending<Int>(6).awaitFirst() })
        assertEquals("second:5", blockOn { Pending<Int>(5).awaitSecond() })
        assertEquals("selected frame", blockOn { AwaitReader<String, Int>().read(FramedPending<Int, String>("selected frame")) })
        assertEquals("array", blockOn { ArrayPending<String>("array").awaitFrame() }[0])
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
        assertEquals("applicable", blockOn { RivalConfiguredReceiver().await(captureContext = false) })
        assertEquals("constrained", blockOn { ConstrainedConfiguredReceiver().await(captureContext = false) })
        assertEquals("open constraint", blockOn { ConfigurablePending<ConfiguredResult>().awaitConfigured(captureContext = false) })
        val permuted = ConfigurablePair<Int, String>("direct", "inherited configured")
        assertEquals("direct", blockOn { permuted.awaitConfigured() })
        assertEquals("inherited configured", blockOn { permuted.awaitConfigured(captureContext = false) })
    }
}
