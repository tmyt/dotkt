import ExpressionQuoteConstraint.Native
import kotlin.clr.expr

class NoDefault(val value: Int)

fun invalidMethodSpec() = expr { _: Int -> Native.NeedsNew<NoDefault>() }
