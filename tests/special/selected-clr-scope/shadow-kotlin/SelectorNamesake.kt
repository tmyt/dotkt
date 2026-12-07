package ScopeCase

internal interface ScopeSelector<T> {
    fun <R : T> select(value: R): R
}

internal fun retainSelection(value: ScopeSelector<*>): Any = value
