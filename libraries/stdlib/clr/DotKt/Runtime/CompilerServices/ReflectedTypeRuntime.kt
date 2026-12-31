package DotKt.Runtime.CompilerServices

import kotlin.reflect.ClrReflectedType
import kotlin.reflect.ClrDeclaredParameter
import kotlin.reflect.KClassifier
import kotlin.reflect.KType
import kotlin.reflect.KTypeProjection
import kotlin.reflect.KVariance
import kotlin.reflect.typeOf

@PublishedApi
internal fun reflectedType(name: String, classifier: KClassifier?, nullable: Boolean, arguments: Array<KTypeProjection>): KType =
    ClrReflectedType(name, classifier, arguments.asList(), nullable)

@PublishedApi
internal fun reflectedNativeType(classifier: KClassifier, nullable: Boolean, arguments: Array<KTypeProjection>): KType =
    ClrReflectedType(nativeReflectedTypeName(classifier as StarProjectionType), classifier, arguments.asList(), nullable)
// This is display text for the selected CLR declaration, not a projected
// Kotlin import name and never a key for finding a declaration.
private fun nativeReflectedTypeName(type: StarProjectionType): String {
    val rawName = type.name
    val arity = rawName.lastIndexOf('`')
    val name = if (type.isGenericTypeDefinition && arity >= 0 &&
        rawName.substring(arity + 1).toIntOrNull() != null) rawName.substring(0, arity) else rawName
    val prefix = type.declaringType?.let { nativeReflectedTypeName(it) } ?: type.namespace
    return if (prefix.isNullOrEmpty()) name else "$prefix.$name"
}

@PublishedApi
internal fun reflectedParameter(owner: Any, declaration: String, index: Int, name: String,
                               variance: String, reifiedParameter: Boolean, nullable: Boolean, bounds: Array<KType>): KType {
    val parameter = ClrDeclaredParameter((owner as StarProjectionType).module, declaration, index, name,
        when (variance) { "in" -> KVariance.IN; "out" -> KVariance.OUT; else -> KVariance.INVARIANT },
        reifiedParameter, bounds.asList())
    return ClrReflectedType(name, parameter, emptyList(), nullable)
}

@PublishedApi internal fun reflectedStar(): KTypeProjection = KTypeProjection.STAR
@PublishedApi internal fun reflectedInvariant(type: KType): KTypeProjection = KTypeProjection.invariant(type)
@PublishedApi internal fun reflectedIn(type: KType): KTypeProjection = KTypeProjection.contravariant(type)
@PublishedApi internal fun reflectedOut(type: KType): KTypeProjection = KTypeProjection.covariant(type)

@PublishedApi internal fun reflectedWitnessType(value: Any, nullable: Boolean): KType {
    val type = value as ClrReflectedType
    return if (nullable && !type.isMarkedNullable) type.copy(isMarkedNullable = true) else type
}

@PublishedApi internal fun reflectedNonNullWitnessType(value: Any): KType {
    val type = value as ClrReflectedType
    return if (type.isMarkedNullable) type.copy(isMarkedNullable = false) else type
}

@kotlin.clr.ClrIntrinsic("System.Nullable.GetUnderlyingType")
internal fun clrNullableUnderlyingType(type: StarProjectionType): StarProjectionType? = TODO("CLR binding")

@PublishedApi
internal fun clrReifiedFlags(type: StarProjectionType): Int =
    if (clrNullableUnderlyingType(type) == null) 0 else 1

// The runtime test token must keep the CLR construction. Only the reflected
// KType exposes the declaration classifier instead of the closed type.
@PublishedApi
internal fun clrReifiedClassifier(type: StarProjectionType): StarProjectionType =
    clrNullableUnderlyingType(type) ?: type

@PublishedApi
internal fun clrReifiedType(type: StarProjectionType): KType {
    val underlying = clrNullableUnderlyingType(type)
    val actual = underlying ?: type
    val builtin = clrBuiltinType(actual)
    if (builtin != null) return reflectedWitnessType(builtin, underlying != null)
    val native = !isCompilerType(actual)
    val nativeGeneric = actual.isGenericType && native
    val classifier = if (nativeGeneric) actual.getGenericTypeDefinition() else runtimeKClass(actual)
    // A foreign construction carries its declared CLR arguments. A DotKt
    // construction can contain compiler-only slots without a Kotlin argument
    // at the same position; the CLR token supplies no source argument map.
    val arguments = if (nativeGeneric && !actual.isGenericTypeDefinition)
        actual.getGenericArguments().map { KTypeProjection.invariant(clrReifiedType(it)) }
    else emptyList()
    val name = if (native) nativeReflectedTypeName(classifier)
        else kClassQualifiedName(classifier) ?: kClassSimpleName(classifier) ?: "<anonymous>"
    return ClrReflectedType(name, classifier as KClassifier, arguments, underlying != null)
}

// CLR type arguments do not carry Kotlin's spelling. Let the normal
// typeOf lowering own the Kotlin names and classifiers for canonical aliases.
private fun clrBuiltinType(type: StarProjectionType): KType? = when (type) {
    Any::class as StarProjectionType -> typeOf<Any>()
    String::class as StarProjectionType -> typeOf<String>()
    Boolean::class as StarProjectionType -> typeOf<Boolean>()
    Char::class as StarProjectionType -> typeOf<Char>()
    Byte::class as StarProjectionType -> typeOf<Byte>()
    Short::class as StarProjectionType -> typeOf<Short>()
    Int::class as StarProjectionType -> typeOf<Int>()
    Long::class as StarProjectionType -> typeOf<Long>()
    UByte::class as StarProjectionType -> typeOf<UByte>()
    UShort::class as StarProjectionType -> typeOf<UShort>()
    UInt::class as StarProjectionType -> typeOf<UInt>()
    ULong::class as StarProjectionType -> typeOf<ULong>()
    Float::class as StarProjectionType -> typeOf<Float>()
    Double::class as StarProjectionType -> typeOf<Double>()
    else -> null
}
