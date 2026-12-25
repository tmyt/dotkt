// feature fixture — il-suspendloop: a structured loop whose body spans a suspension (#82/#98). FlattenSuspendingLoops
// desugars the loop (forArray + inline forEach-over-Iterable + counted ranges) to flat CFG so the loop temps/element
// cross the resume as SM fields; + break/continue crossing the resume. All top-level suspend declarations use the
// descriptive `suspendLoop`/`SuspendLoop` stem so their simple names are UNIQUE across this assembly (bir2cir's
// cold-core suspend lowering keys top-level suspend funs by simple name). Driven by the shared `dotkt.support.blockOn` harness;
// the former `main` + golden -> one @TestAttribute method (values 1:1).
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import System.Threading.Tasks.Task
import dotkt.support.blockOn

suspend fun suspendLoopAwaitDouble(x: Int): Int {
    Task.Delay(1).await()          // genuine suspension inside the loop body
    return x * 2
}

class SuspendLoopCounter(var value: Int)

private class SuspendLoopCursor {
    private var position = 0
    operator fun iterator() = this
    suspend operator fun hasNext(): Boolean {
        Task.Delay(1).await()
        return position < 3
    }
    operator fun next(): Int {
        check(position < 3)
        return ++position
    }
}

suspend fun suspendLoopAwaitCount(counter: SuspendLoopCounter) {
    Task.Delay(1).await()
    counter.value++
}

suspend fun suspendLoopSumArray(xs: IntArray): Int {
    var acc = 0
    for (x in xs) {
        acc += suspendLoopAwaitDouble(x)
    }
    return acc
}

suspend fun <T> suspendLoopFilteredArray(xs: Array<T>, skip: T, stop: T): List<T> {
    val result = mutableListOf<T>()
    outer@ for (value in xs) {
        Task.Delay(1).await()
        if (value == skip) continue@outer
        if (value == stop) break@outer
        result.add(value)
    }
    return result
}

suspend fun suspendLoopSumList(xs: List<Int>): Int {
    var acc = 0
    xs.forEach { x ->
        acc += suspendLoopAwaitDouble(x)
    }
    return acc
}

suspend fun suspendLoopSumUntilNeg(xs: IntArray): Int {
    var acc = 0
    for (x in xs) {
        if (x == 0) continue
        if (x < 0) break
        acc += suspendLoopAwaitDouble(x)
    }
    return acc
}

suspend fun suspendLoopCountRangeSuspensions(): Int {
    val counter = SuspendLoopCounter(0)
    for (i in 1..3) {
        suspendLoopAwaitCount(counter)
    }
    return counter.value
}

suspend fun suspendLoopSumRange(): Int {
    var acc = 0
    for (i in 1..3) {
        acc += suspendLoopAwaitDouble(i)
    }
    return acc
}

suspend fun suspendLoopSumDescendingRange(): Int {
    var acc = 0
    for (i in 3 downTo 1) {
        acc += suspendLoopAwaitDouble(i)
    }
    return acc
}

// #558: inline array iteration inside a suspend lambda reads the lambda's captured extension receiver. The array
// element fact belongs to that capture descriptor; it must survive forEach splicing and reach the suspending
// forArray before the lambda is materialized as a cold state machine.
interface SuspendLoopFlowCollector<T> {
    suspend fun emit(value: T)
}

interface SuspendLoopFlow<T> {
    suspend fun collect(collector: SuspendLoopFlowCollector<T>)
}

fun <T> suspendLoopUnsafeFlow(block: suspend SuspendLoopFlowCollector<T>.() -> Unit): SuspendLoopFlow<T> =
    object : SuspendLoopFlow<T> {
        override suspend fun collect(collector: SuspendLoopFlowCollector<T>) {
            collector.block()
        }
    }

fun <T> Array<T>.suspendLoopAsFlow(): SuspendLoopFlow<T> = suspendLoopUnsafeFlow {
    forEach { emit(it) }
}

fun IntArray.suspendLoopAsFlow(): SuspendLoopFlow<Int> = suspendLoopUnsafeFlow {
    forEach { emit(it) }
}

fun <T> Array<T>.suspendLoopFirstAsFlow(): SuspendLoopFlow<T> = suspendLoopUnsafeFlow {
    emit(this@suspendLoopFirstAsFlow[0])
}

fun IntArray.suspendLoopFirstAsFlow(): SuspendLoopFlow<Int> = suspendLoopUnsafeFlow {
    emit(this@suspendLoopFirstAsFlow[0])
}

class SuspendLoopRecordingCollector<T> : SuspendLoopFlowCollector<T> {
    val values = mutableListOf<T>()
    override suspend fun emit(value: T) {
        Task.Delay(1).await()
        values.add(value)
    }
}

private inline fun suspendLoopArray(size: Int, init: (Int) -> Int) = IntArray(size, init)

class SuspendLoopTests {
    @TestAttribute
    fun spliceLocalSpillAcrossResume() {
        val initialized = blockOn {
            val boxed = Array(2) { index ->
                fun increment(index: Int) = index + 1
                suspendLoopAwaitDouble(increment(0) + index)
            }
            suspendLoopArray(boxed.size) { suspendLoopAwaitDouble(boxed[it]) }
        }
        assertEquals(4, initialized[0])
        assertEquals(8, initialized[1])
        assertEquals(listOf("a", "b"), blockOn {
            suspendLoopFilteredArray(arrayOf("a", "skip", "b", "stop", "late"), "skip", "stop")
        })
        assertEquals(listOf(1, 2), blockOn {
            suspendLoopFilteredArray(arrayOf(1, 0, 2, -1, 9), 0, -1)
        })
        assertEquals(12, blockOn { suspendLoopSumArray(intArrayOf(1, 2, 3)) })            // 12  (2 + 4 + 6)
        assertEquals(18, blockOn { suspendLoopSumList(listOf(4, 5)) })                    // 18  (8 + 10)
        assertEquals(6, blockOn {
            var total = 0
            for (x in SuspendLoopCursor()) total += x
            total
        })
        assertEquals(6, blockOn {
            var total = 0
            for (x in listOf(1, 0, 2, -1, 9)) {
                val doubled = suspendLoopAwaitDouble(x)
                if (doubled == 0) continue
                if (doubled < 0) break
                total += doubled
            }
            total
        })
        assertEquals(6, blockOn { suspendLoopSumUntilNeg(intArrayOf(1, 0, 2, -1, 9)) })   // 6   (2 + skip + 4 + break)
        assertEquals(3, blockOn { suspendLoopCountRangeSuspensions() })
        assertEquals(12, blockOn { suspendLoopSumRange() })
        assertEquals(12, blockOn { suspendLoopSumDescendingRange() })
        val generic = SuspendLoopRecordingCollector<String>()
        blockOn { arrayOf("a", "b").suspendLoopAsFlow().collect(generic) }
        assertEquals(listOf("a", "b"), generic.values)
        val specialized = SuspendLoopRecordingCollector<Int>()
        blockOn { intArrayOf(4, 5).suspendLoopAsFlow().collect(specialized) }
        assertEquals(listOf(4, 5), specialized.values)
        val genericGet = SuspendLoopRecordingCollector<String>()
        blockOn { arrayOf("first", "ignored").suspendLoopFirstAsFlow().collect(genericGet) }
        assertEquals(listOf("first"), genericGet.values)
        val specializedGet = SuspendLoopRecordingCollector<Int>()
        blockOn { intArrayOf(6, 7).suspendLoopFirstAsFlow().collect(specializedGet) }
        assertEquals(listOf(6), specializedGet.values)
    }
}
