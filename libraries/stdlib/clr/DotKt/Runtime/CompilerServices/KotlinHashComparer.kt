package DotKt.Runtime.CompilerServices

@kotlin.clr.ClrTypeAlias("System.Collections.Generic.IEqualityComparer")
internal interface NativeHashComparer<T> {
    @kotlin.clr.ClrIntrinsic("Equals")
    fun same(left: T, right: T): Boolean

    @kotlin.clr.ClrIntrinsic("GetHashCode")
    fun hash(value: T): Int
}

private class KotlinHashComparer<T> : NativeHashComparer<T> {
    override fun same(left: T, right: T): Boolean = kotlinEquals(left, right)
    override fun hash(value: T): Int = kotlinHashCode(value)
}

@PublishedApi
internal fun <T> kotlinHashComparer(): NativeHashComparer<T> = KotlinHashComparer<T>()

private val hashSetStorage = System.Collections.Generic.HashSet::class as StarProjectionType
private val hashStorageNoArguments = emptyArray<Any?>()

// Only a selected standard storage body taking its own element is covered.
// A foreign implementation can observe the operand directly; a standard body
// can observe it through a custom comparer. Neither case is Kotlin-only.
@kotlin.clr.ClrRetainMethodMetadata("get_Comparer()", System.Collections.Generic.HashSet::class)
internal fun isKotlinHashSetElementTarget(
    receiver: Any, method: StarProjectionMethod, owner: StarProjectionType
): Boolean {
    if (!owner.isGenericType || owner.getGenericTypeDefinition() !== hashSetStorage) return false
    return try {
        val definition = hashSetStorage.closeMember(method) as StarProjectionMethod
        val parameter = definition.getParameters().singleOrNull()?.parameterType
        if (parameter == null || !parameter.isGenericParameter || parameter.declaringMethod != null ||
            parameter.genericParameterPosition != 0) return false
        val getter = owner.functionInvoke("get_Comparer") ?: return false
        getter.invoke(receiver, hashStorageNoArguments) is KotlinHashComparer<*>
    } catch (_: UnsupportedOperationException) {
        false
    } catch (_: IllegalArgumentException) {
        false
    }
}
