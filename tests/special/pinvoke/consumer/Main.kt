import kotlin.clr.byref
import System.Runtime.InteropServices.Marshal
import System.Text.StringBuilder

fun main() {
    check(add(20, 22) == 42)
    check(difference_i32(20, 22) == -2 && managedSum(20, 22) == 42)
    var value = 9
    increment(byref(value))
    check(value == 10)
    check(none(7) == 7)
    check(ansi(8) == 8)
    check(auto(9) == 9)
    check(observedLastError(1234) == 1234)
    check(modeEcho(Mode.One) == Mode.One)
    check(checkUtf16("日😀") == 1)
    check(checkUtf16(null) == -1)
    check(checkUtf8("日😀") == 1)
    val held = returnUtf16(1)
    check(held == "日😀" && returnUtf16(0) == null)
    var text: String? = "日😀"
    val alias = text
    check(replaceUtf8(byref(text), 1) == 1 && text == "日😀!" && alias == "日😀")
    check(replaceUtf8(byref(text), 2) == 1 && text == "日😀!")
    check(replaceUtf8(byref(text), 0) == 1 && text == null && alias == "日😀")
    check(replaceUtf8(byref(text), 1) == -1 && text == "日😀!")
    outUtf16(byref(text), 0)
    check(text == null)
    outUtf16(byref(text), 1)
    check(text == "日😀")
    val buffer = StringBuilder(8)
    check(fillUtf16(buffer, buffer.Capacity + 1) == 3 && buffer.ToString() == "日😀")
    val inputOutput = StringBuilder(8)
    inputOutput.Append("x")
    check(appendUtf16(inputOutput, inputOutput.Capacity + 1) == 4 && inputOutput.ToString() == "x日😀")
    val small = StringBuilder(1)
    check(fillUtf16(small, small.Capacity + 1) == 0 && small.ToString() == "")
    check(fillUtf16(null, 0) == -1)
    val utf8Buffer = StringBuilder(8)
    check(fillUtf8(utf8Buffer, utf8Buffer.Capacity + 1) == 7 && utf8Buffer.ToString() == "日😀")
    check(fillUtf8(null, 0) == -1)
    repeat(32) {
        check(returnUtf16(1) == held)
        outUtf16(byref(text), 1)
        check(text == held)
    }
    check(held == "日😀" && alias == "日😀")
    val borrowed = borrowedUtf16()
    check(Marshal.PtrToStringUni(borrowed) == "日😀")
    check(Marshal.PtrToStringUni(borrowedUtf16()) == "日😀")
    println("P/Invoke direct + dll2klib round-trip: OK")
}
