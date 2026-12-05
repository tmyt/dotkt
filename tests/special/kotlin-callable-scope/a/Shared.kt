package callableScope

internal class Twin {
    fun value(): Int = 11
}

@PublishedApi
internal fun initialValue(): Int = Twin().value()

inline fun fromA(value: Int = initialValue(), transform: (Int) -> Int): Int =
    transform(value + initialValue())
