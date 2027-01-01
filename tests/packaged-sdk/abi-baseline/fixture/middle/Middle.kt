package abi.baseline

inline fun transform(start: Int = encode(2), advance: (Int) -> Int): Int {
    // This Kotlin constructor has no MethodDef in the shipped stdlib.
    // A later SDK must bind the frozen choice to its own CLR implementation.
    val inputs = ArrayList<Int>()
    inputs.add(start)
    return encode(advance(inputs[0]), 3)
}

fun route(step: Step, combine: Combine, value: Int): Int =
    dispatch(step, combine, value)
