// Left-to-right eval-order-across-a-suspension battery (feature fixture). These lock the bir2cir SuspendColdLowering
// rule that an impure LEFT operand of `left OP g()` (where g() suspends) is spilled into an SM temp BEFORE the
// suspension, so it is observed at its lexical position, not after g()'s resume. Each old `suspend fun main` +
// stdout golden becomes one @TestAttribute method driven by the shared `dotkt.support.blockOn` cold-core harness
// (relay/g complete synchronously, so the reorder is observable purely through the interleaved side effect).
//
// Coverage preserved (old case -> method):
//   il-coevalorder  -> coEvalOrder_sideEffectBeforeSuspend   (BUG 2: `side() + g()` must observe L then G)
//   il-cofieldorder -> coFieldOrder_rawFieldReadBeforeSuspend(N4: a raw @ClrField read left of a mutating suspend)
//   il-coarrayorder -> coArrayOrder_arrayElemReadBeforeSuspend(N4-sibling: an arrayGet left of a mutating suspend)
//
// The interleaved-order case captures side effects into `suspendEvaluationSideEffectLog` (asserted positionally, strictly stronger than
// the old stdout order-diff). Top-level names are family-prefixed (`suspendEvaluationSideEffect`/`suspendEvaluationFieldOrder`/`suspendEvaluationArrayOrder`).
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import dotkt.support.blockOn
import kotlin.coroutines.*
import kotlin.coroutines.resume
import kotlin.coroutines.suspendCoroutine

// ---- il-coevalorder: `side() + g()` must evaluate the left side effect BEFORE g() runs ----------------------
val suspendEvaluationSideEffectLog = mutableListOf<String>()
fun suspendEvaluationSideEffectSide(): Int { suspendEvaluationSideEffectLog.add("L"); return 1 }
suspend fun suspendEvaluationSideEffectG(): Int { suspendEvaluationSideEffectLog.add("G"); return 2 }
suspend fun suspendEvaluationSideEffectF(): Int {
    val r = suspendEvaluationSideEffectSide() + suspendEvaluationSideEffectG()   // strict left-to-right: L then G, sum = 3
    return r
}

// ---- il-cofieldorder: a raw @ClrField read left of a mutating suspend must read the PRE-mutation value --------
// NB `ClrField` is deliberately UNPREFIXED: kotc recognizes the @ClrField opt-in by SHORT NAME to make `x` a plain
// CLR field (a raw `field` read, no getter) — exactly the shape the N4 fix targets. It is the only ClrField in this
// assembly, so there is no collision. (This is the standalone annotation the old cases/il-cofieldorder declared.)
annotation class ClrField
suspend fun suspendEvaluationFieldOrderRelay(): Int = 5             // a suspend call that completes synchronously
class SuspendEvaluationFieldOrderBox {
    @ClrField var x: Int = 10                  // plain CLR field -> a raw `field` read (no property getter)
    suspend fun bump(): Int { x = 100; return suspendEvaluationFieldOrderRelay() }   // MUTATES x, then suspends
    suspend fun compute(): Int = x + bump()    // x read LEFT of the suspending bump() -> must be 10, not 100
}

// ---- il-coarrayorder: an arrayGet left of a mutating suspend must read the PRE-mutation element ---------------
suspend fun suspendEvaluationArrayOrderRelay(): Int = 5
suspend fun suspendEvaluationArrayOrderBump(a: IntArray): Int { a[0] = 100; return suspendEvaluationArrayOrderRelay() }   // MUTATES a[0], then suspends
suspend fun suspendEvaluationArrayOrderCompute(): Int {
    val a = intArrayOf(10, 20, 30)
    return a[0] + suspendEvaluationArrayOrderBump(a)                // a[0] read LEFT of the suspending bump(a) -> must be 10, not 100
}

