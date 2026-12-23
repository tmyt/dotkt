// An expression that can leave its statement (`?: return`, `!!`, a throwing branch) runs where it is written: as often
// as the loop around it, and after the operands to its left. Each test compares the full trace with Kotlin/JVM's.
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import System.Threading.Interlocked
import System.Threading.Tasks.Task
import dotkt.support.blockOn
import kotlin.clr.byref

private class OrderTrace(private val limit: Int = 3) {
    val out = mutableListOf<Any?>()

    fun add(value: Any?) { out.add(value) }
    fun mark(name: String): String { out.add(name); return name }
    fun next(index: Int): String? { out.add("n$index"); return if (index < limit) "v$index" else null }
    fun holds(index: Int): Boolean { out.add("c$index"); return index < limit }
    fun join(left: String, right: String): String { out.add("join"); return left + right }
    fun box(): OrderBox { out.add("box"); return OrderBox(this) }

    suspend fun pause() { Task.Delay(1).await() }
    suspend fun joinPaused(left: String, right: String): String { pause(); return join(left, right) }
    suspend fun joinAtOnce(left: String, right: String): String = join(left, right)
}

private class OrderBox(private val trace: OrderTrace) {
    var value = ""
    fun put(left: String, right: String): OrderBox { trace.add("put"); value += left + right; return this }
    suspend fun putPaused(text: String): OrderBox { trace.pause(); trace.add("put"); value += text; return this }
}

private data class OrderPoint(var x: Int, var y: Int)

@JvmInline
private value class OrderId(val value: Int) {
    fun plus(first: Int, second: Int): Int = value * 100 + first * 10 + second
}

private inline fun orderFastForEach(values: List<String>, action: (String) -> Unit) {
    for (index in values.indices) action(values[index])
}

private inline fun orderEarly(index: Int, test: (Int) -> Boolean): String {
    if (test(index)) return "yes"
    return "no"
}

private fun orderOf(limit: Int = 3, body: suspend (OrderTrace) -> Any?): String {
    val trace = OrderTrace(limit)
    val end = blockOn {
        try {
            "=" + body(trace)
        } catch (_: IllegalStateException) {
            "!state"
        } catch (_: IllegalArgumentException) {
            "!argument"
        } catch (_: NullPointerException) {
            "!null"
        }
    }
    return (trace.out + end).joinToString(" ")
}

private suspend fun orderRangeReturn(trace: OrderTrace): String {
    for (index in 1..4) {
        val value = trace.next(index) ?: return "left"
        trace.add(value)
    }
    trace.pause()
    return "end"
}

private suspend fun orderEmptyRange(trace: OrderTrace): String {
    for (index in 1..0) trace.add(trace.next(9) ?: return "left")
    trace.pause()
    return "end"
}

private suspend fun orderDownTo(trace: OrderTrace): String {
    for (index in 2 downTo 0) trace.add(trace.next(index) ?: return "left")
    trace.pause()
    return "end"
}

private suspend fun orderArray(trace: OrderTrace, values: IntArray): String {
    for (value in values) trace.add(trace.next(value) ?: return "left")
    trace.pause()
    return "end"
}

private suspend fun orderContinue(trace: OrderTrace): String {
    for (index in 2..4) trace.add(trace.join(trace.mark("a"), trace.next(index) ?: continue))
    trace.pause()
    return "end"
}

private suspend fun orderBreakOuter(trace: OrderTrace): String {
    outer@ for (row in 1..3) {
        for (column in 0..2) trace.add(trace.join(trace.mark("a"), trace.next(row + column) ?: break@outer))
        trace.pause()
    }
    return "end"
}

private suspend fun orderSuspendingLoop(trace: OrderTrace): String {
    for (index in 2..4) {
        trace.add(trace.join(trace.mark("a"), trace.next(index) ?: continue))
        trace.pause()
    }
    return "end"
}

private suspend fun orderLoopVariable(trace: OrderTrace): String {
    for (index in 1..3) trace.add(trace.join(trace.mark("a"), "v" + run { if (index == 2) continue; index }))
    trace.pause()
    return "end"
}

