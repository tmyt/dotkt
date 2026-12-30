package edits

private fun label(text: String) = "first"
private fun label(number: Int) = "second"

fun left() = label("text")
fun right() = label(1)

fun callbacks(n: Int): List<() -> String> {
    fun local() = "local $n"
    val a = { "A $n" }
    val b = { "B $n" }
    return listOf(a, b, { local() }, { "one" }, { "two" })
}

inline fun applyText(block: () -> String) = block()
fun nested() = applyText { "inline argument" }

interface Cleanup {
    fun dispose(): String
}

inline fun onCleanup(crossinline action: () -> String): Cleanup =
    object : Cleanup {
        override fun dispose() = action()
    }

fun escaped(value: String) = onCleanup { "materialized $value" }

class Box<T>(val x: T) {
    private fun echo(value: T): T {
        println("echo")
        return value
    }
    fun display(): T {
        println("display")
        return x
    }
}

fun printable(box: Box<*>): Any? = box.display()

open class Root {
    val state = 1
}
interface Mark
fun <T> duplicated(x: T): String where T : Root, T : Mark = "duplicate"
open class Moving {
    val state = 2
    open fun <T> moved(x: T): String where T : Root, T : Mark = "moved"
}
class Holder<T>(val value: T) where T : Root, T : Mark {
    private fun privateCopy() = "storage copy"
    fun read() = privateCopy()
}
