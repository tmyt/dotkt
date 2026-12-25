package roundtrip.reifiednullability

import roundtrip.kclassvalues.reflectedLiteral

public inline fun <reified T> matches(value: Any?): Boolean = value is T

public inline fun <reified T> safeCast(value: Any?): T? = value as? T

public inline fun <reified T> checkedCast(value: Any?): T = value as T

public inline fun <reified T> nullableForwarded(value: Any?): Boolean = matches<T?>(value)

public inline fun <reified T> classifierName(): String = T::class.simpleName ?: "?"
public inline fun <reified T> unusedReified(): String = "unused"

public inline fun <reified T> forwarded(value: Any?): Boolean = matches<T>(value)

@PublishedApi
internal inline fun <reified T : Any> classifyWithWitness(witness: T?, value: Any?): Pair<Boolean, Boolean> =
    (T::class == Int::class) to forwarded<T>(value)

public inline fun <reified T> definitelyNonNullForwarded(witness: T, value: Any?): Pair<Boolean, Boolean> {
    val key: T & Any = witness ?: return false to false
    return classifyWithWitness(key, value)
}

@PublishedApi
internal inline fun <reified T : Any> splicedNullableWitness(witness: T?, next: () -> Any?): Boolean =
    matches<T?>(next())

public inline fun <reified T> restoreNullableForwarded(witness: T, next: () -> Any?): Boolean =
    splicedNullableWitness(witness, next)

@PublishedApi
internal inline fun <reified T : Any> checkQualifiedArray(witness: T?, expected: Any, nullable: Any): Boolean {
    val allocated = arrayOf(witness!!)
    return allocated::class == expected::class && reflectedLiteral<Array<T>>() == expected::class &&
        matches<Array<T>>(expected) && !matches<Array<T>>(nullable)
}

public inline fun <reified T> checkForwardedArray(witness: T, expected: Any): Boolean {
    val nullable = arrayOf<T?>(witness, null)
    return matches<Array<T?>>(nullable) && checkQualifiedArray(witness, expected, nullable)
}

public inline fun <reified T> delayed(value: Any?): Boolean = ({ value is T })()

public inline fun <reified T> objectDelayed(value: Any?): Boolean = object {
    public fun matches(): Boolean = value is T
}.matches()

public fun interface ReifiedChecker { public fun matches(value: Any?): Boolean }

public inline fun <reified T> checker(): ReifiedChecker = ReifiedChecker { it is T }

public inline fun <reified T> suspended(value: Any?): suspend () -> Boolean = { value is T }

public inline fun <reified A, reified B> secondDelayed(value: Any?): Boolean = ({ value is B })()

public inline fun <reified A, reified B> secondNonCapturingDelayed(): () -> Boolean = { null is B }

public inline fun <reified T> splicedCaptured(value: Any?, block: () -> Unit): Boolean {
    block()
    return ({ value is T })()
}

public inline fun <reified A, reified B> secondObjectDelayed(value: Any?): Boolean = object {
    public fun matches(): Boolean = value is B
}.matches()

public inline fun <reified A, reified B> secondChecker(): ReifiedChecker = ReifiedChecker { it is B }

public inline fun <reified A, reified B> secondSuspended(value: Any?): suspend () -> Boolean = { value is B }

public class ReifiedPropertyCarrier<T>(public var value: Any?)

public class ReifiedPropertyContext(public val value: Any?)

public class SecondReifiedPropertyCarrier<A, B>(public val value: Any?)

public inline val <reified T> ReifiedPropertyCarrier<T>.propertyMatches: Boolean
    get() = value is T

public inline var <reified T> ReifiedPropertyCarrier<T>.reifiedPropertyValue: T?
    get() = value as? T
    set(value) { this.value = value }

context(context: ReifiedPropertyContext)
public inline val <reified T> ReifiedPropertyCarrier<T>.contextPropertyMatches: Boolean
    get() = value is T && context.value is T

public inline val <A, reified B> SecondReifiedPropertyCarrier<A, B>.secondPropertyMatches: Boolean
    get() = value is B

@Suppress("UNCHECKED_CAST")
public val <T> ReifiedPropertyCarrier<T>.ordinaryPropertyValue: T?
    get() = value as T?
