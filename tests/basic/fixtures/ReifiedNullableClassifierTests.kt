import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert
import System.TimeSpan
import System.InvalidCastException
import System.Threading.ThreadLocal

private inline fun <reified T> nullableClassifierMatches(value: Any?): Boolean = value is T
private inline fun <reified T> nullableClassifierForward(value: Any?): Boolean = nullableClassifierMatches<T>(value)
private inline fun <reified T> nullableClassifierAddNull(value: Any?): Boolean = nullableClassifierMatches<T?>(value)
private inline fun <reified T : Any> nullableClassifierKind(value: T?): String = when (T::class) {
    Int::class -> "Int"
    String::class -> "String"
    else -> "other"
}
private inline fun <reified T> nullableClassifierInferredNonNull(value: T): String = nullableClassifierKind(value)
private inline fun <reified T> nullableClassifierForwardNonNull(witness: T & Any): String =
    nullableClassifierInferredNonNull(witness)
private inline fun <reified T : Any> nullableClassifierSpliced(witness: T?, next: () -> Any?): Boolean =
    nullableClassifierMatches<T?>(next())
private inline fun <reified T> nullableClassifierRestoreNull(witness: T, next: () -> Any?): Boolean =
    nullableClassifierSpliced(witness, next)
private inline fun <reified T : Any> nullableClassifierNonNull(witness: T?, value: Any?): Boolean =
    nullableClassifierMatches<T>(value)
private inline fun <reified T> nullableClassifierSplicedNonNull(witness: T, next: () -> Any?): Boolean =
    nullableClassifierNonNull(witness, next())
private inline fun <reified T> nullableClassifierPlatform(local: ThreadLocal<T>): Boolean =
    nullableClassifierSplicedNonNull(local.Value) { null }
private inline fun <reified T> nullableClassifierLiteral() = T::class
private inline fun <reified T : Any> nullableClassifierArray(witness: T?, expected: Any, nullable: Any): Boolean {
    val allocated = arrayOf(witness!!)
    return allocated::class == expected::class && nullableClassifierLiteral<Array<T>>() == expected::class &&
        nullableClassifierMatches<Array<T>>(allocated) && nullableClassifierMatches<Array<T>>(expected) &&
        !nullableClassifierMatches<Array<T>>(nullable) &&
        nullableClassifierSpliced(allocated) { expected } && !nullableClassifierSpliced(allocated) { nullable }
}
private inline fun <reified T> nullableClassifierArrayRoles(witness: T, expected: Any): Boolean {
    val ordinary = arrayOf(witness)
    val nullable = arrayOf<T?>(witness, null)
    return nullableClassifierMatches<Array<T>>(ordinary) && nullableClassifierMatches<Array<T?>>(nullable) &&
        nullableClassifierArray(witness, expected, nullable)
}
private inline fun <reified T> nullableClassifierSafeCast(value: Any?): T? = value as? T
private inline fun <reified T> nullableClassifierCast(value: Any?): T = value as T
private inline fun <reified T> nullableClassifierNullableCast(value: Any?): T? = value as T?
private fun nullableClassifierNativeNullException(value: Any): Boolean = value is System.NullReferenceException
private fun nullableClassifierDirectList(value: Any?): List<*> = value as List<*>
private fun nullableClassifierDirectMap(value: Any?): Map<*, *> = value as Map<*, *>
private inline fun <reified T> nullableClassifierRejectsNull(): Boolean = try {
    nullableClassifierCast<T>(null)
    false
} catch (failure: NullPointerException) {
    nullableClassifierNativeNullException(failure)
}
private inline fun <reified T> nullableClassifierDelegate(): (Any?) -> Boolean = { it is T }
private inline fun <reified T, reified U> nestedClassifierDelegate(): (Any?) -> (() -> Pair<Boolean, Boolean>) =
    { value -> { (value is T) to (value is U) } }
private inline fun <reified T, reified U> nestedClassifierPermuted(seed: Any?): (Any?) -> (() -> (() -> Boolean)) =
    { value ->
        val outer = seed is U
        { { outer && value is T } }
    }
private fun <T> nestedDefaultResult(): Int = 37
private fun <T, U> nestedDefaultSwap(again: Boolean, action: () -> (() -> Int) = { { nestedDefaultResult<T>() } }): Int =
    if (again) nestedDefaultSwap<U, T>(false) else action()()
