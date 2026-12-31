import ClrPInvoke.NativeMethods
import ClrPInvoke.NamedOrObjectAttribute
import ClrPInvoke.NullableOverloadAttribute
import ClrPInvoke.OverloadProbeAttribute
import kotlin.clr.byref

fun main() {
    check(NamedOrObjectAttribute("value").Name == "ctor:value")
    check(NullableOverloadAttribute("value").Fixed)
    val ordinary = OverloadProbeAttribute(7).apply { Name = "ordinary" }
    check(ordinary.Name == "ordinary" && ordinary.Value == 0)
    check(NativeMethods.Add(20, 22) == 42)
    var value = 9
    NativeMethods.Increment(byref(value))
    check(value == 10)
    println("DotKt consumes C# P/Invoke: OK")
}
