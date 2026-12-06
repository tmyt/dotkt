package callableScope

fun liftedFromA(value: Int): Int {
    val callback: (Int) -> Int = { it + 10 }
    return callback(value)
}
