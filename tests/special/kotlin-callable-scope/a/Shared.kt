package callableScope

import kotlin.clr.ClrField

internal class Twin {
    fun value(): Int = 11
}

@PublishedApi
internal fun initialValue(): Int = Twin().value()

inline fun fromA(value: Int = initialValue(), transform: (Int) -> Int): Int =
    transform(value + initialValue())

class GenericTwin<T> {
    companion object {
        fun companionValue(): Int = 31
        val companionProperty: Int get() = 34
        suspend fun companionSuspended(value: Int): Int = 31 + value
    }
}

class StaticTwin<T> {
    companion {
        fun staticValue(): Int = 32
        suspend fun staticSuspended(value: Int): Int = 32 + value
    }
}

fun representationA(): Int = GenericTwin.companionValue() + StaticTwin.staticValue()

class CompanionTwin { companion object }
fun producerCompanion(): Any = CompanionTwin.Companion
fun isProducerCompanion(candidate: Any): Boolean = candidate === CompanionTwin.Companion

class FieldTwin<T>(@ClrField val value: T)

class StaticNest {
    class Nested<T> {
        companion { @ClrField var field: Int = 37 }
    }
}
