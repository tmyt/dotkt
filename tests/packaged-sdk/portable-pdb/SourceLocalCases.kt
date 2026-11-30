fun sourceLocalScopes(): Int {
    repeat(1) { check(it == 0) }
    var changed = 1
    check(changed == 1)
    changed = 42
    check(changed == 42)
    if (changed > 0) {
        val nested = 7
        check(nested == 7)
    }
    if (changed > 0) {
        val shadow = 11
        check(shadow == 11)
    }
    if (changed > 0) {
        val shadow = 22
        check(shadow == 22)
    }
    return changed
}

inline fun sourceLocalInline(input: Int, finish: (Int) -> Int): Int {
    val materialized = input + 1
    check(materialized > 0)
    return finish(materialized)
}

fun sourceLocalExpressions(): Int {
    val expression = run {
        val inExpression = 7
        inExpression + 1
    }
    check(expression == 8)
    val result = sourceLocalInline(sourceLocalSeed()) { it }
    check(result == 42)
    return result
}

private fun sourceLocalSeed(): Int = 41

fun sourceLocalEarlyReturn(flag: Boolean): Int {
    if (flag) {
        val branchLocal = 7
        return branchLocal
    }
    val branchLocal = 9
    return branchLocal
}