private suspend fun orderCheckMessage(trace: OrderTrace): String {
    var count = 0
    for (index in 1..4) check(trace.holds(++count)) { "message" }
    trace.pause()
    return "end"
}

private suspend fun orderCheckInIf(trace: OrderTrace, enabled: Boolean): String {
    for (index in 1..2) {
        if (enabled) check(trace.holds(9)) { "message $index" }
        trace.add(index)
    }
    trace.pause()
    return "end"
}

private suspend fun orderRepeat(trace: OrderTrace): String {
    var count = 0
    repeat(4) { trace.add(trace.next(++count) ?: return "left") }
    trace.pause()
    return "end"
}

private suspend fun orderRepeatLabel(trace: OrderTrace): String {
    repeat(4) { trace.add(trace.next(it) ?: return@repeat) }
    trace.pause()
    return "end"
}

private suspend fun orderArgument(trace: OrderTrace): String {
    val value = trace.join(trace.mark("a"), trace.next(9) ?: return "left")
    trace.pause()
    return value
}

private suspend fun orderReceiver(trace: OrderTrace, index: Int): String {
    val box = trace.box().put(trace.mark("a"), trace.next(index) ?: return "left").put(trace.mark("b"), trace.next(index)!!)
    trace.pause()
    return box.value
}

private suspend fun orderSuspendArgument(trace: OrderTrace, index: Int): String =
    trace.joinPaused(trace.mark("a"), trace.next(index) ?: return "left")

private suspend fun orderImmediateArgument(trace: OrderTrace, index: Int): String {
    val value = trace.joinAtOnce(trace.mark("a"), trace.next(index) ?: return "left")
    trace.pause()
    return value
}

private suspend fun orderSuspendReceiver(trace: OrderTrace, index: Int): String =
    trace.box().putPaused(trace.next(index) ?: return "left").value

private suspend fun orderAroundSuspension(trace: OrderTrace, index: Int): String = trace.join(
    trace.join(trace.mark("a"), trace.next(index) ?: return "first"),
    trace.joinPaused(trace.mark("b"), trace.next(index + 1) ?: return "second"),
) + trace.join(trace.mark("c"), trace.next(index + 2) ?: return "third")

private suspend fun orderMutation(trace: OrderTrace): String {
    var text = "old"
    val joined = trace.join(text, trace.next(1).let { text = "new"; if (it == null) return "left"; it })
    trace.pause()
    return "$joined $text"
}

private suspend fun orderStores(trace: OrderTrace): String {
    val array = LongArray(2)
    val point = OrderPoint(1, 2)
    for (index in 0..3) {
        array[trace.mark("i").length - index.coerceAtMost(1)] += (trace.next(index) ?: break).length.toLong()
        point.y += index * (trace.next(index)?.length ?: return "left")
    }
    trace.pause()
    return "${array[0]} ${array[1]} $point"
}

private suspend fun <T> orderGeneric(trace: OrderTrace, first: T, second: T?): List<T> {
    val out = mutableListOf<T>()
    for (index in 1..2) out.addAll(listOf(first, second ?: return out))
    trace.pause()
    return out
}

private suspend fun orderValueReceiver(trace: OrderTrace, second: Int?): Int {
    var id = OrderId(1)
    val sum = id.plus(id.value + 1, run { id = OrderId(5); second ?: return -1 })
    trace.pause()
    return sum + id.value * 1000
}

private suspend fun orderByReference(trace: OrderTrace): String {
    var total = 10
    for (index in 1..4) Interlocked.Add(byref(total), trace.next(index)?.length ?: break)
    trace.pause()
    Interlocked.Add(byref(total), run { total = 50; trace.next(1)?.length ?: return "left" })
    return "$total"
}

private suspend fun orderCapturedStore(trace: OrderTrace): String {
    var text = ""
    fun append(value: String): String { text += value; return text }
    for (index in 1..4) trace.add(trace.join(append("a"), append(trace.next(index) ?: break)))
    trace.pause()
    return append("z")
}

private suspend fun orderClassReference(trace: OrderTrace, index: Int): Int {
    val values = listOf(OrderBox::class, trace.next(index) ?: return -1)
    trace.pause()
    return values.size
}

