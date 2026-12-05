package callableScope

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
        suspend fun companionSuspended(value: Int): Int = 31 + value
    }
}

class StaticTwin<T> {
    companion {
        fun staticValue(): Int = 32
    }
}

fun representationA(): Int = GenericTwin.companionValue() + StaticTwin.staticValue()
