package kotlin.clr

/**
 * Quotes a supported Kotlin lambda literal into a CLR expression tree.
 *
 * This frontend-only intrinsic describes the lambda rather than running it. Only
 * literal lambdas and supported expression operations can be quoted.
 */
public fun <T, R> expr(body: (T) -> R): System.Linq.Expressions.Expression1<System.Func2<T, R>> =
    error("expr must be compiled as a Kotlin lambda literal")
