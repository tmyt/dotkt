package kotlin.clr

/**
 * Selects the exact target of a projected CLR conversion operator.
 *
 * The invariant type argument distinguishes constructed targets such as
 * `List<String>` and `List<Int>`. It does not enable implicit conversions or
 * change Kotlin casts and type tests.
 */
public class ClrConversionTarget<T> internal constructor()

/** Supplies a target selector for a projected `op_Implicit`, `op_Explicit`, or `op_CheckedExplicit` call. */
public fun <T> conversionTarget(): ClrConversionTarget<T> = ClrConversionTarget()
