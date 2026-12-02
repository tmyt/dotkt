package expressionquote.inlinefixture

import kotlin.clr.expr

inline fun <R> throughInline(use: (System.Linq.Expressions.Expression1<System.Func2<Int, Int>>) -> R): R {
    var adjustment = 1
    val tree = expr { value: Int -> value + adjustment }
    adjustment = 3
    return use(tree)
}
