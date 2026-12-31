import ClrPInvoke.AttributeHost.ChoiceCode
import ClrPInvoke.ChainProbe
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
class NestedChoice
