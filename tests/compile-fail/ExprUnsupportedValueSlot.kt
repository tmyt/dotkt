import kotlin.clr.expr

fun unsupportedValueSlot() = expr { value: System.DateTime -> value }
