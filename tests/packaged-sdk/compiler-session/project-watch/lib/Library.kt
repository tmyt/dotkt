package graph

fun helper(): Int = 1
inline fun expanded(x: () -> Int): Int = x() + 10
fun withDefault(value: Int = 20): Int = value
