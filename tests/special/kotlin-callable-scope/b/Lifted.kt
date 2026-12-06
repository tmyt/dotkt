package callableScope

fun liftedFromB(value: Int): Int {
    val callback: (Int) -> Int = { it + 20 }
    return callback(value)
}