private inline fun <reified T> nullableClassifierEffectMatches(noinline next: () -> Any?): Boolean = next() is T
private inline fun <reified T> nullableClassifierEffectSafeCast(noinline next: () -> Any?): T? = next() as? T
private inline fun <reified T> nullableClassifierEffectCast(noinline next: () -> Any?): T = next() as T
private enum class NullableClassifierEnum { Entry }
private class NullableClassifierBox<T>(val value: T)

class ReifiedNullableClassifierTests {
    @TestAttribute
    fun nullableIntegerChecksItsClassifierInsteadOfItsObjectStorage() {
        ClassicAssert.IsTrue(nullableClassifierMatches<Int?>(null))
        ClassicAssert.IsTrue(nullableClassifierMatches<Int?>(42))
        ClassicAssert.IsFalse(nullableClassifierMatches<Int?>("not an integer"))
        ClassicAssert.IsFalse(nullableClassifierMatches<Int?>(Any()))
        ClassicAssert.IsFalse(nullableClassifierMatches<Int?>(42L))
        ClassicAssert.IsFalse(nullableClassifierMatches<Int>(null))
        ClassicAssert.IsTrue(nullableClassifierMatches<Int>(42))
    }

    @TestAttribute
    fun nullableClassifierIsGeneralAcrossValueTypes() {
        ClassicAssert.IsTrue(nullableClassifierMatches<Boolean?>(true))
        ClassicAssert.IsTrue(nullableClassifierMatches<Boolean?>(null))
        ClassicAssert.IsFalse(nullableClassifierMatches<Boolean?>(42))
        ClassicAssert.IsTrue(nullableClassifierMatches<Long?>(42L))
        ClassicAssert.IsFalse(nullableClassifierMatches<Long?>(42))
        ClassicAssert.IsTrue(nullableClassifierMatches<Double?>(1.5))
        ClassicAssert.IsFalse(nullableClassifierMatches<Double?>("1.5"))
        ClassicAssert.IsTrue(nullableClassifierMatches<NullableClassifierEnum?>(NullableClassifierEnum.Entry))
        ClassicAssert.IsTrue(nullableClassifierMatches<NullableClassifierEnum?>(null))
        ClassicAssert.IsFalse(nullableClassifierMatches<NullableClassifierEnum?>(Any()))
        ClassicAssert.IsTrue(nullableClassifierMatches<TimeSpan?>(TimeSpan(0, 0, 5)))
        ClassicAssert.IsTrue(nullableClassifierMatches<TimeSpan?>(null))
        ClassicAssert.IsFalse(nullableClassifierMatches<TimeSpan?>(42))
        ClassicAssert.IsTrue(nullableClassifierMatches<NullableClassifierBox<Int>?>(NullableClassifierBox(42)))
        ClassicAssert.IsFalse(nullableClassifierMatches<NullableClassifierBox<Int>?>(Any()))
        ClassicAssert.IsTrue(nullableClassifierMatches<String?>("ok"))
        ClassicAssert.IsFalse(nullableClassifierMatches<String?>(42))
        ClassicAssert.IsTrue(nullableClassifierMatches<Any?>("ok"))
        ClassicAssert.IsTrue(nullableClassifierMatches<Any?>(42))
        val unrelated: Any = Any()
        ClassicAssert.IsFalse(unrelated is Comparable<*>)
        ClassicAssert.IsFalse(nullableClassifierMatches<Comparable<Int>>(unrelated))
        ClassicAssert.IsFalse(nullableClassifierForward<Comparable<Int>>(unrelated))
        ClassicAssert.IsFalse(nullableClassifierDelegate<Comparable<Int>>()(unrelated))
        ClassicAssert.IsTrue(nullableClassifierMatches<Comparable<Int>>(42))
        ClassicAssert.IsTrue(nullableClassifierForward<Comparable<Int>>("ok"))
        ClassicAssert.IsTrue(nullableClassifierDelegate<Comparable<Int>>()(42))
        ClassicAssert.IsFalse(nullableClassifierMatches<Comparable<Int>>(null))
        ClassicAssert.IsTrue(nullableClassifierMatches<Comparable<Int>?>(null))
    }

