import kotlin.clr.expr

fun anonymousArgument() = expr(fun(value: Int): Int { return value + 1 })
