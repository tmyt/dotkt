package kotlin.collections

open class Iterator<T>(private val item: T) {
    open fun next(): T = item
}

class NamesakeIterator<T>(item: T) : Iterator<T>(item)
typealias SelectedIteratorAlias<T> = Iterator<T>
