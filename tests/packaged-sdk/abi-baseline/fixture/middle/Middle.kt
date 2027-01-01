package abi.baseline

inline fun transform(start: Int = encode(2), advance: (Int) -> Int): Int =
    encode(advance(start), 3)

fun route(step: Step, combine: Combine, value: Int): Int =
    dispatch(step, combine, value)