private suspend fun orderListIndex(trace: OrderTrace, text: String): String {
    val lists = mapOf("a" to listOf(4, 5, 6))
    trace.pause()
    val own = lists.getValue("a")
    val counted = own[own.count { it > 4 } - 1]
    val block = own[run { var index = 0; if (own.size > 2) index = 2; index }]
    val tried = own[try { text.toInt() } catch (_: Exception) { 0 }]
    val contained = if (own.contains(try { text.toInt() } catch (_: Exception) { 4 })) "in" else "out"
    val early = own[trace.next(text.toIntOrNull() ?: return "$counted $block $tried $contained")?.length ?: return "none"]
    trace.pause()
    return "$counted $block $tried $contained $early"
}

private suspend fun orderInTry(trace: OrderTrace): String {
    for (index in 1..4) {
        try {
            trace.add(trace.join(trace.mark("a"), trace.next(index) ?: return "left"))
        } finally {
            trace.add("f")
        }
    }
    trace.pause()
    return "end"
}

class SuspendStatementOrderTests {
    @TestAttribute
    fun earlyExitRunsOncePerIteration() {
        assertEquals("n1 v1 n2 v2 n3 =left", orderOf { orderRangeReturn(it) })
        assertEquals("n1 v1 n2 v2 n3 v3 n4 v4 =end", orderOf(9) { orderRangeReturn(it) })
        assertEquals("=end", orderOf { orderEmptyRange(it) })
        assertEquals("n2 v2 n1 v1 n0 v0 =end", orderOf { orderDownTo(it) })
        assertEquals("n1 v1 n5 =left", orderOf { orderArray(it, intArrayOf(1, 5, 2)) })
    }

    @TestAttribute
    fun loopTransferStaysInsideItsLoop() {
        assertEquals("a n2 join av2 a n3 a n4 =end", orderOf { orderContinue(it) })
        assertEquals("a n1 join av1 a n2 join av2 a n3 =end", orderOf { orderBreakOuter(it) })
        assertEquals("a n2 join av2 a n3 a n4 =end", orderOf { orderSuspendingLoop(it) })
        assertEquals("a join av1 a a join av3 =end", orderOf { orderLoopVariable(it) })
    }

    @TestAttribute
    fun inlinedPreconditionsRunOncePerIteration() {
        assertEquals("c1 c2 c3 !state", orderOf { orderCheckMessage(it) })
        assertEquals("1 2 =end", orderOf { orderCheckInIf(it, false) })
        assertEquals("c9 !state", orderOf { orderCheckInIf(it, true) })
        assertEquals("c1 1 c2 2 c3 !argument", orderOf { for (index in 1..4) { require(it.holds(index)) { "$index" }; it.add(index) }; it.pause() })
        assertEquals("n1 v1 n2 v2 n3 !argument", orderOf { for (index in 1..4) it.add(requireNotNull(it.next(index)) { "null" }); it.pause() })
        assertEquals("n1 v1 n2 v2 n3 !null", orderOf { for (index in 1..4) it.add(it.next(index)!!); it.pause() })
        assertEquals("n1 v1 n2 v2 n3 !state", orderOf { for (index in 1..4) it.add(it.next(index) ?: error("null")); it.pause() })
    }

    @TestAttribute
    fun inlineLoopHelpersKeepTheirBody() {
        assertEquals("n1 v1 n2 v2 n3 =left", orderOf { orderRepeat(it) })
        assertEquals("n0 v0 n1 v1 n2 v2 n3 =end", orderOf { orderRepeatLabel(it) })
        assertEquals("x n1 v1 yyy n3 !null", orderOf { orderFastForEach(listOf("x", "yyy", "z")) { text -> it.add(text); it.add(it.next(text.length)!!) }; it.pause() })
        assertEquals("c2 yes c3 no =end", orderOf { for (index in 2..3) it.add(orderEarly(index) { value -> it.holds(value) }); it.pause(); "end" })
        assertEquals("c2 x c3 n3 null =end", orderOf { for (index in 2..3) it.add(run { if (it.holds(index)) return@run "x"; it.next(index) }); it.pause(); "end" })
    }

