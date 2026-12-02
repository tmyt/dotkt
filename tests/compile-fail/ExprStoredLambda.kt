import kotlin.clr.expr

fun stored() {
    val lambda = { x: Int -> x + 1 }
    expr(lambda)
}
