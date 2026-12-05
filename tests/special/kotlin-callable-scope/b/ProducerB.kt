package callableScope

// Use a distinct file facade while keeping the same Kotlin declaration names.

internal class Twin {
    fun value(): Int = 22
}

@PublishedApi
internal fun initialValue(): Int = Twin().value()

inline fun fromB(value: Int = initialValue(), transform: (Int) -> Int): Int =
    transform(value + initialValue())