// ---- a cross-module data-class `copy` whose omitted fields are reconstructed from a SUSPENDING receiver -------
// kotlin.Triple comes from the stdlib, so kotc cannot read `copy`'s default value and reconstructs each omitted field
// as a read of the call's receiver. The receiver must be bound to ONE single-evaluation temp — and when a later
// argument suspends, that temp lives across the suspension, so the reconstructed read must also be stamped with the
// INSTANTIATED field type (an open positional type variable is unresolvable in the state machine's own frame:
// bir2cir spilled it into an SM field of that type and the first resume threw InvalidProgramException).
val suspendEvaluationCopyReceiverLog = mutableListOf<String>()
suspend fun suspendEvaluationCopyReceiverTriple(): Triple<Int, Int, Int> { suspendEvaluationCopyReceiverLog.add("T"); return Triple(1, 2, 3) }
suspend fun suspendEvaluationCopyReceiverArg(): Int { suspendEvaluationCopyReceiverLog.add("A"); return 9 }
suspend fun suspendEvaluationCopyReceiverOmitOnly(): String = suspendEvaluationCopyReceiverTriple().copy(second = 9).toString()
suspend fun suspendEvaluationCopyReceiverSuspendingArg(): String = suspendEvaluationCopyReceiverTriple().copy(second = suspendEvaluationCopyReceiverArg()).toString()

// ---- an operand whose DESUGAR carries no type stamp, spilled left of a suspension ---------------------------
// `h(x!!, susp())`: kotc lowers `x!!` to `{ var __nn = x; if (__nn != null) __nn else throw NPE }` — a valueBlock
// and a cond, neither stamped with a type, over a `local` read of the temp the block itself declares. The operand
// is impure, so it spills into an SM field ahead of the suspending argument, and a spill field must be TYPED.
// Until the shared node-local deriver read a cond through its LIVE branch (a `throw` arm says nothing about the
// value's type) and a `local` through the block's own `var`, nothing could type these and the whole function was
// REJECTED at compile time — an abort on frontend-accepted source. The reference `!!` answers through the block's
// `var` and the value-type `!!` through `nullableValue.elem`. An elvis and a safe call have two live arms that can
// differ in type, so kotc states the type of their `cond`; the spill field holds that type.
val suspendEvaluationUntypedOperandLog = mutableListOf<String>()
suspend fun suspendEvaluationUntypedOperandSusp(): Int { suspendEvaluationUntypedOperandLog.add("S"); return 2 }
fun suspendEvaluationUntypedOperandHs(a: String, b: Int): String = "$a/$b"
fun suspendEvaluationUntypedOperandHi(a: Int, b: Int): String = "$a/$b"
fun suspendEvaluationUntypedOperandHq(a: Int?, b: Int): String = "$a/$b"

class SuspendEvaluationUntypedOperandBox(val name: String?) { fun size(): Int = 7 }

fun suspendEvaluationUntypedOperandSideRef(): String? { suspendEvaluationUntypedOperandLog.add("L"); return "v" }
fun suspendEvaluationUntypedOperandSideVal(): Int? { suspendEvaluationUntypedOperandLog.add("L"); return 7 }
fun suspendEvaluationUntypedOperandSideBox(): SuspendEvaluationUntypedOperandBox { suspendEvaluationUntypedOperandLog.add("L"); return SuspendEvaluationUntypedOperandBox("n") }

suspend fun suspendEvaluationUntypedOperandRefBang(): String = suspendEvaluationUntypedOperandHs(suspendEvaluationUntypedOperandSideRef()!!, suspendEvaluationUntypedOperandSusp())
suspend fun suspendEvaluationUntypedOperandValueBang(): String = suspendEvaluationUntypedOperandHi(suspendEvaluationUntypedOperandSideVal()!!, suspendEvaluationUntypedOperandSusp())
suspend fun suspendEvaluationUntypedOperandFieldBang(): String = suspendEvaluationUntypedOperandHs(suspendEvaluationUntypedOperandSideBox().name!!, suspendEvaluationUntypedOperandSusp())
suspend fun suspendEvaluationUntypedOperandElvis(): String = suspendEvaluationUntypedOperandHi(suspendEvaluationUntypedOperandSideVal() ?: 0, suspendEvaluationUntypedOperandSusp())
suspend fun suspendEvaluationUntypedOperandSafeCall(b: SuspendEvaluationUntypedOperandBox?): String = suspendEvaluationUntypedOperandHq(b?.size(), suspendEvaluationUntypedOperandSusp())

