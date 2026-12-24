package scope.consumer

import ScopeCase.NativeCallbackFactory
import ScopeCase.NativeCallbackSource
import ScopeCase.CallbackBase
import kotlin.clr.expr

private class Cell<T>(val value: T)

private class Callback : CallbackBase(), (Int) -> Int {
    override fun invoke(p1: Int): Int = p1 + 1
}

private fun <T> cells(value: T): Array<Cell<T>> = Array(2) { Cell(value) }

private fun wideFunction(): (Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int, Int) -> Int =
    { first, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, last -> first + last }

private fun checkCoreDelegate(fn: (Int) -> Int) {
    check((fn as System.Delegate).GetInvocationList().size == 1)
}

internal fun checkDelegateScope() {
    val original = Callback()
    val fn: (Int) -> Int = original
    check(fn(41) == 42)
    checkCoreDelegate(fn)
    check((fn as CallbackBase).Value == 42)
    check(fn === original)
    check(cells(16)[1].value == 16)
    check(NativeCallbackFactory.Create()(7) == 42)
    val source: NativeCallbackSource<*> = NativeCallbackSource<String>()
    check(source.Callback()(7) == 42)
    check(source.Transform(7) == 42)
    check(wideFunction()(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17) == 18)
    val quoted = expr { value: Int -> value + 4 }.Compile()
    check(quoted(3) == 7)
}
