import AttributeArguments.ChoiceAttribute
import AttributeArguments.FlagAttribute

@ChoiceAttribute("x", true, "positional") class PositionalProperty
@FlagAttribute(7, true) class PositionalField
@AttributeArguments.IntsAttribute(intArrayOf(1, 2)) class PositionalArray
@AttributeArguments.Choice(enabled = true) class MissingFixedPrefix
@AttributeArguments.MixedAttribute(7) class MissingBarePrimary
fun cannotInstantiateView() = AttributeArguments.MixedCode(7)