// ---- mixed-width arithmetic spilled left of a suspension ---------------------------------------------------
// `Int + Long` is a Long although its receiver is an Int: the spill field must hold the declared result.
suspend fun suspendEvaluationMixedWidthRelay(): Long = 1L
fun suspendEvaluationMixedWidthPair(a: Long, b: Long): String = "$a/$b"
suspend fun suspendEvaluationMixedWidthArgument(a: Int, b: Long): String = suspendEvaluationMixedWidthPair(a + b, suspendEvaluationMixedWidthRelay())
suspend fun suspendEvaluationMixedWidthComparison(a: Int, b: Long): Boolean = a + b > suspendEvaluationMixedWidthRelay()
fun suspendEvaluationMixedWidthUnsignedPair(a: ULong, b: Long): String = "$a/$b"
suspend fun suspendEvaluationMixedWidthUnsigned(a: UInt, b: ULong): String = suspendEvaluationMixedWidthUnsignedPair(a + b, suspendEvaluationMixedWidthRelay())
suspend fun suspendEvaluationMixedWidthNarrow(a: Byte, b: Short, c: Char): String =
    "${a + suspendEvaluationMixedWidthRelay()}/${b + suspendEvaluationMixedWidthRelay()}/${c + suspendEvaluationMixedWidthRelay().toInt()}"

// ---- a conditional whose two arms differ in type, held in a spill field while the coroutine is suspended ------
private var suspendEvaluationJoinedOperandResume: Continuation<Int>? = null
private suspend fun suspendEvaluationJoinedOperandSusp(): Int = suspendCoroutine { suspendEvaluationJoinedOperandResume = it }
private fun <T> suspendEvaluationJoinedOperandDrive(block: suspend () -> T): T {
    val results = mutableListOf<Result<T>>()
    block.startCoroutine(Continuation(EmptyCoroutineContext) { results.add(it) })
    assertEquals(0, results.size)              // really suspended, not completed synchronously
    suspendEvaluationJoinedOperandResume!!.resume(2)
    return results.single().getOrThrow()
}
fun suspendEvaluationJoinedOperandHa(a: Any?, b: Int): String = "$a/$b"
suspend fun suspendEvaluationJoinedOperandElvis(a: Int?, b: Long): String = suspendEvaluationJoinedOperandHa(a ?: b, suspendEvaluationJoinedOperandSusp())
suspend fun suspendEvaluationJoinedOperandElvisText(a: Int?): String = suspendEvaluationJoinedOperandHa(a ?: "none", suspendEvaluationJoinedOperandSusp())
suspend fun suspendEvaluationJoinedOperandSafeCall(m: Map<String, Long>?): String = suspendEvaluationJoinedOperandHa(m?.get("a"), suspendEvaluationJoinedOperandSusp())
suspend fun suspendEvaluationJoinedOperandInlined(m: Map<String, Long>?): Long? = run {
    suspendEvaluationJoinedOperandSusp()
    m?.get("a")
}

// ---- a companion/object singleton receiver evaluated before a suspending argument ------------------------
// External companion values have already been replaced with their physical `$INSTANCE` field read when the
// suspend operand planner binds the receiver. That compiler-authored read must carry the carrier's exact static
// type: unlike a same-module field, its declaration is absent from the planner's field index. The local controls
// separately pin the ordinary-object producer and every companion carrier representation: nested, generic-owner
// hoisted, and value-class-owner.
suspend fun suspendEvaluationCompanionOperandOne(): Int = 1
suspend fun suspendEvaluationCompanionOperandText(): String = "a+b"

object SuspendEvaluationCompanionOperandObject {
    fun accept(value: Int): Int = value
}

class SuspendEvaluationCompanionOperandClass {
    companion object {
        fun accept(value: Int): Int = value
    }
}

class SuspendEvaluationCompanionOperandGeneric<T> {
    companion object {
        fun accept(value: Int): Int = value
    }
}

@JvmInline
value class SuspendEvaluationCompanionOperandValue(val value: Int) {
    companion object {
        fun accept(value: Int): Int = value
    }
}

suspend fun suspendEvaluationExternalResultCompanion(): Int =
    Result.success(suspendEvaluationCompanionOperandOne()).getOrThrow()
suspend fun suspendEvaluationExternalClassCompanion(): Boolean =
    Regex.fromLiteral(suspendEvaluationCompanionOperandText()).matches("a+b")
fun suspendEvaluationCompanionAccessorUse(companion: Any, value: Int): Int =
    if (companion === Result.Companion) value else -1
suspend fun suspendEvaluationExternalCompanionAccessor(): Int =
    suspendEvaluationCompanionAccessorUse(Result.Companion, suspendEvaluationCompanionOperandOne())
