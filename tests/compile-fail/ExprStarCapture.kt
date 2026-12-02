import kotlin.clr.expr

fun starCapture(value: System.Collections.Generic.List<*>) = expr<Int, Any> { value }
