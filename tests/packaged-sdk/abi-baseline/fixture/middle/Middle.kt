package abi.baseline

inline fun transform(
    start: Int = encode(2),
    // Default payloads retain the Kotlin selection. In the executable body
    // the same constructor would already be bound to the CLR List constructor.
    inputs: ArrayList<Int> = ArrayList(),
    advance: (Int) -> Int,
): Int {
    inputs.add(start)
    return encode(advance(inputs[inputs.size - 1]), 3)
}

inline fun inspectReplayTargets(step: ReplayStep, complete: (Int, Int, Int) -> Unit) {
    complete(step.publishedValue, step.inheritedValue(3), replayValue(7))
}

fun route(step: Step, combine: Combine, value: Int): Int =
    dispatch(step, combine, value)

suspend fun resumeThrough(step: suspend () -> Int): Int = resumeStep(step) + 1

fun updateSharedTexts(values: NullableTexts, update: (String?) -> String?): NullableTexts =
    replaceTexts(values, update)
