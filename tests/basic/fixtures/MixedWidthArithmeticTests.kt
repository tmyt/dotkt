// Mixed-width arithmetic used directly as an operand. `Int + Long` is a Long even though its receiver is an Int, so
// every consumer of the unnamed result must see the operator's declared result type, not the receiver's.
//
// Operands are parameters: constants would fold, and a `val` would give the result a declared type of its own.
// Top-level helpers are `mixedWidth`-prefixed (assembly-wide collision rule).
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import NUnit.Framework.Legacy.ClassicAssert.IsTrue as assertTrue
import NUnit.Framework.Legacy.ClassicAssert.IsFalse as assertFalse

// One digit per operator, in the order > >= < <= == !=, first with the sum on the left, then on the right.
private fun mixedWidthBits(vararg results: Boolean): String = results.joinToString("") { if (it) "1" else "0" }

private fun mixedWidthIntLong(a: Int, b: Long, c: Long): String = mixedWidthBits(
    a + b > c, a + b >= c, a + b < c, a + b <= c, a + b == c, a + b != c,
    c > a + b, c >= a + b, c < a + b, c <= a + b, c == a + b, c != a + b)
private fun mixedWidthIntDouble(a: Int, b: Double, c: Double): String = mixedWidthBits(
    a * b > c, a * b >= c, a * b < c, a * b <= c, a * b == c, a * b != c,
    c > a * b, c >= a * b, c < a * b, c <= a * b, c == a * b, c != a * b)
private fun mixedWidthFloatDouble(a: Float, b: Double, c: Double): String = mixedWidthBits(
    a * b > c, a * b >= c, a * b < c, a * b <= c, a * b == c, a * b != c,
    c > a * b, c >= a * b, c < a * b, c <= a * b, c == a * b, c != a * b)
private fun mixedWidthLongFloat(a: Long, b: Float, c: Float): String = mixedWidthBits(
    a * b > c, a * b >= c, a * b < c, a * b <= c, a * b == c, a * b != c,
    c > a * b, c >= a * b, c < a * b, c <= a * b, c == a * b, c != a * b)

private fun mixedWidthMinus(a: Int, b: Long, c: Long): Boolean = a - b == c
private fun mixedWidthDiv(a: Int, b: Double, c: Double): Boolean = a / b == c
private fun mixedWidthRem(a: Int, b: Long, c: Long): Boolean = a % b == c
private fun mixedWidthNarrowOther(a: Int, b: Long, c: Int): Boolean = a + b > c

private fun mixedWidthWhen(a: Int, b: Long): String = when { a + b > 4L -> "big"; else -> "small" }
private fun mixedWidthConditional(x: Boolean, a: Int, b: Long, c: Long): Boolean = (if (x) a + b else c) > 4L
private fun mixedWidthNegated(a: Int, b: Long): Boolean = -(a + b) < 0L
private fun mixedWidthShifted(a: Int, b: Long): Boolean = (a + b) shl 1 > 9L
private fun mixedWidthMasked(a: Int, b: Long): Boolean = (a + b) and 7L == 5L
private fun mixedWidthSmartCast(a: Int?, b: Long): Boolean = a != null && a + b > 4L
private fun mixedWidthNullable(a: Int, b: Double, c: Double?): Boolean = a * b == c
private fun mixedWidthBoxed(a: Int, b: Double): Any = a * b

class MixedWidthArithmeticTests {
    @TestAttribute
    fun comparesInTheResultType() {
        assertEquals("010110010110", mixedWidthIntLong(2, 3L, 5L))
        assertEquals("110001001101", mixedWidthIntLong(2, 4L, 5L))
        assertEquals("001101110001", mixedWidthIntLong(2, 2L, 5L))
        assertEquals("010110010110", mixedWidthIntDouble(2, 2.5, 5.0))
        assertEquals("110001001101", mixedWidthIntDouble(3, 2.5, 5.0))
        assertEquals("010110010110", mixedWidthFloatDouble(2f, 2.5, 5.0))
        assertEquals("010110010110", mixedWidthLongFloat(2L, 2.5f, 5f))
    }

    @TestAttribute
    fun otherOperators() {
        assertTrue(mixedWidthMinus(2, 5L, -3L))
        assertTrue(mixedWidthDiv(5, 2.0, 2.5))
        assertTrue(mixedWidthRem(-11, 6L, -5L))
    }

    @TestAttribute
    fun keepsRangeAndPrecision() {
        assertTrue(mixedWidthNarrowOther(1, Int.MAX_VALUE.toLong(), Int.MAX_VALUE))
        assertFalse(mixedWidthNarrowOther(-1, Int.MIN_VALUE.toLong(), Int.MIN_VALUE))
        assertEquals("010110010110", mixedWidthIntLong(1, Long.MAX_VALUE, Long.MIN_VALUE)) // Long wraps
        assertEquals("010110010110", mixedWidthLongFloat(16777217L, 1f, 16777216f))         // rounds to Float
        assertEquals("110001001101", mixedWidthFloatDouble(0.1f, 1.0, 0.1))                 // 0.1f is above 0.1
    }

    @TestAttribute
    fun ieeeComparison() {
        assertEquals("000001000001", mixedWidthIntDouble(1, Double.NaN, 0.0))
        assertEquals("000001000001", mixedWidthIntDouble(1, Double.NaN, Double.NaN))
        assertEquals("010110010110", mixedWidthIntDouble(0, -1.0, 0.0)) // -0.0 equals 0.0
        // As `Any`, equality is the total order: NaN equals itself and -0.0 differs from 0.0.
        assertTrue(mixedWidthBoxed(1, Double.NaN) == (Double.NaN as Any))
        assertFalse(mixedWidthBoxed(0, -1.0) == (0.0 as Any))
    }

    @TestAttribute
    fun throughOtherExpressions() {
        assertEquals("big", mixedWidthWhen(2, 3L))
        assertTrue(mixedWidthConditional(true, 2, 4294967296L, 0L))
        assertTrue(mixedWidthNegated(2, 3L))
        assertTrue(mixedWidthShifted(2, 3L))
        assertTrue(mixedWidthMasked(2, 3L))
        assertTrue(mixedWidthSmartCast(2, 3L))
        assertTrue(mixedWidthNullable(2, 2.5, 5.0))
        assertFalse(mixedWidthNullable(2, 2.5, null))
    }
}
