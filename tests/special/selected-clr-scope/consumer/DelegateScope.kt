package scope.consumer

import ScopeCase.NativeCallbackFactory
import ScopeCase.NativeCallbackSource
import kotlin.clr.expr

private class Cell<T>(val value: T)

private fun <T> cells(value: T): Array<Cell<T>> = Array(2) { Cell(value) }

private fun wideFunction(): (Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int) -> Int =
    { first, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, last -> first + last }

internal fun checkDelegateScope() {
    check(cells(16)[1].value == 16)
    check(NativeCallbackFactory.Create()(7) == 42)
    val source: NativeCallbackSource<*> = NativeCallbackSource<String>()
    check(source.Callback()(7) == 42)
    check(source.Transform(7) == 42)
    check(wideFunction()(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17) == 18)
    val quoted = expr { value: Int -> value + 4 }.Compile()
    check(quoted(3) == 7)
}
