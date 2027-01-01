package abi.baseline

open class Step(private val seed: Int) {
    open fun step(value: Int): Int = 10 * value + seed
}

interface Combine {
    fun mix(left: Int, right: Int): Int
}

fun dispatch(step: Step, combine: Combine, value: Int): Int =
    combine.mix(step.step(value), value + 1)

fun encode(value: Int, last: Int = 7): Int = 10 * value + last

fun <A, B> second(first: A, second: B): B = second