    @TestAttribute
    fun forwardedAndLiftedChecksRetainNullableClassifiers() {
        ClassicAssert.IsTrue(nullableClassifierForward<Int?>(null))
        ClassicAssert.IsTrue(nullableClassifierForward<Int?>(42))
        ClassicAssert.IsFalse(nullableClassifierForward<Int?>("wrong"))
        ClassicAssert.IsTrue(nullableClassifierAddNull<Int>(null))
        ClassicAssert.IsTrue(nullableClassifierAddNull<Int>(42))
        ClassicAssert.IsFalse(nullableClassifierAddNull<Int>("wrong"))
        ClassicAssert.AreEqual("Int", nullableClassifierInferredNonNull<Int?>(42))
        ClassicAssert.AreEqual("String", nullableClassifierInferredNonNull<String?>("text"))
        ClassicAssert.AreEqual("Int", nullableClassifierForwardNonNull<Int?>(42))
        ClassicAssert.IsTrue(nullableClassifierRestoreNull<Int?>(42) { null })
        ClassicAssert.IsFalse(nullableClassifierRestoreNull<Int?>(42) { "wrong" })
        val platform = ThreadLocal<String?>()
        platform.Value = "text"
        ClassicAssert.IsFalse(nullableClassifierPlatform(platform))
        val check = nullableClassifierDelegate<Int?>()
        ClassicAssert.IsTrue(check(null))
        ClassicAssert.IsTrue(check(42))
        ClassicAssert.IsFalse(check("wrong"))
        ClassicAssert.IsFalse(check(Any()))
        val nested = nestedClassifierDelegate<Int?, String>()
        ClassicAssert.AreEqual(true to false, nested(null)())
        ClassicAssert.AreEqual(false to true, nested("text")())
        ClassicAssert.AreEqual(false to false, nested(42L)())
        val permuted = nestedClassifierPermuted<Int?, String>("seed")
        ClassicAssert.IsTrue(permuted(null)()())
        ClassicAssert.IsFalse(permuted("wrong")()())
        ClassicAssert.AreEqual(37, nestedDefaultSwap<Int, String>(true))
    }

    @TestAttribute
    fun qualifiedArraysUseTheirNonNullElementRepresentation() {
        val expected = arrayOf(42)
        ClassicAssert.IsTrue(nullableClassifierArrayRoles<Int?>(42, expected))
        ClassicAssert.IsTrue(nullableClassifierArrayRoles<Int>(42, expected))
    }

    @TestAttribute
    fun checkedCastsUseTheSameClassifierAsMembership() {
        ClassicAssert.IsNull(nullableClassifierSafeCast<Int?>("wrong"))
        ClassicAssert.IsNull(nullableClassifierSafeCast<Int?>(Any()))
        ClassicAssert.IsNull(nullableClassifierSafeCast<Int?>(null))
        ClassicAssert.AreEqual(42, nullableClassifierSafeCast<Int?>(42))
        ClassicAssert.IsNull(nullableClassifierSafeCast<Int>("wrong"))
        ClassicAssert.IsNull(nullableClassifierSafeCast<Int>(null))
        ClassicAssert.AreEqual(42, nullableClassifierSafeCast<Int>(42))
        ClassicAssert.IsNull(nullableClassifierCast<Int?>(null))
        ClassicAssert.AreEqual(42, nullableClassifierCast<Int?>(42))
        var rejected = false
        try { nullableClassifierCast<Int?>("wrong") } catch (_: InvalidCastException) { rejected = true }
        ClassicAssert.IsTrue(rejected)
        var stringNullRejected = false
        try { nullableClassifierCast<String>(null) } catch (_: NullPointerException) { stringNullRejected = true }
        ClassicAssert.IsTrue(stringNullRejected)
        var listNullRejected = false
        try { nullableClassifierCast<List<*>>(null) } catch (_: NullPointerException) { listNullRejected = true }
        ClassicAssert.IsTrue(listNullRejected)
        ClassicAssert.IsNull(nullableClassifierCast<String?>(null))
        ClassicAssert.IsNull(nullableClassifierCast<List<*>?>(null))
        var wrongStringRejected = false
        try { nullableClassifierCast<String>(42) } catch (_: InvalidCastException) { wrongStringRejected = true }
        ClassicAssert.IsTrue(wrongStringRejected)
    }

