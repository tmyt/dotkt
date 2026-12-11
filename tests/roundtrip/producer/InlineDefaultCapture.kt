package roundtrip.defaultcapture

inline fun <R> deferredValue(
    action: () -> Unit,
    value: R,
    noinline effect: () -> Unit,
    noinline callback: () -> R = { effect(); value },
): () -> R { action(); return callback }

inline fun sharedDefault(
    action: () -> Unit,
    noinline effect: () -> Unit,
    noinline first: () -> Unit = effect,
    noinline second: () -> Unit = effect,
): () -> Unit {
    action()
    check(first === effect)
    check(second === effect)
    effect()
    return { effect(); first(); second() }
}

inline fun String.orderedDefault(
    action: () -> Unit,
    noinline effect: () -> Int,
    first: Int = effect(),
    second: Int = effect(),
): String {
    action()
    return this + first + ":" + second
}

fun sameModuleDeferred(effect: () -> Unit): () -> String =
    deferredValue({}, "same", effect)

inline fun inlineDefaultCall(block: () -> Int, value: Int = block()): Int = value

fun sameModuleEarlyDefault(): Int {
    inlineDefaultCall({ return 42 })
    return 0
}

fun capturedCellDefault(value: Int = run {
    var count = 40
    val step = object { fun increment() { count++ } }
    step.increment()
    step.increment()
    count
}): Int = value

class CapturedEnclosing<T>(val value: T) {
    inner class Member<U>(val own: U) {
        fun defaults(local: U = own, enclosing: T = value): String = "$local:$enclosing"
    }
}

// Each omitted default below allocates mutable captured storage of its own;
// the consuming call site owns that storage, never the producer's.
fun capturedCellLambdaDefault(counter: () -> Int = run {
    var next = 10
    val increment: () -> Int = { ++next }
    increment
}): Int = counter() * 100 + counter()

fun <T> capturedGenericCellDefault(seed: T, latest: () -> T = run {
    var last = seed
    val replace = { value: T -> last = value }
    replace(seed)
    val read: () -> T = { last }
    read
}): T = latest()

class CapturedCellConstructorDefault(val value: Int = run {
    var total = 2
    val step = object { fun add() { total += 3 } }
    step.add()
    total
})

inline fun inlineCapturedCell(): Int {
    var total = 5
    val step = { total += 2 }
    step()
    step()
    return total
}

inline fun inlineCapturedCellDefault(value: Int = run {
    var total = 1
    val step = object { fun triple() { total *= 3 } }
    step.triple()
    step.triple()
    total
}): Int = value

fun sameFileCapturedCells(): Int = inlineCapturedCell() * 100 + inlineCapturedCellDefault()
