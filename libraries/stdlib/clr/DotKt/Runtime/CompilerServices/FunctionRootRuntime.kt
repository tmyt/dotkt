package DotKt.Runtime.CompilerServices

/** The nominal half of the Kotlin Function value representation. */
@PublishedApi
internal interface KotlinFunctionMarker

internal object FunctionRootLiteral : LogicalClassifierLiteral("kotlin.Function") {
    override fun accepts(value: Any?): Boolean = functionRootMatches(value, "")
}

@kotlin.clr.ClrCanonicalFunctionCarriers
private fun canonicalCarriers(): Array<StarProjectionType> = error("compiler-authored carrier table")

private val boxedCarriers = canonicalCarriers()

private fun canonicalFunctionCarrier(type: StarProjectionType): Boolean {
    if (!type.isGenericType || type.isGenericTypeDefinition) return false
    val slots = type.getGenericArguments()
    val boxed = boxedCarriers.getOrNull(slots.size - 1) ?: return false
    if (type == boxed) return true
    if (type.getGenericTypeDefinition() != boxed.getGenericTypeDefinition()) return false
    // The only exception to ordinary object slots is an unboxable CLR type.
    val objectType = Any::class as StarProjectionType
    return slots.all { it == objectType || it.isByRefLike }
}

@PublishedApi
internal fun functionRootMatches(value: Any?, shape: String): Boolean {
    if (shape.isNotEmpty()) return value != null &&
        objectCarrierArrayMatches(value.starProjectionRuntimeType(), shape, ::functionRootComponentMatches)
    return value is KotlinFunctionMarker || value is IFunctionN ||
        value is FunctionDelegate && canonicalFunctionCarrier(value.starProjectionRuntimeType())
}

@PublishedApi
internal fun functionRootComponentMatches(component: StarProjectionType): Boolean =
    (KotlinFunctionMarker::class as StarProjectionType).isAssignableFrom(component) ||
        (IFunctionN::class as StarProjectionType).isAssignableFrom(component) || canonicalFunctionCarrier(component)

@PublishedApi
internal fun functionRootClassifier(shape: String): (Any?) -> Boolean = { functionRootMatches(it, shape) }
