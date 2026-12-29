package service.fixture

actual fun greeting(): String = dependency.hidden() + generated() + "/" + "first"

fun main() = println(greeting())

fun inlineSessionProbe(): Int = sessionInline(3) { it }