    @TestAttribute
    fun operandsLeftOfAnEarlyExitRunFirst() {
        assertEquals("a n9 =left", orderOf { orderArgument(it) })
        assertEquals("box a n9 =left", orderOf { orderReceiver(it, 9) })
        assertEquals("box a n1 put b n1 put =av1bv1", orderOf { orderReceiver(it, 1) })
        assertEquals("a n9 =left", orderOf { trace -> val text = trace.mark("a") + (trace.next(9) ?: return@orderOf "left"); trace.pause(); text })
        assertEquals("a =false", orderOf { trace -> val same = trace.mark("a") == "b" && trace.next(9)!! == "c"; trace.pause(); if (same) "true" else "false" })
        assertEquals("n1 join =oldv1 new", orderOf { orderMutation(it) })
    }

    @TestAttribute
    fun suspendCallOperandsKeepTheirOrder() {
        assertEquals("a n9 =left", orderOf { orderSuspendArgument(it, 9) })
        assertEquals("a n1 join =av1", orderOf { orderSuspendArgument(it, 1) })
        assertEquals("a n9 =left", orderOf { orderImmediateArgument(it, 9) })
        assertEquals("a n1 join =av1", orderOf { orderImmediateArgument(it, 1) })
        assertEquals("box n9 =left", orderOf { orderSuspendReceiver(it, 9) })
        assertEquals("box n1 put =v1", orderOf { orderSuspendReceiver(it, 1) })
        assertEquals("a n1 join b n2 join join c n3 =third", orderOf { orderAroundSuspension(it, 1) })
        assertEquals("a n0 join b n1 join join c n2 join =av0bv1cv2", orderOf { orderAroundSuspension(it, 0) })
        assertEquals("a n2 join b n3 =second", orderOf { orderAroundSuspension(it, 2) })
        assertEquals("a n3 =first", orderOf { orderAroundSuspension(it, 3) })
    }

    @TestAttribute
    fun storesAndValueReceiversKeepTheirLocation() {
        assertEquals("i n0 n0 i n1 n1 i n2 n2 i n3 =4 2 OrderPoint(x=1, y=8)", orderOf { orderStores(it) })
        assertEquals("=1,2,1,2", orderOf { orderGeneric(it, 1, 2).joinToString(",") })
        assertEquals("=", orderOf { orderGeneric(it, 1, null).joinToString(",") })
        assertEquals("=5123", orderOf { orderValueReceiver(it, 3) })
        assertEquals("=-1", orderOf { orderValueReceiver(it, null) })
        assertEquals("n1 =2", orderOf { orderClassReference(it, 1) })
        assertEquals("n9 =-1", orderOf { orderClassReference(it, 9) })
        assertEquals("=5 6 4 in", orderOf { orderListIndex(it, "x") })
        assertEquals("n1 =5 6 5 out 6", orderOf { orderListIndex(it, "1") })
        assertEquals("n2 =none", orderOf(1) { orderListIndex(it, "2") })
        assertEquals("n1 n2 n3 n1 =52", orderOf { orderByReference(it) })
        assertEquals("n1 join aav1 n2 join av1aav1av2 n3 =av1av2az", orderOf { orderCapturedStore(it) })
    }

    @TestAttribute
    fun suspendLambdasAndProtectedRegionsFollowTheSameRule() {
        assertEquals("n1 v1 n2 v2 n3 !null", orderOf { for (index in 1..4) it.add(it.next(index)!!) })
        assertEquals("a n9 !null", orderOf { it.join(it.mark("a"), it.next(9)!!) })
        assertEquals("a n1 join av1 f a n2 join av2 f a n3 f =left", orderOf { orderInTry(it) })
        assertEquals("a n1 join av1 a n2 join av2 a n3 =left", orderOf {
            suspend fun local(offset: Int): String {
                for (index in 0..3) it.add(it.join(it.mark("a"), it.next(index + offset) ?: return "left"))
                it.pause()
                return "end"
            }
            local(1)
        })
    }
}
