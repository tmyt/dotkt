package roundtrip.basicenum

import roundtrip.entries.BasicEntry

class BasicEnumHolder {
    enum class Nested { FIRST, SECOND, LAST }
}

class GenericBasicEnumHolder<T> {
    enum class Nested { FIRST, LAST }
}

fun producerBasicOrdinal(value: BasicEntry): Int = value.ordinal
inline fun producerNullableOrder(value: BasicEnumHolder.Nested?): List<Any> =
    listOf(value!!.ordinal, value!! > BasicEnumHolder.Nested.SECOND)
fun <E : Enum<E>> producerGenericOrdinal(value: E): Int = value.ordinal