suspend fun suspendEvaluationLocalObjectCompanion(): Int =
    SuspendEvaluationCompanionOperandObject.accept(suspendEvaluationCompanionOperandOne())
suspend fun suspendEvaluationLocalClassCompanion(): Int =
    SuspendEvaluationCompanionOperandClass.accept(suspendEvaluationCompanionOperandOne())
suspend fun suspendEvaluationLocalHoistedCompanion(): Int =
    SuspendEvaluationCompanionOperandGeneric.accept(suspendEvaluationCompanionOperandOne())
suspend fun suspendEvaluationLocalValueClassCompanion(): Int =
    SuspendEvaluationCompanionOperandValue.accept(suspendEvaluationCompanionOperandOne())

// ---- a nullable enum operand is read at its place, before a later suspension ---------------------------------
private enum class SuspendEvaluationLevel { LOW, MIDDLE, HIGH }
private suspend fun suspendEvaluationRank(level: SuspendEvaluationLevel?): Int = suspendCoroutine { it.resume(level!!.ordinal) }
private suspend fun suspendEvaluationNullableOrdinal(level: SuspendEvaluationLevel?): Int {
    val before = level!!.ordinal * 10 + suspendEvaluationRank(level)
    return level!!.ordinal * 100 + before
}

class SuspendEvaluationOrderTests {
    @TestAttribute
    fun nullableEnumOrdinalAcrossSuspension() {
        assertEquals(222, blockOn { suspendEvaluationNullableOrdinal(SuspendEvaluationLevel.HIGH) })
        assertEquals(0, blockOn { suspendEvaluationNullableOrdinal(SuspendEvaluationLevel.LOW) })
    }

    @TestAttribute
    fun sideEffectBeforeSuspend() {
        suspendEvaluationSideEffectLog.clear()
        val v = blockOn { suspendEvaluationSideEffectF() }
        assertEquals(3, v)                  // 3
        assertEquals(2, suspendEvaluationSideEffectLog.size)
        assertEquals("L", suspendEvaluationSideEffectLog[0])     // former golden line 1
        assertEquals("G", suspendEvaluationSideEffectLog[1])     // former golden line 2
    }

    @TestAttribute
    fun rawFieldReadBeforeSuspend() {
        val b = SuspendEvaluationFieldOrderBox()
        assertEquals(15, blockOn { b.compute() })   // 10 + 5 = 15 (a miscompile prints 105)
        assertEquals(100, b.x)                       // bump() did run and mutate the field
    }

    @TestAttribute
    fun arrayElemReadBeforeSuspend() {
        assertEquals(15, blockOn { suspendEvaluationArrayOrderCompute() })   // 10 + 5 = 15 (a miscompile prints 105)
    }

    @TestAttribute
    fun mixedWidthOperandBeforeSuspend() {
        assertEquals("4294967297/1", blockOn { suspendEvaluationMixedWidthArgument(1, 4294967296L) }) // an Int spill keeps only 1
        assertEquals(true, blockOn { suspendEvaluationMixedWidthComparison(1, 4294967296L) })
        assertEquals("4294967296/1", blockOn { suspendEvaluationMixedWidthUnsigned(1u, 4294967295uL) }) // a UInt spill keeps only 0
        assertEquals("-127/-32767/b", blockOn { suspendEvaluationMixedWidthNarrow(-128, -32768, 'a') })
    }

    // A cross-module data-class `copy` with an omitted field, on a SUSPENDING receiver.
    @TestAttribute
    fun crossModuleCopyReceiverSuspends() {
        suspendEvaluationCopyReceiverLog.clear()
        assertEquals("(1, 9, 3)", blockOn { suspendEvaluationCopyReceiverOmitOnly() })
        assertEquals(1, suspendEvaluationCopyReceiverLog.size)                 // the suspending receiver ran ONCE (was 3)
        assertEquals("T", suspendEvaluationCopyReceiverLog[0])

        // The provided argument suspends too, so the receiver temp must survive that suspension.
        suspendEvaluationCopyReceiverLog.clear()
        assertEquals("(1, 9, 3)", blockOn { suspendEvaluationCopyReceiverSuspendingArg() })
        assertEquals(2, suspendEvaluationCopyReceiverLog.size)
        assertEquals("T", suspendEvaluationCopyReceiverLog[0])                 // receiver first
        assertEquals("A", suspendEvaluationCopyReceiverLog[1])                 // then the argument (was "T","T","A","T")
    }

