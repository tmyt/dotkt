package callableScope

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
        suspend fun companionSuspended(value: Int): Int = 61 + value
    }
}

internal class StaticTwin<T> {
    companion {
        fun staticValue(): Int = 62
    }
}

fun representationB(): Int = GenericTwin.companionValue() + StaticTwin.staticValue()
