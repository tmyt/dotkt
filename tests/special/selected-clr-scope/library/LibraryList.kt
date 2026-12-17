package scope.collections

open class LibraryList<T>(item: T) : List<T> by listOf(item)
