package scope.callbacks

internal fun checkSharedCallbacks() {
    val value = 21
    val render: (Int) -> String = { (it * value).toString() }
    check(listOf(2).joinToString(transform = render) == "42")
    check(libraryCallback(41) == "42")
}
