import ClrPInvoke.AttributeHost.ChoiceCode
import ClrPInvoke.AttributeHost.ChoiceLabel
import ClrPInvoke.ChainProbe
import ClrPInvoke.ChainProbeText
import ClrPInvoke.OverloadProbeInt32
import ClrPInvoke.OverloadProbeStringAttribute
import ClrPInvoke.ProjectionProbeAttribute

@ProjectionProbeAttribute(7, Value = 8, Values = intArrayOf(1, 2, 3))
class AttributeCarrier

@OverloadProbeInt32(7)
class OverloadCarrier

@OverloadProbeInt32(7, Name = "x")
class NamedOverloadCarrier

@OverloadProbeStringAttribute("text", Name = "y")
class TextOverloadCarrier

@ChainProbe(Name = "omitted")
class ChainZero

@ChainProbe("")
class ChainOne

@ChainProbe("", false, Name = "explicit")
class ChainTwo

@ChoiceCode(3)
@ChoiceCode(4)
@ChoiceLabel("separate view")
class NestedChoice

class SeparateAttributeSites {
    @field:ChainProbeText("")
    @get:ChainProbe("", false)
    val value: Int = 1
}