    // Each of these was a COMPILE ABORT ("the operand ... carries no static type") before the desugars' own type
    // slots were read; the assertions additionally pin the left-to-right order the spill exists to preserve.
    @TestAttribute
    fun notNullAssertedReferenceBeforeSuspension() {
        suspendEvaluationUntypedOperandLog.clear()
        assertEquals("v/2", blockOn { suspendEvaluationUntypedOperandRefBang() })
        assertEquals(2, suspendEvaluationUntypedOperandLog.size)
        assertEquals("L", suspendEvaluationUntypedOperandLog[0])                 // the `!!` operand ran BEFORE the suspending argument
        assertEquals("S", suspendEvaluationUntypedOperandLog[1])
    }

    @TestAttribute
    fun notNullAssertedValueTypeBeforeSuspension() {
        suspendEvaluationUntypedOperandLog.clear()
        assertEquals("7/2", blockOn { suspendEvaluationUntypedOperandValueBang() })   // `Nullable<Int>.Value`, not a boxed slot
        assertEquals(2, suspendEvaluationUntypedOperandLog.size)
        assertEquals("L", suspendEvaluationUntypedOperandLog[0])
    }

    @TestAttribute
    fun notNullAssertedFieldReadBeforeSuspension() {
        suspendEvaluationUntypedOperandLog.clear()
        assertEquals("n/2", blockOn { suspendEvaluationUntypedOperandFieldBang() })
        assertEquals(2, suspendEvaluationUntypedOperandLog.size)
        assertEquals("L", suspendEvaluationUntypedOperandLog[0])
    }

    @TestAttribute
    fun elvisOperandBeforeSuspension() {
        suspendEvaluationUntypedOperandLog.clear()
        assertEquals("7/2", blockOn { suspendEvaluationUntypedOperandElvis() })
        assertEquals(2, suspendEvaluationUntypedOperandLog.size)
        assertEquals("L", suspendEvaluationUntypedOperandLog[0])
    }

    @TestAttribute
    fun safeCallOperandBeforeSuspension() {
        // A bare-local receiver, so the safe call is a `cond` with no value block around it.
        assertEquals("7/2", blockOn { suspendEvaluationUntypedOperandSafeCall(SuspendEvaluationUntypedOperandBox("q")) })
        assertEquals("null/2", blockOn { suspendEvaluationUntypedOperandSafeCall(null) })
    }

    @TestAttribute
    fun joinOfDifferentTypesBeforeSuspension() {
        assertEquals("1/2", suspendEvaluationJoinedOperandDrive { suspendEvaluationJoinedOperandElvis(1, 4294967296L) })
        assertEquals("4294967296/2", suspendEvaluationJoinedOperandDrive { suspendEvaluationJoinedOperandElvis(null, 4294967296L) })
        assertEquals("1/2", suspendEvaluationJoinedOperandDrive { suspendEvaluationJoinedOperandElvisText(1) })
        assertEquals("none/2", suspendEvaluationJoinedOperandDrive { suspendEvaluationJoinedOperandElvisText(null) })
        assertEquals("4294967301/2", suspendEvaluationJoinedOperandDrive { suspendEvaluationJoinedOperandSafeCall(mapOf("a" to 4294967301L)) })
        assertEquals("null/2", suspendEvaluationJoinedOperandDrive { suspendEvaluationJoinedOperandSafeCall(null) })
        assertEquals(4294967301L, suspendEvaluationJoinedOperandDrive { suspendEvaluationJoinedOperandInlined(mapOf("a" to 4294967301L)) })
        assertEquals(null, suspendEvaluationJoinedOperandDrive { suspendEvaluationJoinedOperandInlined(null) })
    }

    @TestAttribute
    fun companionSingletonBeforeSuspension() {
        assertEquals(1, blockOn { suspendEvaluationExternalResultCompanion() })
        assertEquals(true, blockOn { suspendEvaluationExternalClassCompanion() })
        assertEquals(1, blockOn { suspendEvaluationExternalCompanionAccessor() })
        assertEquals(1, blockOn { suspendEvaluationLocalObjectCompanion() })
        assertEquals(1, blockOn { suspendEvaluationLocalClassCompanion() })
        assertEquals(1, blockOn { suspendEvaluationLocalHoistedCompanion() })
        assertEquals(1, blockOn { suspendEvaluationLocalValueClassCompanion() })
    }
}
