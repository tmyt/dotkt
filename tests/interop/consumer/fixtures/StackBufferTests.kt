import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import StackBufferInterop.SpanOperations
import System.Threading.Tasks.Task
import dotkt.support.blockOn
import kotlin.clr.Span
import kotlin.clr.stackBuffer

private var stackOperandTrace = ""
private fun stackOperand(value: Int): Int { stackOperandTrace += "$value "; return value }
private fun stackOperandSum(first: Int, second: Int, third: Int): Int = first * 10000 + second * 100 + third
private fun stackOperandSpan(span: Span<Int>, value: Int): Int = SpanOperations.Sum(span) * value
private class StackOperandReceiver(var total: Int) {
    fun add(value: Int): StackOperandReceiver { total = total * 100 + value; return this }
}

// `localloc` needs an empty evaluation stack, so the operands and receivers to its left are stored first.
private fun stackOperandsOrdinary(value: Int?): Int {
    val plain = stackOperandSum(stackOperand(1), stackBuffer<Int, Int>(1) { it[0] = stackOperand(2); it[0] }, stackOperand(3))
    val early = StackOperandReceiver(stackOperand(4)).add(stackBuffer<Int, Int>(1) {
        it[0] = value ?: throw IllegalStateException("empty")
        it[0]
    }).total
    val spans = stackBuffer<Int, Int>(1) { it[0] = 5; stackOperandSpan(it.asSpan(), stackBuffer<Int, Int>(1) { inner -> inner[0] = 4; inner[0] }) }
    var looped = 0
    for (index in 1..2) looped += stackOperandSum(0, index, stackBuffer<Int, Int>(1) { it[0] = value!!; it[0] })
    return plain + early * 1000000 + looped + spans * 1000
}

private suspend fun stackOperandsSuspend(value: Int?): Int {
    Task.Delay(1).await()
    val plain = stackOperandSum(stackOperand(1), stackBuffer<Int, Int>(1) { it[0] = stackOperand(2); it[0] }, stackOperand(3))
    val early = StackOperandReceiver(stackOperand(4)).add(stackBuffer<Int, Int>(1) {
        it[0] = value ?: throw IllegalStateException("empty")
        it[0]
    }).total
    val spans = stackBuffer<Int, Int>(1) { it[0] = 5; stackOperandSpan(it.asSpan(), stackBuffer<Int, Int>(1) { inner -> inner[0] = 4; inner[0] }) }
    var looped = 0
    for (index in 1..2) looped += stackOperandSum(0, index, stackBuffer<Int, Int>(1) { it[0] = value!!; it[0] })
    Task.Delay(1).await()
    return plain + early * 1000000 + looped + spans * 1000
}

private fun stackOperandOutcome(call: () -> Int): String {
    stackOperandTrace = ""
    val outcome = try { call().toString() } catch (error: IllegalStateException) { error.message }
    return stackOperandTrace + outcome
}

class StackBufferTests {
    @TestAttribute
    fun stackAllocationAndSpanInterop() {
        val last = stackBuffer<Int, Int>(5) { buffer ->
            buffer[0] = 1
            for (i in 1 until buffer.size) buffer[i] = buffer[i - 1] * 2
            buffer[buffer.size - 1]
        }
        assertEquals(16, last)

        val updated = stackBuffer<Int, Int>(1) { buffer ->
            var index = 0
            buffer[0] = 1
            buffer[index++] += 2
            check(index == 1)
            buffer[0]
        }
        assertEquals(3, updated)

        val total = stackBuffer<Int, Int>(4) { buffer ->
            for (i in 0 until buffer.size) buffer[i] = (i + 1) * (i + 1)
            var sum = 0
            for (i in 0 until buffer.size) sum += buffer[i]
            sum
        }
        assertEquals(30, total)
        val bounds = try {
            stackBuffer<Int, Int>(2) { buffer -> buffer[9] = 1; 0 }
        } catch (e: Exception) {
            -1
        }
        assertEquals(-1, bounds)

        val spanSum = stackBuffer<Int, Int>(4) { buffer ->
            for (i in 0 until buffer.size) buffer[i] = i + 1
            SpanOperations.Sum(buffer.asSpan())
        }
        assertEquals(10, spanSum)

        val filled = stackBuffer<Int, Int>(3) { buffer ->
            SpanOperations.Fill(buffer.asSpan(), 7)
            buffer[0] + buffer[1] + buffer[2]
        }
        assertEquals(21, filled)

        // #86 — a NULLABLE VALUE element. `Span<T>` is a reified generic, so a `Span<Int?>` slot would erase its
        // argument; the stack-buffer path never declares one. `stackBuffer` is inline, so what is emitted is a
        // `localloc` plus a stack pointer whose element token is a SLOT position — the same position a `ref`
        // referent holds in the rule — and `Nullable<int32>` is an unmanaged struct a `localloc` can hold. The
        // token and the allocation therefore agree by construction, which is why the stack node kinds are
        // deliberately absent from the argument-element set. Driven here so a later change that starts declaring a
        // real `Span<T>` slot on this path cannot pass silently.
        val nullableElem = stackBuffer<Int?, Int>(2) { buffer ->
            buffer[0] = 5
            buffer[1] = null
            (buffer[0] ?: 0) + (buffer[1] ?: 100)
        }
        assertEquals(105, nullableElem)
    }

    @TestAttribute
    fun stackAllocationFollowsTheOperandsToItsLeft() {
        assertEquals("1 2 3 4 441030585", stackOperandOutcome { stackOperandsOrdinary(41) })
        assertEquals("1 2 3 4 empty", stackOperandOutcome { stackOperandsOrdinary(null) })
        assertEquals("1 2 3 4 441030585", stackOperandOutcome { blockOn { stackOperandsSuspend(41) } })
        assertEquals("1 2 3 4 empty", stackOperandOutcome { blockOn { stackOperandsSuspend(null) } })
    }
}
