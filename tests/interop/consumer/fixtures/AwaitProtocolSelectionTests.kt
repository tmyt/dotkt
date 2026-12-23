import HidingAwaitable.BaseAwaitable
import HidingAwaitable.BaseConstrainedPending
import HidingAwaitable.ConfigurablePair
import HidingAwaitable.ConfigurablePending
import HidingAwaitable.ConfiguredResult
import HidingAwaitable.ConstrainedConfiguredReceiver
import HidingAwaitable.DerivedAwaitable
import HidingAwaitable.ExplicitCompletionAwaitable
import HidingAwaitable.InheritedConfiguredAwaitable
import HidingAwaitable.NominalConfiguredResult
import HidingAwaitable.OverloadedConfigure
import HidingAwaitable.RivalConfiguredReceiver
import HidingAwaitable.await as awaitConfigured
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import RivalAwaitable.ConfiguredBySeparateProvider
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

private suspend fun invokeAwait(action: suspend () -> String): String = action()

class AwaitProtocolSelectionTests {
    @TestAttribute
    fun completionDispatchUsesTheInterfaceSlotOnARegistrationCopy() {
        // The public lookalike throws. The explicit implementation writes 42
        // into its own struct, not the spill used for GetResult.
        blockOn {
            for (i in 0..1) assertEquals(0, ExplicitCompletionAwaitable(i).await())
        }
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
        assertEquals(42, blockOn { 5.awaitConfigured() })
        assertEquals("await-selected", blockOn { "await".awaitConfigured() })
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
        assertEquals("inherited configured", blockOn { invokeAwait { permuted.awaitConfigured(captureContext = false) } })
        assertEquals("nominal configured", blockOn { NominalConfiguredResult().await(captureContext = false) }.Label)
        assertEquals("external provider", blockOn { ConfiguredBySeparateProvider().await(captureContext = false) })
        assertEquals("concrete reference bound",
            blockOn { BaseConstrainedPending<ConfiguredResult, ConfiguredResult>().await(captureContext = false) })
    }
}
