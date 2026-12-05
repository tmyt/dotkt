package callableScope

import kotlin.clr.ClrField

// Use a distinct file facade while keeping the same Kotlin declaration names.

internal class Twin {
    fun value(): Int = 22
}

@PublishedApi
internal fun initialValue(): Int = Twin().value()

inline fun fromB(value: Int = initialValue(), transform: (Int) -> Int): Int =
    transform(value + initialValue())

internal class GenericTwin<T> {
    companion object {
        fun companionValue(): Int = 61
        val companionProperty: Int get() = 64
        suspend fun companionSuspended(value: Int): Int = 61 + value
    }
}

internal class StaticTwin<T> {
    companion {
        fun staticValue(): Int = 62
        suspend fun staticSuspended(value: Int): Int = 62 + value
    }
}

fun representationB(): Int = GenericTwin.companionValue() + StaticTwin.staticValue()

internal class FieldTwin<T>(@ClrField val value: T)

internal class FrameTwin<T : Any>(val value: T)

fun storageFrameValue(): Int = FrameTwin(43).value
