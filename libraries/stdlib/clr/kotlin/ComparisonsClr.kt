/*
 * CLR comparison bindings for kotlin.comparisons.
 */

package kotlin.comparisons

import DotKt.Runtime.CompilerServices.KotlinEnumComparison
import DotKt.Runtime.CompilerServices.KotlinComparableSlot
import DotKt.Runtime.CompilerServices.NativeEnumValue
import DotKt.Runtime.CompilerServices.StarProjectionInvocationException
import DotKt.Runtime.CompilerServices.StarProjectionType
import DotKt.Runtime.CompilerServices.exposeProjectedValue
import DotKt.Runtime.CompilerServices.interfaceTargetPublishesArrays
import DotKt.Runtime.CompilerServices.kotlinEnumCompareTo
import DotKt.Runtime.CompilerServices.mayNeedArrayPublication
import DotKt.Runtime.CompilerServices.starProjectionHasView
import DotKt.Runtime.CompilerServices.starProjectionRuntimeType
import DotKt.Runtime.CompilerServices.starProjectionTypeAcceptsNull
import kotlin.clrDoubleCompare
import kotlin.clrFloatCompare

@kotlin.clr.ClrTypeAlias("System.IComparable")
private interface ExactComparable<T> {
    @kotlin.clr.ClrVirtualArrayPublication
    fun CompareTo(other: T): Int
}

@kotlin.clr.ClrTypeAlias("System.IComparable")
internal interface ClrRawComparable {
    @kotlin.clr.ClrIntrinsic("CompareTo")
    @kotlin.clr.ClrVirtualArrayPublication
    fun compareTo(other: Any?): Int
}

@kotlin.clr.ClrIntrinsic("System.Type.GetType")
private fun comparisonRuntimeType(name: String): StarProjectionType = error("CLR binding")

// Only classifier tests and erased comparisons need the open generic definition.
// A typed call must not trigger its lookup through the file's static initializer.
private object ComparisonTypes {
    val generic = comparisonRuntimeType("System.IComparable`1")
}

@kotlin.clr.ClrTypeAlias("System.Array")
private interface ComparisonArrayStorage

@PublishedApi
internal fun clrComparableMatches(value: Any?, arrayShape: String): Boolean =
    if (arrayShape.length == 0) value != null && clrComparableComponentMatches(value.starProjectionRuntimeType())
    else value != null && comparisonArrayTypeMatches(value.starProjectionRuntimeType(), arrayShape, 0)

private fun comparisonArrayTypeMatches(type: StarProjectionType, shape: String, index: Int): Boolean {
    if (!type.isSzArray) return false
    val component = type.getElementType()!!
    if (index + 1 < shape.length) {
        if (shape[index + 1] == 'o' && component == (ComparisonArrayStorage::class as StarProjectionType)) return true
        return comparisonArrayTypeMatches(component, shape, index + 1)
    }
    return component == (Any::class as StarProjectionType) || clrComparableComponentMatches(component)
}

@PublishedApi
internal fun clrComparableComponentMatches(component: StarProjectionType): Boolean =
    (ClrRawComparable::class as StarProjectionType).isAssignableFrom(component) ||
        starProjectionHasView(component, ComparisonTypes.generic)

@PublishedApi
internal fun clrComparableClassifier(arrayShape: String): (Any?) -> Boolean = { clrComparableMatches(it, arrayShape) }

// Both native String comparison interfaces are culture-sensitive. Share the
// Kotlin String implementation with direct calls, including the exact result.
@PublishedApi
internal fun clrStringCompare(a: String, b: String): Int = a.compareTo(b)

@PublishedApi
@Suppress("UNCHECKED_CAST")
internal fun <T> clrTypedCompareTo(receiver: Any, other: T, erased: Boolean): Int {
    // Apply Kotlin ordering only to matching pairs. Keep T for exact CLR dispatch.
    when (receiver) {
        is Double -> {
            val value: Any? = other
            if (value is Double) return clrDoubleCompare(receiver, value)
        }
        is Float -> {
            val value: Any? = other
            if (value is Float) return clrFloatCompare(receiver, value)
        }
        is String -> {
            val value: Any? = other
            if (value is String) return clrStringCompare(receiver, value)
        }
    }
    if (receiver is KotlinEnumComparison) return receiver.compareEnumTo(other as Any)

    // Use the selected closed CLR slot, not Kotlin Comparable's erased view.
    if (!erased) {
        // Use the Kotlin witness independently of additional native views.
        // An object witness must not win over a native typed slot just by
        // variance. Comparing against the closed object witness tests the
        // actual Kotlin slot, not the receiver's native interfaces or T alone.
        val kotlin = receiver as? KotlinComparableSlot<T>
        if (kotlin != null && (receiver as? KotlinComparableSlot<Any>) == null) return kotlin.compareKotlinTo(other)
        val exact = receiver as? ExactComparable<T>
        if (exact != null) return exact.CompareTo(other)
    }

    if (receiver is NativeEnumValue) return kotlinEnumCompareTo(receiver, other as Any)
    return clrErasedCompareTo(receiver, other)
}

@PublishedApi
internal fun clrErasedCompareTo(a: Any, b: Any?): Int {
    // Preserve native erased dispatch, including authored bridges and its exceptions.
    if (a is ClrRawComparable) return a.compareTo(b)

    // compareValues has no exact closed Comparable witness. A generic-only CLR
    // value is comparable here only when exactly one interface accepts b.
    val argumentType = b?.starProjectionRuntimeType()
    val genericComparisonDefinition = ComparisonTypes.generic
    var selected: StarProjectionType? = null
    for (face in a.starProjectionRuntimeType().getInterfaces()) {
        if (!face.isGenericType || face.getGenericTypeDefinition() != genericComparisonDefinition) continue
        val parameter = face.getGenericArguments()[0]
        if (argumentType == null) {
            if (!starProjectionTypeAcceptsNull(parameter)) continue
        } else if (!parameter.isAssignableFrom(argumentType)) continue
        if (selected != null) throw ClassCastException("Ambiguous CLR comparison interfaces")
        selected = face
    }
    val view = selected ?: throw ClassCastException("No applicable CLR comparison interface")
    // Reflect the interface slot, not a same-named public method on the class:
    // explicit implementations and inherited implementations must both work.
    for (method in view.getMethods()) {
        if (method.name != "CompareTo" || method.isStatic || method.getParameters().size != 1) continue
        if (mayNeedArrayPublication(b) && interfaceTargetPublishesArrays(a, method))
            exposeProjectedValue(b)
        return try {
            method.invoke(a, arrayOf<Any?>(b)) as Int
        } catch (failure: StarProjectionInvocationException) {
            throw (failure.innerException ?: failure)
        }
    }
    error("Missing CLR comparison slot")
}
