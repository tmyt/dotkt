package mpp.app

import inheritedclrnames.PropertySlot
import inheritedclrnames.StringSlot
import roundtrip.genericboundoverloads.BaseChoice
import roundtrip.genericboundoverloads.OtherChoice
import roundtrip.genericboundoverloads.RightBound
import roundtrip.ctxparams.Scale
import roundtrip.receiverfunctions.Panel
import roundtrip.receiverfunctions.ReceiverDefault

interface InheritedInterfaceSlots : PropertySlot, StringSlot

interface DerivedChoice : BaseChoice, OtherChoice { fun <T : RightBound> choose(value: T): Int }

private interface HiddenReceiverDefault : ReceiverDefault {
    override fun bounceReceiver(block: context(Scale) Panel.() -> Int): context(Scale) Panel.() -> Int = block
}

@Suppress("EXPOSED_SUPER_CLASS")
class InheritedReceiverDefault : HiddenReceiverDefault
