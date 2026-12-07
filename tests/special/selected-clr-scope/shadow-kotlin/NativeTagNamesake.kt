package ScopeTag

internal interface ITag<T> {
    fun marker(value: T): Int
}