    @TestAttribute
    fun nonNullCheckedCastsDistinguishNullFromWrongClassifiers() {
        ClassicAssert.IsTrue(nullableClassifierRejectsNull<String>(), "String")
        ClassicAssert.IsTrue(nullableClassifierRejectsNull<Int>(), "Int")
        ClassicAssert.IsTrue(nullableClassifierRejectsNull<List<*>>(), "List")
        ClassicAssert.IsTrue(nullableClassifierRejectsNull<Map<*, *>>(), "Map")
        ClassicAssert.IsTrue(nullableClassifierRejectsNull<Number>(), "Number")
        ClassicAssert.IsTrue(nullableClassifierRejectsNull<Comparable<*>>(), "Comparable")
        ClassicAssert.IsTrue(nullableClassifierRejectsNull<kotlin.reflect.KClass<*>>(), "KClass")
        var directNullRejected = false
        try { nullableClassifierDirectList(null) } catch (failure: NullPointerException) {
            directNullRejected = nullableClassifierNativeNullException(failure)
        }
        ClassicAssert.IsTrue(directNullRejected, "direct List")
        directNullRejected = false
        try { nullableClassifierDirectMap(null) } catch (failure: NullPointerException) {
            directNullRejected = nullableClassifierNativeNullException(failure)
        }
        ClassicAssert.IsTrue(directNullRejected, "direct Map")
        var rejected = false
        try { nullableClassifierCast<List<*>>(Any()) } catch (_: ClassCastException) { rejected = true }
        ClassicAssert.IsTrue(rejected)
    }

    @TestAttribute
    fun explicitlyNullableTargetsKeepNullAcrossReifiedFrames() {
        ClassicAssert.IsNull(nullableClassifierNullableCast<String>(null))
        ClassicAssert.IsNull(nullableClassifierNullableCast<Int>(null))
        ClassicAssert.IsNull(nullableClassifierNullableCast<List<*>>(null))
        ClassicAssert.IsNull(nullableClassifierNullableCast<Number>(null))
        ClassicAssert.IsNull(nullableClassifierNullableCast<kotlin.reflect.KClass<*>>(null))
        ClassicAssert.AreEqual(42, nullableClassifierNullableCast<Int>(42))
        ClassicAssert.IsFalse(nullableClassifierMatches<String>(null))
        ClassicAssert.IsTrue(nullableClassifierMatches<String?>(null))
        ClassicAssert.IsNull(nullableClassifierSafeCast<String>(null))
        ClassicAssert.IsNull(nullableClassifierSafeCast<String>(42))
    }

    @TestAttribute
    fun typeChecksAndCastsEvaluateTheirOperandOnce() {
        var count = 0
        var value: Any? = "wrong"
        val next: () -> Any? = { count++; value }
        ClassicAssert.IsFalse(nullableClassifierEffectMatches<Int?>(next))
        ClassicAssert.AreEqual(1, count)
        value = null
        ClassicAssert.IsTrue(nullableClassifierEffectMatches<Int?>(next))
        ClassicAssert.AreEqual(2, count)
        value = 42
        ClassicAssert.IsTrue(nullableClassifierEffectMatches<Int?>(next))
        ClassicAssert.AreEqual(3, count)
        value = "wrong"
        ClassicAssert.IsNull(nullableClassifierEffectSafeCast<Int?>(next))
        ClassicAssert.AreEqual(4, count)
        value = null
        ClassicAssert.IsNull(nullableClassifierEffectSafeCast<Int?>(next))
        ClassicAssert.AreEqual(5, count)
        value = 42
        ClassicAssert.AreEqual(42, nullableClassifierEffectSafeCast<Int?>(next))
        ClassicAssert.AreEqual(6, count)
        value = null
        ClassicAssert.IsNull(nullableClassifierEffectCast<Int?>(next))
        ClassicAssert.AreEqual(7, count)
        value = 42
        ClassicAssert.AreEqual(42, nullableClassifierEffectCast<Int?>(next))
        ClassicAssert.AreEqual(8, count)
        value = "wrong"
        try { nullableClassifierEffectCast<Int?>(next) } catch (_: InvalidCastException) { }
        ClassicAssert.AreEqual(9, count)
        value = null
        var nullRejected = false
        try { nullableClassifierEffectCast<String>(next) } catch (_: NullPointerException) { nullRejected = true }
        ClassicAssert.IsTrue(nullRejected)
        ClassicAssert.AreEqual(10, count)
    }
}
