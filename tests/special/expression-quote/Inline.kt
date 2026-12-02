package expressionquote.inlinefixture

import kotlin.clr.expr

inline fun <R> throughInline(use: (System.Linq.Expressions.Expression1<System.Func2<Int, Int>>) -> R): R =
    use(expr { value: Int -> value + 3 })
