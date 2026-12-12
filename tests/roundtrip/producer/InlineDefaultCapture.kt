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

// Each omitted default below allocates a fresh instance of the producer's cell
// at the consuming call site, so no two evaluations share a captured local.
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

// An object literal and a lambda that capture the same local share one cell,
// so every module that evaluates these bodies must name the producer's cell.
fun sharedCellDefault(value: Int = run {
    var count = 1
    val step = object { fun bump() { count += 10 } }
    val twice = { count *= 2 }
    step.bump()
    twice()
    step.bump()
    count
}): Int = value

fun nestedSharedCellDefault(value: Int = run {
    var count = 2
    val outer = object {
        fun go(): Int {
            val inner = object { fun add() { count += 7 } }
            val read = { inner.add(); count * 3 }
            return read()
        }
    }
    outer.go() + count
}): Int = value

inline fun inlineSharedCell(finish: (Int) -> Int): Int {
    var count = 3
    val step = object { fun add() { count += 1 } }
    val scale = { count *= 5 }
    step.add()
    scale()
    return finish(count)
}

inline fun runDeferredCell(crossinline block: () -> Unit) {
    val deferred = { block() }
    deferred()
}

inline fun inlineDeferredSharedCell(finish: (Int) -> Int): Int {
    var total = 1
    val step = object { fun add() { total += 4 } }
    runDeferredCell { total *= 3; step.add() }
    return finish(total)
}

inline fun inlineDeferredCell(finish: (Int) -> Int): Int {
    var total = 2
    runDeferredCell { total *= 5 }
    return finish(total)
}
