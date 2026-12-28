import System.Collections.Generic.List
import kotlin.clr.byref

class string {
    companion object { fun create() = string() }
}
class void
class `object`
class int
fun echo(x: string): string = x
fun echo(x: String): String = x
fun echo(x: void): void = x
fun echo(x: `object`): `object` = x
fun echo(x: int): int = x
fun echo(x: Int): Int = x
fun make(): string = string.create()
fun consume(f: () -> void): void = f()

enum class TargetEnum { FIRST, SECOND }

class TargetList<T> : List<T>()

class TargetResource : AutoCloseable {
    override fun close() {}
}

private class TargetSlot<T>(var value: T)

fun primitive(value: Int): Int = value

private fun six(a: String, b: String, c: String, d: String, e: String, f: String): Int =
    a.length + b.length + c.length + d.length + e.length + f.length

fun trimmedBranchDepth(text: String?, early: Boolean): Int {
    val kept = text ?: if (early) return 11 else return 13
    return six(kept, kept, kept, kept, kept, kept)
}

private fun sumSix(a: Int?, b: Int?, c: Int?, d: Int?, e: Int?, f: Int?): Int =
    (a ?: 0) + (b ?: 0) + (c ?: 0) + (d ?: 0) + (e ?: 0) + (f ?: 0)

fun trimmedSafeCastDepth(early: Boolean, fallback: Int?): Int {
    val kept: Int? = if (early) ((return 11) as? Int) else fallback
    return sumSix(kept, kept, kept, kept, kept, kept)
}

fun nullableShape(values: List<String?>): String? = values[0]

fun carry(
    values: List<String>,
    transform: (String) -> String,
): List<String> {
    transform("target")
    return values
}

fun main() {
    System.checkPrimitiveNames()
    val local = make()
    if (echo(local) !== local || echo("text") != "text") error("local classifier")
    val v = void()
    check(consume { v } === v)
    check(string::class.simpleName == "string" && string::class.qualifiedName == "string")
    val o = `object`()
    val number = int()
    if (echo(v) !== v || echo(o) !== o || echo(number) !== number || echo(42) != 42) error("local vs primitive")
    val values = TargetList<String>()
    if (TargetEnum.FIRST.ordinal != 0 || values.Count != 0) error("target shape")
    TargetResource().close()
    val derived = TargetDerived(42)
    check(derived.inlineBase { it } == 42 && derived.deferredBase()() == 42)
    val slot = TargetSlot("old")
    val old = System.Threading.Interlocked.Exchange<String>(byref(slot.value), "selected")
    check(old == "old" && slot.value == "selected")
    println("target-universe")
}
