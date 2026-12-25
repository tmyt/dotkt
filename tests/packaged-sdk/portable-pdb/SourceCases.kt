fun documents(): Int {
    val seed = 1
    val result = withSeed { n ->
        n + seed
    }
    return result
}

fun controlFlow(): Int {
    var n = 0
    while (n < 3) {
        n++
    }
    return n
}

fun branch(flag: Boolean): Int = if (flag)
    17
else
    23

class SourceInitializer {
    val value = "42".toInt()
}

val topLevel = "42".toInt()

fun exerciseSourceCases() {
    check(documents() == 42 && controlFlow() == 3 && branch(true) == 17 && branch(false) == 23)
    check(SourceInitializer().value == 42 && topLevel == 42 && loweredEvaluations() == 42 && supplied() == 42)
    check(sourceLocalScopes() == 42 && sourceLocalExpressions() == 42)
    check(sourceLocalEarlyReturn(true) == 7 && sourceLocalEarlyReturn(false) == 9)
    check(sourceLocalStructured() == 2)
    sourceLocalResumeCases()
}

fun loweredEvaluations(): Int {
    var result = 0
    when (readNumber()) {
        21 -> result = 20
        else -> result = 1
    }
    val (left, right) = makePair()
    nullableString()?.toString()
    return result + left + right
}

private fun readNumber() = 21
private fun makePair() = Pair(20, 2)
private fun nullableString(): String? = "value"

inline fun supplied(value: Int = run { val declared = "21".toInt(); if (declared > 0) 42 else 0 }): Int = value
