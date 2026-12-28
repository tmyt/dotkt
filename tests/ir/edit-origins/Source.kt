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

class Box<T>(val x: T) {
    fun display(): T {
        println("display")
        return x
    }
}

fun printable(box: Box<*>): Any? = box.display()
