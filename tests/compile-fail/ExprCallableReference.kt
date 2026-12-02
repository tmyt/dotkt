import kotlin.clr.expr

fun reference() {
    val notAValue: ((Int) -> Int) -> System.Linq.Expressions.Expression1<System.Func2<Int, Int>> = ::expr
}
