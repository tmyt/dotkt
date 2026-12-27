package kotlin.comparisons

// Unlike the upstream erased singletons, this comparator retains the
// comparison contract of its factory's Kotlin type argument.
private class TypedOrder<T : Comparable<T>>(private val reverse: Boolean) : Comparator<T> {
    override fun compare(a: T, b: T): Int = if (reverse) b.compareTo(a) else a.compareTo(b)
}

internal fun <T : Comparable<T>> clrTypedOrder(reverse: Boolean): Comparator<T> = TypedOrder<T>(reverse)
